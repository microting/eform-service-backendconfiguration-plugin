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
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// Each recipient's own preferences at send time (phase 4): categories switched off skip the row, quiet hours hold it
/// until the window ends (then it is sent once), and a held row never goes stale.
/// </summary>
[TestFixture]
public class AdhocNotificationPrefsJobTests : AdhocOutboxTestBase
{
    private static readonly DateTimeOffset At2200 = new(2026, 12, 10, 21, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Next0700 = new(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc);

    [SetUp]
    public Task TokenForSite() => TokenAsync();

    [Test]
    public async Task StoredDefaultsRow_At2200_IsHeldTill0700_ThenSentOnce()
    {
        // A worker who uses the new app's settings has a row; with the defaults, quiet hours are 21:00-07:00.
        await PrefsAsync(_ => { });
        Clock.UtcNow = At2200;
        var id = await PushRowAsync();

        await TickAsync();
        Assert.That(Sender.Sent, Is.Empty);
        var held = await ReloadAsync(id);
        Assert.That((held.Status, held.Attempts, held.NextAttemptAt, held.LastError),
            Is.EqualTo((AdhocNotificationStatus.Pending, 0, Next0700, "quiet hours")));

        await TickAsync(new DateTimeOffset(Next0700).AddMinutes(-1));
        Assert.That(Sender.Sent, Is.Empty, "still quiet at 06:59");

        await TickAsync(new DateTimeOffset(Next0700));
        await TickAsync(new DateTimeOffset(Next0700).AddMinutes(1));
        Assert.That(Sender.Sent, Has.Count.EqualTo(1), "sent once when the window ends");
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    /// <summary>Owner decision 2026-12-10: a worker without a stored row (old app) keeps today's behaviour.</summary>
    [TestCase(AdhocNotificationType.Assigned)]
    [TestCase(AdhocNotificationType.Resent)]
    [TestCase(AdhocNotificationType.CompletedToCreator)]
    [TestCase(AdhocNotificationType.Comment)]
    public async Task NoPrefsRow_At2200_IsSentAtOnce(AdhocNotificationType type)
    {
        Clock.UtcNow = At2200;
        var id = await PushRowAsync(type);

        await TickAsync();

        Assert.That(Sender.Sent, Has.Count.EqualTo(1));
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public async Task RemovedPrefsRow_CountsAsNoRow()
    {
        await PrefsAsync(_ => { });
        await using (var db = DbHelper.GetDbContext())
        {
            await db.UserNotificationPreferences.ExecuteUpdateAsync(s => s.SetProperty(p => p.WorkflowState, "removed"));
        }

        Clock.UtcNow = At2200;
        await PushRowAsync();

        await TickAsync();

        Assert.That(Sender.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task NoPrefsRow_At1000_IsSent()
    {
        var id = await PushRowAsync();

        await TickAsync();

        Assert.That(Sender.Sent, Has.Count.EqualTo(1));
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public async Task QuietHoursOff_At2200_IsSent()
    {
        await PrefsAsync(p => p.QuietHoursEnabled = false);
        Clock.UtcNow = At2200;
        await PushRowAsync();

        await TickAsync();

        Assert.That(Sender.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task OwnWindow_IsUsed()
    {
        // 12:00-13:00 local; 12:30 local = 11:30Z.
        await PrefsAsync(p => { p.QuietStartMinutes = 720; p.QuietEndMinutes = 780; });
        Clock.UtcNow = new DateTimeOffset(2026, 12, 10, 11, 30, 0, TimeSpan.Zero);
        var id = await PushRowAsync();

        await TickAsync();
        Assert.That(Sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(id)).NextAttemptAt, Is.EqualTo(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc)));

        await TickAsync(At2200);
        Assert.That(Sender.Sent, Has.Count.EqualTo(1), "22:00 is outside this worker's own window");
    }

    [Test]
    public async Task NewTaskOff_SkipsAssignedAndSubmitted()
    {
        await PrefsAsync(p => p.NewTaskEnabled = false);
        var assigned = await PushRowAsync(AdhocNotificationType.Assigned);
        var resent = await PushRowAsync(AdhocNotificationType.Resent);
        var submitted = await PushRowAsync(AdhocNotificationType.SubmittedToLeaders);
        var comment = await PushRowAsync(AdhocNotificationType.Comment);

        await TickAsync();

        foreach (var id in new[] { assigned, resent, submitted })
        {
            var row = await ReloadAsync(id);
            Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "muted by preferences")));
        }

        Assert.That((await ReloadAsync(comment)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public async Task CommentOff_SkipsComment_NotAssigned()
    {
        await PrefsAsync(p => p.CommentEnabled = false);
        var comment = await PushRowAsync(AdhocNotificationType.Comment);
        var assigned = await PushRowAsync(AdhocNotificationType.Assigned);

        await TickAsync();

        Assert.That((await ReloadAsync(comment)).Status, Is.EqualTo(AdhocNotificationStatus.Skipped));
        Assert.That((await ReloadAsync(assigned)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public async Task CompletedOff_SkipsCompletedToCreator()
    {
        await PrefsAsync(p => p.CompletedEnabled = false);
        var id = await PushRowAsync(AdhocNotificationType.CompletedToCreator);

        await TickAsync();

        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Skipped));
        Assert.That(Sender.Sent, Is.Empty);
    }

    [Test]
    public async Task OverdueOff_SkipsOverdue()
    {
        await PrefsAsync(p => p.OverdueEnabled = false);
        var task = await TaskAsync();
        var id = await PushRowAsync(AdhocNotificationType.Overdue, task.Id);

        await TickAsync();

        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "muted by preferences")));
    }

    [Test]
    public async Task OtherWorkersPrefs_DoNotApply()
    {
        await PrefsAsync(p => p.NewTaskEnabled = false, OtherSite);
        await PrefsAsync(p => p.NewTaskEnabled = true);
        var id = await PushRowAsync();

        await TickAsync();

        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }

    [Test]
    public async Task Held_DoesNotCountAnAttempt()
    {
        await PrefsAsync(_ => { });
        Clock.UtcNow = At2200;
        var id = await PushRowAsync();

        await TickAsync();
        await TickAsync(At2200.AddMinutes(30));

        Assert.That((await ReloadAsync(id)).Attempts, Is.Zero);
    }

    [Test]
    public async Task HeldRow_IsNotStale()
    {
        // Held 30 h ahead (a summary or a long window): 25 h after it was written it is still Pending.
        var id = await PushRowAsync(nextAttemptAt: Clock.UtcNow.AddHours(30).UtcDateTime);

        await TickAsync(Clock.UtcNow.AddHours(25));

        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));
    }

    [Test]
    public async Task WaitingRowWithoutCredential_StillGoesStale()
    {
        await SetSettingAsync(AdhocReminderJob.ServiceAccountJsonKey, null);
        var id = await PushRowAsync();
        await TickAsync();
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending), "waits for the key");

        await TickAsync(Clock.UtcNow.AddHours(25));

        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "stale")));
    }

    [Test]
    public async Task Overdue_ForClosedTask_IsSkippedAtSend()
    {
        var task = await TaskAsync();
        var id = await PushRowAsync(AdhocNotificationType.Overdue, task.Id);
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocTasks.Where(t => t.Id == task.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, AdhocTaskStatus.Done));
        }

        await TickAsync();

        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "task closed")));
        Assert.That(Sender.Sent, Is.Empty);
    }
}
