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
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// Phase 4 outbox fixtures over <see cref="AdhocReminderJobDatabase"/>: one property with site <see cref="Site"/>,
/// push dispatch on, the service-account JSON set, Europe/Copenhagen, fake FCM and e-mail, a settable clock.
/// </summary>
public abstract class AdhocOutboxTestBase
{
    protected const int Site = 301;
    protected const int OtherSite = 302;

    // Not a real key: the fake sender never parses it.
    private const string ServiceAccountJson = "{\"type\":\"service_account\",\"project_id\":\"adhoc-test\"}";

    protected static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    protected static readonly BackendConfigurationDbContextHelper DbHelper = new(AdhocReminderJobDatabase.ConnectionString);

    protected FakeAdhocReminderSender Sender;
    protected FakeAdhocEmailSender Email;
    protected FakeAdhocGroupMembers Groups;
    protected FakeAdhocSiteLanguages Languages;
    protected AdhocTestClock Clock;
    protected int PropertyId;

    [SetUp]
    public async Task ResetOutboxAsync()
    {
        Sender = new FakeAdhocReminderSender();
        Email = new FakeAdhocEmailSender();
        Groups = new FakeAdhocGroupMembers();
        Languages = new FakeAdhocSiteLanguages();
        Clock = new AdhocTestClock(Copenhagen) { UtcNow = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero) };

        await using var db = DbHelper.GetDbContext();
        await db.AdhocNotifications.ExecuteDeleteAsync();
        await db.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await db.UserNotificationPreferences.ExecuteDeleteAsync();
        await db.AdhocTaskGroupAssignmentVersions.ExecuteDeleteAsync();
        await db.AdhocTaskGroupAssignments.ExecuteDeleteAsync();
        await db.AdhocTaskAssignmentVersions.ExecuteDeleteAsync();
        await db.AdhocTaskAssignments.ExecuteDeleteAsync();
        await db.AdhocTaskVersions.ExecuteDeleteAsync();
        await db.AdhocTasks.ExecuteDeleteAsync();
        await db.PropertyWorkerVersions.ExecuteDeleteAsync();
        await db.PropertyWorkers.ExecuteDeleteAsync();
        await db.DeviceTokenVersions.ExecuteDeleteAsync();
        await db.DeviceTokens.ExecuteDeleteAsync();
        await db.PluginConfigurationValues
            .Where(x => x.Name == AdhocReminderJob.ServiceAccountJsonKey
                        || x.Name == AdhocOverdueScanner.DispatchPushEnabledKey
                        || x.Name == AdhocOverdueScanner.OverdueMorningMinutesKey
                        || x.Name == AdhocTimeZone.SettingName
                        || x.Name == AdhocReminderJob.AccessEnforcedKey)
            .ExecuteDeleteAsync();

        var property = new Property { Name = "Example Farm A/S", Address = "Eksempelvej 1" };
        await property.Create(db);
        PropertyId = property.Id;
        await new PropertyWorker { PropertyId = PropertyId, WorkerId = Site }.Create(db);
        await new PropertyWorker { PropertyId = PropertyId, WorkerId = OtherSite }.Create(db);

