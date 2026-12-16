/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Sentry;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// Drains the Adhoc outbox (spec §15, decision J16) every minute. The plugin writes one Pending
/// <c>AdhocNotifications</c> row per recipient, with the rendered texts, in the transaction of the trigger (Udsend,
/// Reassign, create, completion, submission, comment); <see cref="AdhocOverdueScanner"/> adds the Overdue rows at the
/// start of each tick. This job is the only sender, and claims every row before it sends it.
///
/// Push rows go to the site's adhoc-app devices through the <see cref="AdhocReminderJob.FirebaseAppName"/>
/// FirebaseApp, with the reminder job's token selection (<see cref="AdhocReminderJob.SelectRecipientTokens"/>),
/// credential-fault rule (<see cref="AdhocReminderJob.IsCredentialFaultBatch"/>) and dead-token pruning. After the
/// claim, the recipient's own preferences apply (phase 4): an Overdue row for a task no longer New/InProgress is
/// Skipped ("task closed"); a category the recipient switched off is Skipped ("muted by preferences"); inside the
/// recipient's quiet hours the row goes back to Pending until the window ends, without counting an attempt, and is
/// then sent once.
///
/// E-mail rows (leaders without the app, <see cref="IAdhocEmailSender"/>) need no FCM credential: a per-event row is
/// sent at once; summary rows that are due are mailed as one e-mail per address. No tenant SendGrid key, or a missing
/// or synthetic phone address, = Skipped. Quiet hours never apply to e-mail.
///
/// Push outcome: Sent when any device got it; Skipped when the site has no live device; when every send failed
/// transiently, retried with exponential backoff (1, 2, 4, 8 minutes) and Failed at the fifth attempt; an
/// all-SenderIdMismatch batch is a credential fault and retries in 5 minutes without counting an attempt. A row whose
/// NextAttemptAt is more than 24 hours past is Skipped ("stale"), so a tenant without the service-account JSON builds
/// no burst for the day it is set, while a row held for quiet hours or a summary (NextAttemptAt in the future) never
/// goes stale. Rows that are no longer Pending are deleted after 90 days (O-11), 500 per tick.
/// </summary>
public class AdhocNotificationJob : IJob
{
    internal const int BatchSize = 200;
    internal const int MaxAttempts = 5;
    internal const int RetentionBatch = 500;
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);
    internal static readonly TimeSpan RetainFor = TimeSpan.FromDays(90);
    internal static readonly TimeSpan CredentialFaultRetry = TimeSpan.FromMinutes(5);

    /// <summary>How long a claimed row is held: a tick that dies after sending leaves it for this long.</summary>
    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    /// <summary>The synthetic address of a phone-only login (O-5); never mailed.</summary>
    internal const string PhoneOnlyAddressDomain = "@phone.invalid";

    /// <summary>Payload mode of a daily-summary e-mail row (the plugin's AdhocNotificationOutbox).</summary>
    private const string SummaryMode = "summary";

    /// <summary>How the summary mode appears in the stored payload JSON, to select summary rows in SQL.</summary>
    private const string SummaryModeJson = "\"mode\":\"summary\"";

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private const string AndroidChannelId = "high_importance_channel";
    private const int FcmBatchLimit = 500;
    private const int LastErrorLength = 500;

    /// <summary>"jane.doe@example.org" → "j***@example.org": logs never carry the full address.</summary>
    internal static string Mask(string address)
    {
        var at = address?.IndexOf('@') ?? -1;
        return at <= 0 ? "***" : $"{address![0]}***{address[at..]}";
    }

    /// <summary>One tick at a time per process: a slow tick makes the next ones return at once.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static bool _missingCredentialsLogged;

    private readonly BackendConfigurationDbContextHelper _dbContextHelper;
    private readonly IAdhocReminderSender _sender;
    private readonly TimeProvider _time;
    private readonly AdhocOverdueScanner _overdue;
    private readonly IAdhocEmailSender _email;

    public AdhocNotificationJob(
        BackendConfigurationDbContextHelper dbContextHelper, IAdhocReminderSender sender, TimeProvider time,
        AdhocOverdueScanner overdue, IAdhocEmailSender email)
    {
        _dbContextHelper = dbContextHelper;
        _sender = sender;
        _time = time;
        _overdue = overdue;
        _email = email;
    }

    public async Task Execute()
    {
        try
        {
            await ExecuteInner();
        }
        catch (Exception e)
        {
            Console.WriteLine($"fail: AdhocNotificationJob - {e.Message}");
            SentrySdk.CaptureException(e);
        }
    }

    /// <summary>Internal so the tests run the tick without Execute's catch-all.</summary>
    internal async Task ExecuteInner()
    {
        if (!await Gate.WaitAsync(0))
        {
            return;
        }

        try
        {
            await TickAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Holds the tick gate, as an overlapping timer callback would see it (tests only).</summary>
    internal static async Task<IDisposable> HoldGateAsync()
    {
        await Gate.WaitAsync();
        return new GateLease();
    }

    private sealed class GateLease : IDisposable
    {
        public void Dispose() => Gate.Release();
    }

    /// <summary>One tick without the process gate (tests run two instances over one database).</summary>
    internal async Task TickAsync()
    {
        await using var db = _dbContextHelper.GetDbContext();
        var now = _time.GetUtcNow().UtcDateTime;

        await DeleteOldRowsAsync(db, now);
        await SkipStaleRowsAsync(db, now);
        await _overdue.ScanAsync(db, now);

        var due = db.AdhocNotifications.AsNoTracking()
            .Where(n => n.Status == AdhocNotificationStatus.Pending && n.NextAttemptAt <= now);
        // Every due summary row, outside the batch limit, so one address always gets one mail.
        var summaries = await due
            .Where(n => n.Channel == AdhocNotificationChannel.Email && n.PayloadJson.Contains(SummaryModeJson))
            .OrderBy(n => n.Id)
            .ToListAsync();
        var rows = await due
            .Where(n => !(n.Channel == AdhocNotificationChannel.Email && n.PayloadJson.Contains(SummaryModeJson)))
            .OrderBy(n => n.Id)
            .Take(BatchSize)
            .ToListAsync();

        var emails = rows.Where(r => r.Channel == AdhocNotificationChannel.Email).Concat(summaries).ToList();
        if (emails.Count > 0)
        {
            await SendEmailsAsync(db, emails, now);
        }

        var pushes = rows.Where(r => r.Channel == AdhocNotificationChannel.Push).ToList();
        if (pushes.Count > 0)
        {
            await SendPushesAsync(db, pushes, now);
        }
    }

    private async Task SendPushesAsync(BackendConfigurationPnDbContext db, List<AdhocNotification> rows, DateTime now)
    {
        var serviceAccountJson = (await db.PluginConfigurationValues
            .FirstOrDefaultAsync(x => x.Name == AdhocReminderJob.ServiceAccountJsonKey))?.Value;
        if (string.IsNullOrEmpty(serviceAccountJson))
        {
            if (!_missingCredentialsLogged)
            {
                Console.WriteLine(
                    $"warn: AdhocNotificationJob - {AdhocReminderJob.ServiceAccountJsonKey} is not set; " +
                    $"{rows.Count} pending push(es) wait and go stale after {StaleAfter.TotalHours} h");
                _missingCredentialsLogged = true;
            }

            return;
        }

        _missingCredentialsLogged = false;
        _sender.Prepare(serviceAccountJson);

        // Loaded once per tick for the batch: the recipients' preferences, the tenant zone, the overdue tasks' status.
        var prefs = await AdhocRecipientPrefs.LoadAsync(db,
            rows.Where(r => r.RecipientSiteId != null).Select(r => r.RecipientSiteId!.Value).ToList());
        var zone = await AdhocTimeZone.ResolveAsync(db);
        var openTaskIds = await LoadOpenOverdueTaskIdsAsync(db, rows);

        foreach (var row in rows)
        {
            // Another instance (a second pod, a rollout overlap) may hold the row: send only what this tick claimed.
            if (await ClaimAsync(db, row, now) is not { } claim)
            {
                continue;
            }

            try
            {
                var stored = row.RecipientSiteId is { } site ? prefs.GetValueOrDefault(site) : null;
                var decision = Decide(row, stored, openTaskIds, zone, now);
                if (decision.SkipReason != null)
                {
                    await SkipAsync(db, claim, decision.SkipReason, now);
                }
                else if (decision.HoldUntil is { } windowEnd)
                {
                    // Held, not dropped: back to Pending until the window ends; no attempt is counted.
                    await SetStatusAsync(db, claim, AdhocNotificationStatus.Pending, claim.Attempts,
                        ToMicroseconds(windowEnd), null, "quiet hours", now);
                }
                else
                {
                    await SendAsync(db, serviceAccountJson, row, claim, now);
                }
            }
            catch (Exception e)
            {
                // One failing row retries on its own schedule; it must not sink the rest of the batch.
                Console.WriteLine($"fail: AdhocNotificationJob row {row.Id} - {e.Message}");
                SentrySdk.CaptureException(e);
                await RetryLaterAsync(db, claim, now, e.Message);
            }
        }
    }

    /// <summary>What to do with a claimed push row: skip (with the reason), hold until an instant, or send (both null).</summary>
    internal sealed record PushDecision(string SkipReason, DateTime? HoldUntil);

    /// <summary>
    /// A closed task's Overdue row is skipped ("task closed"); a category the recipient switched off is skipped ("muted
    /// by preferences"); inside the recipient's quiet hours the row is held until the window ends. Quiet hours apply
    /// only to a recipient with a stored row (<paramref name="stored"/>), i.e. who uses the new app's settings (owner
    /// decision 2026-12-10); without one the categories are the defaults (all on) and the row is sent at once.
    /// </summary>
    internal static PushDecision Decide(AdhocNotification row, UserNotificationPreference stored,
        IReadOnlySet<int> openOverdueTaskIds, TimeZoneInfo zone, DateTime now)
    {
        if (row.Type == AdhocNotificationType.Overdue && !openOverdueTaskIds.Contains(row.AdhocTaskId))
        {
            return new PushDecision("task closed", null);
        }

        if (stored != null && !UserNotificationPreferenceDefaults.Allows(stored, row.Type))
        {
            return new PushDecision("muted by preferences", null);
        }

        var holdUntil = stored is { QuietHoursEnabled: true }
            ? AdhocQuietHours.DeferUntil(now, zone, stored.QuietStartMinutes, stored.QuietEndMinutes)
            : null;
        return new PushDecision(null, holdUntil);
    }

    /// <summary>The tasks of the batch's Overdue rows that are still live and New/InProgress.</summary>
    private static async Task<HashSet<int>> LoadOpenOverdueTaskIdsAsync(BackendConfigurationPnDbContext db,
        List<AdhocNotification> rows)
    {
        var taskIds = rows.Where(r => r.Type == AdhocNotificationType.Overdue).Select(r => r.AdhocTaskId)
            .Distinct().ToList();
        if (taskIds.Count == 0)
        {
            return [];
        }

        return (await db.AdhocTasks.AsNoTracking()
                .Where(t => taskIds.Contains(t.Id) && t.WorkflowState != Constants.WorkflowStates.Removed
                            && (t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress))
                .Select(t => t.Id)
                .ToListAsync())
            .ToHashSet();
    }

    private static Task SkipAsync(BackendConfigurationPnDbContext db, Claim claim, string reason, DateTime now) =>
        SetStatusAsync(db, claim, AdhocNotificationStatus.Skipped, claim.Attempts, claim.LeasedUntil, null, reason, now);

    // ---------------------------------------------------------------- e-mail

    /// <summary>
    /// The e-mail payload the plugin wrote: per event {mode, to, title, body}; summary {mode, to, subject, subjectOne,
    /// line}, subject keeping {n} and subjectOne the subject for a single task.
    /// </summary>
    private sealed record EmailPayload(string Mode, string To, string Title, string Body, string Subject,
        string SubjectOne, string Line);

    private async Task SendEmailsAsync(BackendConfigurationPnDbContext db, List<AdhocNotification> rows, DateTime now)
    {
        var key = _email.ReadKey();
        var parsed = new List<(AdhocNotification Row, EmailPayload Payload)>();
        foreach (var row in rows)
        {
            if (ReadEmailPayload(row.PayloadJson) is { } payload)
            {
                parsed.Add((row, payload));
            }
            else if (await ClaimAsync(db, row, now) is { } claim)
            {
                // One malformed row must not stop the rest of the e-mail: it fails on its own (id only, no address).
                Console.WriteLine($"fail: AdhocNotificationJob - e-mail row {row.Id} has an unreadable payload");
                await SetStatusAsync(db, claim, AdhocNotificationStatus.Failed, claim.Attempts, claim.LeasedUntil,
                    null, "unreadable payload", now);
            }
        }

        foreach (var (row, payload) in parsed.Where(p => p.Payload.Mode != SummaryMode))
        {
            if (await ClaimAsync(db, row, now) is not { } claim)
            {
                continue;
            }

            await DeliverAsync(db, [claim], key, payload.To, payload.Title, payload.Body, now);
        }

        foreach (var group in parsed.Where(p => p.Payload.Mode == SummaryMode)
                     .GroupBy(p => p.Payload.To ?? "", StringComparer.OrdinalIgnoreCase))
        {
            await SendSummaryAsync(db, group.ToList(), key, now);
        }
    }

    /// <summary>
    /// One address's due summary rows: all claimed together or not at all (so two instances never split one summary
    /// into two mails); lines of removed tasks dropped ("task removed"); the rest mailed as one e-mail whose subject is
    /// the first row's template with {n} = the number of lines, or its single-task subject for one line.
    /// Delivery is at least once: a crash after SendGrid accepted the mail and before the Sent status is written leaves
    /// the rows leased; once the lease runs out they are mailed again (the same for a per-event e-mail).
    /// </summary>
    private async Task SendSummaryAsync(BackendConfigurationPnDbContext db,
        List<(AdhocNotification Row, EmailPayload Payload)> group, string key, DateTime now)
    {
        var claims = await ClaimAllAsync(db, group.Select(g => g.Row).ToList(), now);
        if (claims == null)
        {
            return;
        }

        var taskIds = group.Select(g => g.Row.AdhocTaskId).Distinct().ToList();
        var liveTaskIds = (await db.AdhocTasks.AsNoTracking()
                .Where(t => taskIds.Contains(t.Id) && t.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(t => t.Id)
                .ToListAsync())
            .ToHashSet();

        var kept = new List<(Claim Claim, EmailPayload Payload)>();
        foreach (var (row, payload) in group.OrderBy(g => g.Row.Id))
        {
            var claim = claims[row.Id];
            if (liveTaskIds.Contains(row.AdhocTaskId))
            {
                kept.Add((claim, payload));
            }
            else
            {
                await SkipAsync(db, claim, "task removed", now);
            }
        }

        if (kept.Count == 0)
        {
            return;
        }

        var first = kept[0].Payload;
        var subject = kept.Count == 1 && !string.IsNullOrEmpty(first.SubjectOne)
            ? first.SubjectOne
            : (first.Subject ?? "").Replace("{n}", kept.Count.ToString(CultureInfo.InvariantCulture));
        var text = string.Join("\n", kept.Select(k => k.Payload.Line));
        await DeliverAsync(db, kept.Select(k => k.Claim).ToList(), key, first.To, subject, text, now);
    }

    /// <summary>
    /// Sends one e-mail for <paramref name="claims"/> and writes the same outcome on each: no key = Skipped ("no mail
    /// settings"); no usable address = Skipped ("no address"); accepted = Sent; key rejected = Failed; else retried.
    /// </summary>
    private async Task DeliverAsync(BackendConfigurationPnDbContext db, List<Claim> claims, string key, string to,
        string subject, string text, DateTime now)
    {
        if (string.IsNullOrEmpty(key))
        {
            await ForEachAsync(claims, c => SkipAsync(db, c, "no mail settings", now));
            return;
        }

        if (string.IsNullOrWhiteSpace(to) || !to.Contains('@')
            || to.EndsWith(PhoneOnlyAddressDomain, StringComparison.OrdinalIgnoreCase))
        {
            await ForEachAsync(claims, c => SkipAsync(db, c, "no address", now));
            return;
        }

        try
        {
            await _email.SendAsync(key, to, subject, text);
            await ForEachAsync(claims, c => SetStatusAsync(db, c, AdhocNotificationStatus.Sent, c.Attempts,
                c.LeasedUntil, now, null, now));
        }
        catch (AdhocEmailAuthException e)
        {
            Console.WriteLine($"fail: AdhocNotificationJob e-mail to {Mask(to)} - {e.Message}");
            SentrySdk.CaptureException(e);
            await ForEachAsync(claims, c => SetStatusAsync(db, c, AdhocNotificationStatus.Failed, c.Attempts + 1,
                c.LeasedUntil, null, e.Message, now));
        }
        catch (Exception e)
        {
            Console.WriteLine($"fail: AdhocNotificationJob e-mail to {Mask(to)} - {e.Message}");
            await ForEachAsync(claims, c => RetryLaterAsync(db, c, now, e.Message));
        }
    }

    private static async Task ForEachAsync(IEnumerable<Claim> claims, Func<Claim, Task> write)
    {
        foreach (var claim in claims)
        {
            await write(claim);
        }
    }

    /// <summary>The row's e-mail payload, or null when it is not readable JSON of that shape.</summary>
    private static EmailPayload ReadEmailPayload(string payloadJson)
    {
        try
        {
            return JsonSerializer.Deserialize<EmailPayload>(string.IsNullOrEmpty(payloadJson) ? "{}" : payloadJson,
                PayloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Claims every row of <paramref name="rows"/> in one transaction, or none: when another instance holds any of
    /// them the transaction rolls back and null is returned (that instance mails the summary).
    /// </summary>
    private static async Task<Dictionary<int, Claim>> ClaimAllAsync(BackendConfigurationPnDbContext db,
        List<AdhocNotification> rows, DateTime now)
    {
        var leasedUntil = ToMicroseconds(now + Lease);
        var ids = rows.Select(r => r.Id).ToList();
        try
        {
            // The context retries on transient faults, so a user transaction runs inside its execution strategy.
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                var claimed = await db.AdhocNotifications
                    .Where(n => ids.Contains(n.Id) && n.Status == AdhocNotificationStatus.Pending
                                && n.NextAttemptAt <= now)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(n => n.NextAttemptAt, leasedUntil)
                        .SetProperty(n => n.UpdatedAt, now));
                if (claimed != ids.Count)
                {
                    await transaction.RollbackAsync();
                    return null;
                }

                var attempts = await db.AdhocNotifications.AsNoTracking()
                    .Where(n => ids.Contains(n.Id))
                    .Select(n => new { n.Id, n.Attempts })
                    .ToListAsync();
                await transaction.CommitAsync();
                return attempts.ToDictionary(a => a.Id, a => new Claim(a.Id, a.Attempts, leasedUntil));
            });
        }
        catch (Exception e) when (e is DbException or InvalidOperationException { InnerException: DbException })
        {
            // A lock wait or deadlock with the other instance: it holds the rows; leave them to it.
            Console.WriteLine($"info: AdhocNotificationJob - summary claim lost ({e.Message})");
            return null;
        }
    }

    /// <summary>A row this tick holds: its attempt count and the lease written on it.</summary>
    internal sealed record Claim(int Id, int Attempts, DateTime LeasedUntil);

    /// <summary>
    /// Claims <paramref name="row"/> with one conditional UPDATE that matches only while the row is still Pending with
    /// the NextAttemptAt and Attempts this tick read: NextAttemptAt moves to now + <see cref="Lease"/>. Of two
    /// instances that read the same row exactly one claims it, and a crash after the send leaves the row leased (it is
    /// retried once the lease runs out), never resent at once. Null when someone else claimed it.
    /// </summary>
    internal static async Task<Claim> ClaimAsync(BackendConfigurationPnDbContext db, AdhocNotification row,
        DateTime now)
    {
        // datetime(6): the lease is compared again by the status write, so it must round-trip exactly.
        var leasedUntil = ToMicroseconds(now + Lease);
        var claimed = await db.AdhocNotifications
            .Where(n => n.Id == row.Id && n.Status == AdhocNotificationStatus.Pending
                        && n.NextAttemptAt == row.NextAttemptAt && n.Attempts == row.Attempts)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.NextAttemptAt, leasedUntil)
                .SetProperty(n => n.UpdatedAt, now));
        return claimed == 1 ? new Claim(row.Id, row.Attempts, leasedUntil) : null;
    }

    private static DateTime ToMicroseconds(DateTime value) => new(value.Ticks - value.Ticks % 10, value.Kind);

    /// <summary>FCM's answers for one row: devices reached, transient failures, and an all-mismatch batch.</summary>
    private sealed record SendResult(int Delivered, int Transient, bool CredentialFault);

    private async Task SendAsync(BackendConfigurationPnDbContext db, string serviceAccountJson,
        AdhocNotification row, Claim claim, DateTime now)
    {
        var tokens = row.RecipientSiteId is { } siteId
            ? await AdhocReminderJob.SelectRecipientTokens(db.DeviceTokens, [siteId]).ToListAsync()
            : [];
        if (tokens.Count == 0)
        {
            await SetStatusAsync(db, claim, AdhocNotificationStatus.Skipped, claim.Attempts, claim.LeasedUntil, null,
                "no device token", now);
            return;
        }

        var result = await SendEachAsync(db, serviceAccountJson, tokens, BuildMessages(row, tokens));
        await ApplyOutcomeAsync(db, claim, result, now);
    }

    private static List<Message> BuildMessages(AdhocNotification row, List<DeviceToken> tokens)
    {
        var (title, body) = ReadPayload(row.PayloadJson);
        return tokens.Select(token => new Message
        {
            // See AdhocReminderJob: FCM registration tokens go in "token", not "fid".
#pragma warning disable CS0618
            Token = token.FcmToken,
#pragma warning restore CS0618
            Notification = new Notification { Title = title, Body = body },
            Data = new Dictionary<string, string>
            {
                ["taskId"] = row.AdhocTaskId.ToString(),
                ["kind"] = Kind(row.Type),
            },
            Android = new AndroidConfig
            {
                Priority = Priority.High,
                Notification = new AndroidNotification { ChannelId = AndroidChannelId },
            },
        }).ToList();
    }

    /// <summary>Sends in FCM-sized batches and prunes dead tokens, as AdhocReminderJob does.</summary>
    private async Task<SendResult> SendEachAsync(BackendConfigurationPnDbContext db, string serviceAccountJson,
        List<DeviceToken> tokens, List<Message> messages)
    {
        var delivered = 0;
        var transient = 0;
        var credentialFault = false;
        for (var offset = 0; offset < messages.Count; offset += FcmBatchLimit)
        {
            var chunk = messages.Skip(offset).Take(FcmBatchLimit).ToList();
            var responses = await _sender.SendEachAsync(serviceAccountJson, chunk);
            var outcomes = responses.Select(x => x.Success ? null : x.ErrorCode).ToList();
            if (AdhocReminderJob.IsCredentialFaultBatch(outcomes))
            {
                credentialFault = true;
                continue;
            }

            for (var i = 0; i < responses.Count; i++)
            {
                if (responses[i].Success)
                {
                    delivered++;
                    continue;
                }

                var device = tokens[offset + i];
                switch (outcomes[i])
                {
                    case MessagingErrorCode.Unregistered or MessagingErrorCode.InvalidArgument:
                        Console.WriteLine(
                            $"info: AdhocNotificationJob - soft-deleting dead device token {device.Id} " +
                            $"(site {device.SdkSiteId}, {outcomes[i]})");
                        await device.Delete(db);
                        break;
                    case MessagingErrorCode.SenderIdMismatch:
                        // An invariant violation, as in AdhocReminderJob: the AppId filter should make it unreachable.
                        var violation =
                            $"AdhocNotificationJob - SenderIdMismatch on device token {device.Id} (site " +
                            $"{device.SdkSiteId}) despite the AppId == '{AdhocReminderJob.AdhocAppId}' filter; " +
                            "soft-deleting it.";
                        Console.WriteLine($"warn: {violation}");
                        SentrySdk.CaptureMessage(violation, SentryLevel.Warning);
                        await device.Delete(db);
                        break;
                    default:
                        transient++;
                        break;
                }
            }
        }

        return new SendResult(delivered, transient, credentialFault);
    }

    private static async Task ApplyOutcomeAsync(BackendConfigurationPnDbContext db, Claim claim, SendResult result,
        DateTime now)
    {
        if (result.Delivered > 0)
        {
            await SetStatusAsync(db, claim, AdhocNotificationStatus.Sent, claim.Attempts, claim.LeasedUntil, now, null,
                now);
        }
        else if (result.CredentialFault)
        {
            var fault =
                $"AdhocNotificationJob - every message for notification {claim.Id} failed with SenderIdMismatch: " +
                $"a credential fault ({AdhocReminderJob.ServiceAccountJsonKey}), not dead tokens. Pruning nothing; " +
                $"retrying in {CredentialFaultRetry.TotalMinutes} minutes without counting an attempt.";
            Console.WriteLine($"fail: {fault}");
            SentrySdk.CaptureMessage(fault, SentryLevel.Error);
            await SetStatusAsync(db, claim, AdhocNotificationStatus.Pending, claim.Attempts,
                now + CredentialFaultRetry, null, "credential fault (SenderIdMismatch)", now);
        }
        else if (result.Transient > 0)
        {
            await RetryLaterAsync(db, claim, now, $"{result.Transient} transient send failure(s)");
        }
        else
        {
            // Every token was dead and has been pruned: nobody left to reach.
            await SetStatusAsync(db, claim, AdhocNotificationStatus.Skipped, claim.Attempts, claim.LeasedUntil, null,
                "no live device token", now);
        }
    }

    /// <summary>Attempts + 1; the next try after 2^(attempts - 1) minutes, Failed at <see cref="MaxAttempts"/>.</summary>
    private static Task RetryLaterAsync(BackendConfigurationPnDbContext db, Claim claim, DateTime now, string error)
    {
        var attempts = claim.Attempts + 1;
        if (attempts >= MaxAttempts)
        {
            return SetStatusAsync(db, claim, AdhocNotificationStatus.Failed, attempts, claim.LeasedUntil, null, error,
                now);
        }

        return SetStatusAsync(db, claim, AdhocNotificationStatus.Pending, attempts,
            now + TimeSpan.FromMinutes(Math.Pow(2, attempts - 1)), null, error, now);
    }

    /// <summary>
    /// A direct column update (AdhocNotifications has no Versions table, spec §4.4), and only while this tick's claim
    /// still holds: the row is Pending with the claimed attempt count and lease.
    /// </summary>
    private static Task SetStatusAsync(BackendConfigurationPnDbContext db, Claim claim,
        AdhocNotificationStatus status, int attempts, DateTime nextAttemptAt, DateTime? sentAt, string lastError,
        DateTime now)
    {
        var error = lastError is { Length: > LastErrorLength } ? lastError[..LastErrorLength] : lastError;
        return db.AdhocNotifications
            .Where(n => n.Id == claim.Id && n.Status == AdhocNotificationStatus.Pending
                        && n.Attempts == claim.Attempts && n.NextAttemptAt == claim.LeasedUntil)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, status)
                .SetProperty(n => n.Attempts, attempts)
                .SetProperty(n => n.NextAttemptAt, nextAttemptAt)
                .SetProperty(n => n.SentAt, sentAt)
                .SetProperty(n => n.LastError, error)
                .SetProperty(n => n.UpdatedAt, now));
    }

    /// <summary>
    /// A Pending row whose NextAttemptAt is more than <see cref="StaleAfter"/> past (waiting for a credential, say). A
    /// row held for quiet hours or the daily summary has a future NextAttemptAt, so it never goes stale.
    /// </summary>
    private static Task SkipStaleRowsAsync(BackendConfigurationPnDbContext db, DateTime now)
    {
        var staleBefore = now - StaleAfter;
        return db.AdhocNotifications
            .Where(n => n.Status == AdhocNotificationStatus.Pending && n.NextAttemptAt < staleBefore)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, AdhocNotificationStatus.Skipped)
                .SetProperty(n => n.LastError, "stale")
                .SetProperty(n => n.UpdatedAt, now));
    }

    /// <summary>O-11: delivered, failed and skipped rows are kept 90 days.</summary>
    private static async Task DeleteOldRowsAsync(BackendConfigurationPnDbContext db, DateTime now)
    {
        var keepFrom = now - RetainFor;
        // Ids first: MariaDB cannot DELETE ... LIMIT through a subquery on the same table.
        var ids = await db.AdhocNotifications.AsNoTracking()
            .Where(n => n.Status != AdhocNotificationStatus.Pending && n.UpdatedAt < keepFrom)
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .Take(RetentionBatch)
            .ToListAsync();
        if (ids.Count > 0)
        {
            await db.AdhocNotifications.Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync();
        }
    }

    /// <summary>The rendered title and body the plugin stored (<c>{"title":…,"body":…}</c>).</summary>
    private static (string Title, string Body) ReadPayload(string payloadJson)
    {
        using var json = JsonDocument.Parse(string.IsNullOrEmpty(payloadJson) ? "{}" : payloadJson);
        string Field(string name) =>
            json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
        return (Field("title"), Field("body"));
    }

    /// <summary>FCM <c>data.kind</c> (J10): what the app routes the tap on.</summary>
    internal static string Kind(AdhocNotificationType type) => type switch
    {
        AdhocNotificationType.Assigned => "assigned",
        AdhocNotificationType.Resent => "resent",
        AdhocNotificationType.CompletedToCreator => "completedToCreator",
        AdhocNotificationType.SubmittedToLeaders => "submittedToLeaders",
        AdhocNotificationType.Comment => "comment",
        AdhocNotificationType.Overdue => "overdue",
        _ => type.ToString(),
    };
}
