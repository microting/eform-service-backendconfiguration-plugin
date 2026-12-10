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
using System.Linq;
using System.Threading.Tasks;
using Castle.MicroKernel.Registration;
using Castle.Windsor;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Installers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// <c>AdhocNotificationJob</c> (spec §15, decision J16) through <c>ExecuteInner</c> against the migrated test
/// database of <see cref="AdhocReminderJobDatabase"/>, with a fake FCM sender and a settable clock. Each test starts
/// with no notification rows, no device tokens and the service-account JSON set.
/// </summary>
[TestFixture]
public class AdhocNotificationJobTests
{
    private const int Site = 301;
    private const int TaskId = 4711;

    // Not a real key: the fake sender never parses it.
    private const string ServiceAccountJson = "{\"type\":\"service_account\",\"project_id\":\"adhoc-test\"}";

    private static readonly BackendConfigurationDbContextHelper DbHelper = new(AdhocReminderJobDatabase.ConnectionString);

    private FakeAdhocReminderSender _sender;
    private AdhocTestClock _clock;

    [SetUp]
    public async Task ResetAsync()
    {
        _sender = new FakeAdhocReminderSender();
        // 11:00 in Copenhagen: outside the default quiet hours (21:00-07:00), whatever time the test runs.
        _clock = new AdhocTestClock { UtcNow = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero) };

