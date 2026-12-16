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
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using MySqlConnector;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// Writes the Overdue push (D-14, phase 4) into the outbox once per deadline, in <see cref="AdhocNotificationJob"/>'s
/// tick, only while AdhocDispatchPushEnabled is on. A New/InProgress task whose deadline has passed is notified at the
/// deadline instant when it has a time of day, else the next local morning at
/// <see cref="OverdueMorningMinutesKey"/> (07:00); never later than <see cref="CatchUp"/> after that (no burst on
/// rollout). One row per reminder recipient, keyed <c>6:{task}:s{site}:d{yyyyMMddHHmm}</c> of the local deadline
/// (date-only: 2359), so moving the deadline re-arms it. The recipient's overdue switch and quiet hours apply when the
/// row is sent, not here.
/// </summary>
public sealed class AdhocOverdueScanner(IAdhocGroupMembers groups, IAdhocSiteLanguages languages)
{
    internal const string DispatchPushEnabledKey = "BackendConfigurationSettings:AdhocDispatchPushEnabled";
    internal const string OverdueMorningMinutesKey = "BackendConfigurationSettings:AdhocOverdueMorningMinutes";
    internal const int DefaultMorningMinutes = 7 * 60;
    internal static readonly TimeSpan CatchUp = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>Writes the due Overdue rows; returns how many this call inserted.</summary>
    internal async Task<int> ScanAsync(BackendConfigurationPnDbContext db, DateTime nowUtc)
    {
        if (!await FlagAsync(db, DispatchPushEnabledKey))
        {
            return 0;
        }

        var morning = await MorningMinutesAsync(db);
        var zone = await AdhocTimeZone.ResolveAsync(db);
        var today = AdhocDeadline.Today(nowUtc, zone);
        var first = today.AddDays(-2);
        // A legacy Deadline is a UTC instant near local midnight; a day either side covers any zone.
        var legacyFrom = first.AddDays(-1).ToDateTime(TimeOnly.MinValue);
        var legacyTo = today.AddDays(2).ToDateTime(TimeOnly.MinValue);

        var candidates = await db.AdhocTasks.AsNoTracking()
            .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed)
            .Where(t => t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress)
            .Where(t => (t.DeadlineDate != null && t.DeadlineDate >= first && t.DeadlineDate <= today)
                        || (t.DeadlineDate == null && t.Deadline != null && t.Deadline >= legacyFrom
                            && t.Deadline < legacyTo))
            .ToListAsync();

        var written = 0;
        foreach (var task in candidates)
        {
            var date = task.DeadlineDate ?? AdhocDeadline.FromLegacy(task.Deadline!.Value, zone);
            if (date < first || date > today)
            {
                continue;
            }

            // Timed: the deadline instant. Date-only: the first local morning after the day ends.
            var notifyAt = task.DeadlineTimeMinutes is { } minutes
                ? AdhocDeadline.EffectiveUtc(date, minutes, zone)
                : AdhocLocalTime.NextLocalOccurrenceUtc(
                    AdhocDeadline.EffectiveUtc(date, AdhocLocalTime.EndOfDayMinutes, zone), zone, morning);
            if (nowUtc < notifyAt || nowUtc >= notifyAt + CatchUp)
            {
                continue;
            }

            written += await WriteRowsAsync(db, task, date, nowUtc);
        }

        return written;
    }

    private async Task<int> WriteRowsAsync(BackendConfigurationPnDbContext db, AdhocTaskEntity task, DateOnly date,
        DateTime nowUtc)
    {
        var sites = await AdhocReminderJob.RecipientSiteIdsAsync(db, task, groups);
        if (sites.Count == 0)
        {
            return 0;
        }

        var minutes = task.DeadlineTimeMinutes ?? AdhocLocalTime.EndOfDayMinutes;
        var stamp = date.ToDateTime(TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minutes)))
            .ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var keys = sites.ToDictionary(site => $"{(int)AdhocNotificationType.Overdue}:{task.Id}:s{site}:d{stamp}");
        var existing = await ExistingKeysAsync(db, keys.Keys);
        var missing = keys.Where(k => !existing.Contains(k.Key)).ToList();
        if (missing.Count == 0)
        {
            return 0;
        }

        var languageBySite = await languages.LanguageCodesAsync(missing.Select(k => k.Value).ToList());
        var written = 0;
        foreach (var (key, site) in missing)
        {
            var (title, body) = AdhocOverdueTexts.Render(task.Title ?? "", languageBySite.GetValueOrDefault(site));
            try
            {
                await new AdhocNotification
                {
                    Type = AdhocNotificationType.Overdue,
                    AdhocTaskId = task.Id,
                    RecipientSiteId = site,
                    Channel = AdhocNotificationChannel.Push,
                    PayloadJson = JsonSerializer.Serialize(new { title, body }, PayloadJson),
                    Status = AdhocNotificationStatus.Pending,
                    Attempts = 0,
                    NextAttemptAt = nowUtc,
                    DedupeKey = key,
                }.Create(db);
                written++;
            }
            catch (DbUpdateException e) when (e.InnerException is MySqlException
                                              {
                                                  ErrorCode: MySqlErrorCode.DuplicateKeyEntry
                                              })
            {
                // Another instance wrote this key in the same minute: one row is enough.
                db.ChangeTracker.Clear();
            }
        }

        return written;
    }

    /// <summary>The keys of <paramref name="keys"/> already in the outbox (removed rows included).</summary>
    private static async Task<HashSet<string>> ExistingKeysAsync(BackendConfigurationPnDbContext db,
        IEnumerable<string> keys)
    {
        var keyList = keys.ToList();
        return (await db.AdhocNotifications.AsNoTracking()
                .Where(n => keyList.Contains(n.DedupeKey))
                .Select(n => n.DedupeKey)
                .ToListAsync())
            .ToHashSet();
    }

    private static async Task<bool> FlagAsync(BackendConfigurationPnDbContext db, string name)
    {
        var value = await ValueAsync(db, name);
        return bool.TryParse(value?.Trim(), out var on) && on;
    }

    private static async Task<int> MorningMinutesAsync(BackendConfigurationPnDbContext db) =>
        int.TryParse((await ValueAsync(db, OverdueMorningMinutesKey))?.Trim(), out var minutes)
        && minutes is >= 0 and < AdhocLocalTime.MinutesPerDay
            ? minutes
            : DefaultMorningMinutes;

    private static Task<string> ValueAsync(BackendConfigurationPnDbContext db, string name) =>
        db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync();
}