        await SetSettingAsync(AdhocReminderJob.ServiceAccountJsonKey, ServiceAccountJson);
        await SetSettingAsync(AdhocOverdueScanner.DispatchPushEnabledKey, "true");
    }

    protected static async Task SetSettingAsync(string name, string value)
    {
        await using var db = DbHelper.GetDbContext();
        await db.PluginConfigurationValues.Where(x => x.Name == name).ExecuteDeleteAsync();
        if (value != null)
        {
            db.PluginConfigurationValues.Add(new PluginConfigurationValue { Name = name, Value = value });
            await db.SaveChangesAsync();
        }
    }

    protected AdhocNotificationJob Job(FakeAdhocReminderSender sender = null) =>
        AdhocJobs.Notification(DbHelper, sender ?? Sender, Clock, Email, Groups, Languages);

    protected AdhocOverdueScanner Scanner() => new(Groups, Languages);

    /// <summary>One tick at <paramref name="utc"/> (or the clock's time).</summary>
    protected Task TickAsync(DateTimeOffset? utc = null)
    {
        if (utc != null)
        {
            Clock.UtcNow = utc.Value;
        }

        return Job().ExecuteInner();
    }

    /// <summary>A tick at this Copenhagen wall-clock time.</summary>
    protected Task TickAtLocalAsync(DateTime local)
    {
        Clock.LocalNow = local;
        return Job().ExecuteInner();
    }

    protected async Task<AdhocTaskEntity> TaskAsync(Action<AdhocTaskEntity> configure = null, params int[] assigned)
    {
        await using var db = DbHelper.GetDbContext();
        var task = new AdhocTaskEntity { Title = "Lækage i stald 3", PropertyId = PropertyId, Status = AdhocTaskStatus.New };
        configure?.Invoke(task);
        await task.Create(db);
        foreach (var site in assigned.Length == 0 ? [Site] : assigned)
        {
            await new AdhocTaskAssignment { AdhocTaskId = task.Id, WorkerId = site }.Create(db);
        }

        return task;
    }

    /// <summary>Marks the task removed (Create always writes WorkflowState created).</summary>
    protected static async Task RemoveTaskAsync(int taskId)
    {
        await using var db = DbHelper.GetDbContext();
        await db.AdhocTasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.WorkflowState, Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed));
    }

    protected static async Task TokenAsync(int site = Site, string fcmToken = "phone-1",
        string appId = AdhocReminderJob.AdhocAppId)
    {
        await using var db = DbHelper.GetDbContext();
        await new DeviceToken
        {
            AppId = appId, InstallationId = Guid.NewGuid().ToString("N"), FcmToken = fcmToken, SdkSiteId = site,
            Platform = "android",
        }.Create(db);
    }

    /// <summary>The worker's own prefs row for the Adhoc app.</summary>
    protected static async Task PrefsAsync(Action<UserNotificationPreference> configure, int site = Site)
    {
        await using var db = DbHelper.GetDbContext();
        var row = UserNotificationPreferenceDefaults.ForSite(site, AdhocReminderJob.AdhocAppId);
        configure(row);
        await row.Create(db);
    }

    protected async Task<int> PushRowAsync(AdhocNotificationType type = AdhocNotificationType.Assigned,
        int taskId = 4711, int site = Site, DateTime? nextAttemptAt = null)
    {
        await using var db = DbHelper.GetDbContext();
        var row = new AdhocNotification
        {
            Type = type,
            AdhocTaskId = taskId,
            RecipientSiteId = site,
            Channel = AdhocNotificationChannel.Push,
            PayloadJson = "{\"title\":\"Jane Doe har givet dig en opgave\",\"body\":\"Lækage i stald 3 · Adhoc\"}",
            Status = AdhocNotificationStatus.Pending,
            NextAttemptAt = nextAttemptAt ?? Clock.UtcNow.UtcDateTime,
            DedupeKey = $"{(int)type}:{taskId}:s{site}:{Guid.NewGuid():N}",
        };
        await row.Create(db);
        return row.Id;
    }

    protected async Task<int> EmailRowAsync(int taskId, string to, bool summary, DateTime? nextAttemptAt = null,
        string line = null)
    {
        await using var db = DbHelper.GetDbContext();
        object payload = summary
            ? new { mode = "summary", to, subject = "Adhoc: {n} opgaver venter på fordeling",
                subjectOne = "Adhoc: 1 opgave venter på fordeling",
                line = line ?? "Lækage i stald 3 (sendt ind af Jane Doe)" }
            : new { mode = "event", to, title = "Jane Doe har sendt en opgave ind",
                body = "Lækage i stald 3\n\nOpgaven venter i Adhoc under \"Til fordeling\"." };
        var row = new AdhocNotification
        {
            Type = AdhocNotificationType.SubmittedToLeaders,
            AdhocTaskId = taskId,
            RecipientSiteId = Site,
            Channel = AdhocNotificationChannel.Email,
            PayloadJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Status = AdhocNotificationStatus.Pending,
            NextAttemptAt = nextAttemptAt ?? Clock.UtcNow.UtcDateTime,
            DedupeKey = $"4:{taskId}:s{Site}:{Guid.NewGuid():N}",
        };
        await row.Create(db);
        return row.Id;
    }

    protected static async Task<AdhocNotification> ReloadAsync(int id)
    {
        await using var db = DbHelper.GetDbContext();
        return await db.AdhocNotifications.AsNoTracking().SingleAsync(n => n.Id == id);
    }

    protected static async Task<List<AdhocNotification>> RowsAsync(AdhocNotificationType type)
    {
        await using var db = DbHelper.GetDbContext();
        return await db.AdhocNotifications.AsNoTracking().Where(n => n.Type == type).OrderBy(n => n.Id).ToListAsync();
    }
}