        await using var db = DbHelper.GetDbContext();
        await db.AdhocNotifications.ExecuteDeleteAsync();
        await db.UserNotificationPreferences.ExecuteDeleteAsync();
        await db.DeviceTokenVersions.ExecuteDeleteAsync();
        await db.DeviceTokens.ExecuteDeleteAsync();
        await db.PluginConfigurationValues.Where(x => x.Name == AdhocReminderJob.ServiceAccountJsonKey)
            .ExecuteDeleteAsync();
        db.PluginConfigurationValues.Add(new PluginConfigurationValue
        {
            Name = AdhocReminderJob.ServiceAccountJsonKey,
            Value = ServiceAccountJson,
        });
        await db.SaveChangesAsync();
    }

    [Test]
    public async Task PendingRow_WithToken_IsSent_WithTaskIdAndKind()
    {
        await TokenAsync("phone-1");
        var id = await RowAsync(AdhocNotificationType.CompletedToCreator);

        await TickAsync();

        var message = _sender.Sent.Single();
        Assert.That(_sender.SentTokens(), Is.EqualTo(new[] { "phone-1" }));
        Assert.That((message.Notification.Title, message.Notification.Body),
            Is.EqualTo(("Jane Doe har udført Skift filter", "Adhoc")));
        Assert.That(message.Data["taskId"], Is.EqualTo(TaskId.ToString()));
        Assert.That(message.Data["kind"], Is.EqualTo("completedToCreator"));
        Assert.That(message.Android.Notification.ChannelId, Is.EqualTo("high_importance_channel"));
        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.Attempts, row.SentAt.HasValue), Is.EqualTo((AdhocNotificationStatus.Sent, 0, true)));
    }

    [Test]
    public async Task NoToken_IsSkipped()
    {
        await TokenAsync("eform-phone", appId: "eform");
        var id = await RowAsync();

        await TickAsync();

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Skipped));
    }

    [Test]
    public async Task TransientFailure_BacksOff_ThenFailsAtFive()
    {
        await TokenAsync("phone-1");
        _sender.Outcome = _ => new AdhocSendOutcome(false, MessagingErrorCode.Unavailable);
        var id = await RowAsync();
        var start = _clock.UtcNow;

        var minutes = 0;
        foreach (var backoff in new[] { 1, 2, 4, 8 })
        {
            await TickAsync(start.AddMinutes(minutes));
            var row = await ReloadAsync(id);
            Assert.That(row.Status, Is.EqualTo(AdhocNotificationStatus.Pending));
            Assert.That(row.NextAttemptAt, Is.EqualTo(start.AddMinutes(minutes + backoff).UtcDateTime)
                .Within(TimeSpan.FromSeconds(1)));

            await TickAsync(start.AddMinutes(minutes + backoff).AddSeconds(-5));
            Assert.That((await ReloadAsync(id)).Attempts, Is.EqualTo(row.Attempts), "not before NextAttemptAt");
            minutes += backoff;
        }

        await TickAsync(start.AddMinutes(minutes));
        var failed = await ReloadAsync(id);
        Assert.That((failed.Status, failed.Attempts), Is.EqualTo((AdhocNotificationStatus.Failed, 5)));
        Assert.That(_sender.Sent, Has.Count.EqualTo(5));
    }

    [Test]
    public async Task CredentialFaultBatch_DoesNotCountAnAttempt()
    {
        await TokenAsync("phone-1");
        await TokenAsync("phone-2");
        _sender.Outcome = _ => new AdhocSendOutcome(false, MessagingErrorCode.SenderIdMismatch);
        var id = await RowAsync();

        await TickAsync();

        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.Attempts), Is.EqualTo((AdhocNotificationStatus.Pending, 0)));
        Assert.That(row.NextAttemptAt, Is.EqualTo(_clock.UtcNow.AddMinutes(5).UtcDateTime).Within(TimeSpan.FromSeconds(1)));
        await using var db = DbHelper.GetDbContext();
        Assert.That(await db.DeviceTokens.CountAsync(t => t.WorkflowState == "created"), Is.EqualTo(2),
            "a credential fault prunes nothing");
    }

    [Test]
    public async Task DeadToken_IsPruned_RowSentIfAnotherTokenDelivered()
    {
        await TokenAsync("dead");
        await TokenAsync("live");
#pragma warning disable CS0618
        _sender.Outcome = m => m.Token == "dead"
            ? new AdhocSendOutcome(false, MessagingErrorCode.Unregistered)
            : new AdhocSendOutcome(true, null);
#pragma warning restore CS0618
        var id = await RowAsync();

        await TickAsync();

        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
        await using var db = DbHelper.GetDbContext();
        Assert.That(await db.DeviceTokens.Where(t => t.WorkflowState == "created").Select(t => t.FcmToken).ToListAsync(),
            Is.EqualTo(new[] { "live" }));
    }

    [Test]
    public async Task FutureNextAttempt_IsNotTouched()
    {
        await TokenAsync("phone-1");
        var id = await RowAsync(nextAttemptAt: _clock.UtcNow.AddMinutes(3).UtcDateTime);

        await TickAsync();

        Assert.That(_sender.Sent, Is.Empty);
        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.Attempts), Is.EqualTo((AdhocNotificationStatus.Pending, 0)));
    }

    [Test]
    public async Task StaleRow_IsSkipped()
    {
        await TokenAsync("phone-1");
        var id = await RowAsync();
        await TickAsync(_clock.UtcNow.AddHours(25));

        Assert.That(_sender.Sent, Is.Empty);
        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "stale")));
    }

    [Test]
    public async Task MissingServiceAccount_SendsNothing()
    {
        await using (var db = DbHelper.GetDbContext())
        {
            await db.PluginConfigurationValues.Where(x => x.Name == AdhocReminderJob.ServiceAccountJsonKey)
                .ExecuteDeleteAsync();
        }

        await TokenAsync("phone-1");
        var id = await RowAsync();

        await TickAsync();

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That(_sender.Prepared, Is.Empty);
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));
    }

    [Test]
    public async Task OldNonPendingRows_AreDeletedAfter90Days()
    {
        var old = await RowAsync();
        var recent = await RowAsync();
        var pending = await RowAsync(nextAttemptAt: _clock.UtcNow.AddDays(1).UtcDateTime);
        var now = _clock.UtcNow.UtcDateTime;
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocNotifications.Where(n => n.Id == old).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, AdhocNotificationStatus.Sent)
                .SetProperty(n => n.UpdatedAt, now.AddDays(-91)));
            await db.AdhocNotifications.Where(n => n.Id == recent).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, AdhocNotificationStatus.Failed)
                .SetProperty(n => n.UpdatedAt, now.AddDays(-89)));
            await db.AdhocNotifications.Where(n => n.Id == pending)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.UpdatedAt, now.AddDays(-91)));
        }

        await TickAsync();

        await using var check = DbHelper.GetDbContext();
        Assert.That(await check.AdhocNotifications.Select(n => n.Id).OrderBy(x => x).ToListAsync(),
            Is.EqualTo(new[] { recent, pending }.Order()));
    }

    [Test]
    public async Task OverlappingTick_ReturnsImmediately()
    {
        await TokenAsync("phone-1");
        var id = await RowAsync();

        using (await AdhocNotificationJob.HoldGateAsync())
        {
            await TickAsync();
        }

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));
    }

    [Test]
    public async Task TwoInstances_OverOneDatabase_SendEachRowExactlyOnce()
    {
        await TokenAsync("phone-1");
        var ids = new int[20];
        for (var i = 0; i < ids.Length; i++)
        {
            ids[i] = await RowAsync();
        }

        // Two service instances (pods) tick at the same moment; the process-local gate does not span them.
        var other = new FakeAdhocReminderSender();
        await Task.WhenAll(
            Task.Run(() => AdhocJobs.Notification(DbHelper, _sender, _clock).TickAsync()),
            Task.Run(() => AdhocJobs.Notification(DbHelper, other, _clock).TickAsync()));

        Assert.That(_sender.Sent.Count + other.Sent.Count, Is.EqualTo(ids.Length), "every row once, none twice");
        await using var db = DbHelper.GetDbContext();
        Assert.That(await db.AdhocNotifications.CountAsync(n => ids.Contains(n.Id)
            && n.Status == AdhocNotificationStatus.Sent), Is.EqualTo(ids.Length));
    }

    [Test]
    public async Task CrashAfterSend_LeavesTheRowLeased_NotResentAtOnce()
    {
        await TokenAsync("phone-1");
        var id = await RowAsync();
        await using (var db = DbHelper.GetDbContext())
        {
            // A tick claimed the row and died after sending, before it wrote the outcome.
            var row = await db.AdhocNotifications.AsNoTracking().SingleAsync(n => n.Id == id);
            Assert.That(await AdhocNotificationJob.ClaimAsync(db, row, _clock.UtcNow.UtcDateTime), Is.Not.Null);
            Assert.That(await AdhocNotificationJob.ClaimAsync(db, row, _clock.UtcNow.UtcDateTime), Is.Null,
                "a row is claimed once");
        }

        var start = _clock.UtcNow;
        await TickAsync(start.AddMinutes(1));
        Assert.That(_sender.Sent, Is.Empty, "leased: not resent at once");
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));

        await TickAsync(start + AdhocNotificationJob.Lease + TimeSpan.FromSeconds(1));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1), "retried once the lease ran out");
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public void Kind_IsTheWireName()
    {
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.Assigned), Is.EqualTo("assigned"));
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.Resent), Is.EqualTo("resent"));
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.CompletedToCreator),
            Is.EqualTo("completedToCreator"));
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.SubmittedToLeaders),
            Is.EqualTo("submittedToLeaders"));
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.Comment), Is.EqualTo("comment"));
        Assert.That(AdhocNotificationJob.Kind(AdhocNotificationType.Overdue), Is.EqualTo("overdue"));
    }

    /// <summary>Core.cs resolves the job from Windsor on every one-minute tick, as it does the reminder job.</summary>
    [Test]
    public void Container_ResolvesTheJob()
    {
        using var container = new WindsorContainer();
        container.Register(
            Component.For<BackendConfigurationDbContextHelper>().Instance(new BackendConfigurationDbContextHelper("Server=unused")),
            Component.For<ChemicalDbContextHelper>().Instance(new ChemicalDbContextHelper("Server=unused")),
            Component.For<IAdhocReminderSender>().ImplementedBy<FirebaseAdhocReminderSender>(),
            Component.For<IAdhocGroupMembers>().Instance(new FakeAdhocGroupMembers()),
            Component.For<IAdhocSiteLanguages>().Instance(new FakeAdhocSiteLanguages()),
            Component.For<IAdhocEmailSender>().Instance(new FakeAdhocEmailSender()),
            Component.For<AdhocOverdueScanner>(),
            Component.For<AdhocNotificationJob>());
        container.Install(new ChemicalJobsInstaller(
            () => throw new InvalidOperationException("not opened while resolving"),
            () => throw new InvalidOperationException("not read while resolving")));

        Assert.That(container.Resolve<AdhocNotificationJob>(), Is.Not.Null);
    }

    // ---------------------------------------------------------------- helpers

    private Task TickAsync(DateTimeOffset? at = null)
    {
        if (at != null)
        {
            _clock.UtcNow = at.Value;
        }

        return AdhocJobs.Notification(DbHelper, _sender, _clock).ExecuteInner();
    }

    private async Task<int> RowAsync(AdhocNotificationType type = AdhocNotificationType.Assigned,
        DateTime? nextAttemptAt = null)
    {
        await using var db = DbHelper.GetDbContext();
        var row = new AdhocNotification
        {
            Type = type,
            AdhocTaskId = TaskId,
            RecipientSiteId = Site,
            Channel = AdhocNotificationChannel.Push,
            PayloadJson = type == AdhocNotificationType.CompletedToCreator
                ? "{\"title\":\"Jane Doe har udført Skift filter\",\"body\":\"Adhoc\"}"
                : "{\"title\":\"Jane Doe har givet dig en opgave\",\"body\":\"Skift filter · Adhoc\"}",
            Status = AdhocNotificationStatus.Pending,
            NextAttemptAt = nextAttemptAt ?? _clock.UtcNow.UtcDateTime,
            DedupeKey = $"{(int)type}:{TaskId}:s{Site}:{Guid.NewGuid():N}",
        };
        await row.Create(db);
        return row.Id;
    }

    private static async Task TokenAsync(string fcmToken, string appId = AdhocReminderJob.AdhocAppId)
    {
        await using var db = DbHelper.GetDbContext();
        await new DeviceToken
        {
            AppId = appId,
            InstallationId = Guid.NewGuid().ToString("N"),
            FcmToken = fcmToken,
            SdkSiteId = Site,
            Platform = "android",
        }.Create(db);
    }

    private static async Task<AdhocNotification> ReloadAsync(int id)
    {
        await using var db = DbHelper.GetDbContext();
        return await db.AdhocNotifications.AsNoTracking().SingleAsync(n => n.Id == id);
    }
}
