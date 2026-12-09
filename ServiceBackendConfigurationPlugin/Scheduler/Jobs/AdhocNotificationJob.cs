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
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// Drains the Adhoc push outbox (spec §15, decision J16) every minute. The plugin writes one Pending
/// <c>AdhocNotifications</c> row per recipient site, with the rendered title and body, in the transaction of the
/// trigger (Udsend, Reassign, create, completion); this job sends each row to the site's adhoc-app devices through
/// the <see cref="AdhocReminderJob.FirebaseAppName"/> FirebaseApp, with the reminder job's token selection
/// (<see cref="AdhocReminderJob.SelectRecipientTokens"/>), credential-fault rule
/// (<see cref="AdhocReminderJob.IsCredentialFaultBatch"/>) and dead-token pruning.
///
/// Row outcome: Sent when any device got it; Skipped when the site has no live device; when every send failed
/// transiently, retried with exponential backoff (1, 2, 4, 8 minutes) and Failed at the fifth attempt; an
/// all-SenderIdMismatch batch is a credential fault and retries in 5 minutes without counting an attempt. A row still Pending after 24 hours is
/// Skipped ("stale"), so a tenant without the service-account JSON builds no burst for the day it is set. Rows that
/// are no longer Pending are deleted after 90 days (O-11), 500 per tick.
/// </summary>
public class AdhocNotificationJob : IJob
{
    internal const int BatchSize = 200;
    internal const int MaxAttempts = 5;
    internal const int RetentionBatch = 500;
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);
    internal static readonly TimeSpan RetainFor = TimeSpan.FromDays(90);
    internal static readonly TimeSpan CredentialFaultRetry = TimeSpan.FromMinutes(5);

    private const string AndroidChannelId = "high_importance_channel";
    private const int FcmBatchLimit = 500;
    private const int LastErrorLength = 500;

    /// <summary>One tick at a time per process: a slow tick makes the next ones return at once.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static bool _missingCredentialsLogged;

    private readonly BackendConfigurationDbContextHelper _dbContextHelper;
    private readonly IAdhocReminderSender _sender;
    private readonly TimeProvider _time;

    public AdhocNotificationJob(
        BackendConfigurationDbContextHelper dbContextHelper, IAdhocReminderSender sender, TimeProvider time)
    {
        _dbContextHelper = dbContextHelper;
        _sender = sender;
        _time = time;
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

    private async Task TickAsync()
    {
        await using var db = _dbContextHelper.GetDbContext();
        var now = _time.GetUtcNow().UtcDateTime;

        await DeleteOldRowsAsync(db, now);
        await SkipStaleRowsAsync(db, now);

        var rows = await db.AdhocNotifications.AsNoTracking()
            .Where(n => n.Status == AdhocNotificationStatus.Pending && n.NextAttemptAt <= now)
            .OrderBy(n => n.Id)
            .Take(BatchSize)
            .ToListAsync();
        if (rows.Count == 0)
        {
            return;
        }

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

        foreach (var row in rows)
        {
            try
            {
                await SendAsync(db, serviceAccountJson, row, now);
            }
            catch (Exception e)
            {
                // One failing row retries on its own schedule; it must not sink the rest of the batch.
                Console.WriteLine($"fail: AdhocNotificationJob row {row.Id} - {e.Message}");
                SentrySdk.CaptureException(e);
                await RetryLaterAsync(db, row, now, e.Message);
            }
        }
    }

    private async Task SendAsync(BackendConfigurationPnDbContext db, string serviceAccountJson,
        AdhocNotification row, DateTime now)
    {
        var tokens = row.RecipientSiteId is { } siteId
            ? await AdhocReminderJob.SelectRecipientTokens(db.DeviceTokens, [siteId]).ToListAsync()
            : [];
        if (tokens.Count == 0)
        {
            await SetStatusAsync(db, row.Id, AdhocNotificationStatus.Skipped, row.Attempts, row.NextAttemptAt, null,
                "no device token", now);
            return;
        }

        var (title, body) = ReadPayload(row.PayloadJson);
        var messages = tokens.Select(token => new Message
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

        if (delivered > 0)
        {
            await SetStatusAsync(db, row.Id, AdhocNotificationStatus.Sent, row.Attempts, row.NextAttemptAt, now, null,
                now);
        }
        else if (credentialFault)
        {
            var fault =
                $"AdhocNotificationJob - every message for notification {row.Id} failed with SenderIdMismatch: " +
                $"a credential fault ({AdhocReminderJob.ServiceAccountJsonKey}), not dead tokens. Pruning nothing; " +
                $"retrying in {CredentialFaultRetry.TotalMinutes} minutes without counting an attempt.";
            Console.WriteLine($"fail: {fault}");
            SentrySdk.CaptureMessage(fault, SentryLevel.Error);
            await SetStatusAsync(db, row.Id, AdhocNotificationStatus.Pending, row.Attempts,
                now + CredentialFaultRetry, null, "credential fault (SenderIdMismatch)", now);
        }
        else if (transient > 0)
        {
            await RetryLaterAsync(db, row, now, $"{transient} transient send failure(s)");
        }
        else
        {
            // Every token was dead and has been pruned: nobody left to reach.
            await SetStatusAsync(db, row.Id, AdhocNotificationStatus.Skipped, row.Attempts, row.NextAttemptAt, null,
                "no live device token", now);
        }
    }

    /// <summary>Attempts + 1; the next try after 2^(attempts - 1) minutes, Failed at <see cref="MaxAttempts"/>.</summary>
    private static Task RetryLaterAsync(BackendConfigurationPnDbContext db, AdhocNotification row, DateTime now,
        string error)
    {
        var attempts = row.Attempts + 1;
        return attempts >= MaxAttempts
            ? SetStatusAsync(db, row.Id, AdhocNotificationStatus.Failed, attempts, row.NextAttemptAt, null, error, now)
            : SetStatusAsync(db, row.Id, AdhocNotificationStatus.Pending, attempts,
                now + TimeSpan.FromMinutes(Math.Pow(2, attempts - 1)), null, error, now);
    }

    /// <summary>A direct column update: AdhocNotifications has no Versions table (spec §4.4).</summary>
    private static Task SetStatusAsync(BackendConfigurationPnDbContext db, int id, AdhocNotificationStatus status,
        int attempts, DateTime nextAttemptAt, DateTime? sentAt, string lastError, DateTime now)
    {
        var error = lastError is { Length: > LastErrorLength } ? lastError[..LastErrorLength] : lastError;
        return db.AdhocNotifications.Where(n => n.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.Status, status)
            .SetProperty(n => n.Attempts, attempts)
            .SetProperty(n => n.NextAttemptAt, nextAttemptAt)
            .SetProperty(n => n.SentAt, sentAt)
            .SetProperty(n => n.LastError, error)
            .SetProperty(n => n.UpdatedAt, now));
    }

    private static Task SkipStaleRowsAsync(BackendConfigurationPnDbContext db, DateTime now)
    {
        var staleBefore = now - StaleAfter;
        return db.AdhocNotifications
            .Where(n => n.Status == AdhocNotificationStatus.Pending && n.CreatedAt < staleBefore)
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
