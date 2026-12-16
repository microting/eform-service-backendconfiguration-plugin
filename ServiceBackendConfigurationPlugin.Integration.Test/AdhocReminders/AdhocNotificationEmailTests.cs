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
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// The leader e-mail of the outbox (phase 4): per event at once, or one daily summary per address; never without the
/// tenant's mail key or to a synthetic phone address; nothing ever leaves the test (fake sender).
/// </summary>
[TestFixture]
public class AdhocNotificationEmailTests : AdhocOutboxTestBase
{
    private const string Leader = "leader@example.com";

    [Test]
    public async Task PerEvent_IsSentToThePayloadAddress()
    {
        var id = await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        Assert.That(Email.Sent, Is.EqualTo(new[]
        {
            (Leader, "Jane Doe har sendt en opgave ind",
                "Lækage i stald 3\n\nOpgaven venter i Adhoc under \"Til fordeling\"."),
        }));
        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.SentAt.HasValue), Is.EqualTo((AdhocNotificationStatus.Sent, true)));
    }

    [Test]
    public async Task NoMailSettings_IsSkipped()
    {
        Email.Key = null;
        var id = await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        Assert.That(Email.Sent, Is.Empty);
        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "no mail settings")));
    }

    [Test]
    public async Task PhoneOnlyAddress_IsSkipped()
    {
        var id = await EmailRowAsync(4711, "+4520000001@phone.invalid", summary: false);

        await TickAsync();

        Assert.That(Email.Sent, Is.Empty);
        Assert.That((await ReloadAsync(id)).LastError, Is.EqualTo("no address"));
    }

    [Test]
    public async Task AuthFailure_IsFailed_WithoutRetry()
    {
        Email.Throw = new AdhocEmailAuthException("401");
        var id = await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Failed));
    }

    [Test]
    public async Task TransientFailure_RetriesWithBackoff()
    {
        Email.Throw = new InvalidOperationException("SendGrid answered 503");
        var id = await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        var row = await ReloadAsync(id);
        Assert.That((row.Status, row.Attempts), Is.EqualTo((AdhocNotificationStatus.Pending, 1)));
        Assert.That(row.NextAttemptAt, Is.EqualTo(Clock.UtcNow.AddMinutes(1).UtcDateTime).Within(TimeSpan.FromSeconds(1)));

        Email.Throw = null;
        await TickAsync(Clock.UtcNow.AddMinutes(1));
        Assert.That((Email.Sent.Count, (await ReloadAsync(id)).Status), Is.EqualTo((1, AdhocNotificationStatus.Sent)));
    }

    [Test]
    public async Task MissingFcmCredential_StillSendsEmail_PushWaits()
    {
        await SetSettingAsync(AdhocReminderJob.ServiceAccountJsonKey, null);
        await TokenAsync();
        var push = await PushRowAsync();
        var mail = await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        Assert.That((await ReloadAsync(mail)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
        Assert.That((await ReloadAsync(push)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));
        Assert.That(Sender.Sent, Is.Empty);
    }

    [Test]
    public async Task QuietHours_DoNotApplyToEmail()
    {
        Clock.UtcNow = new DateTimeOffset(2026, 12, 10, 21, 0, 0, TimeSpan.Zero);
        await EmailRowAsync(4711, Leader, summary: false);

        await TickAsync();

        Assert.That(Email.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Summary_NotDueYet_SendsNothing()
    {
        var task = await TaskAsync();
        var id = await EmailRowAsync(task.Id, Leader, summary: true, Clock.UtcNow.AddHours(20).UtcDateTime);

        await TickAsync();

        Assert.That(Email.Sent, Is.Empty);
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Pending));
    }

    [Test]
    public async Task Summary_ThreeRowsSameAddress_OneMail_SubjectCount3()
    {
        var ids = new int[3];
        for (var i = 0; i < 3; i++)
        {
            var task = await TaskAsync();
            ids[i] = await EmailRowAsync(task.Id, Leader, summary: true, line: $"Opgave {i + 1} (sendt ind af Jane Doe)");
        }

        await TickAsync();

        var mail = Email.Sent.Single();
        Assert.That(mail.To, Is.EqualTo(Leader));
        Assert.That(mail.Subject, Is.EqualTo("Adhoc: 3 opgaver venter på fordeling"));
        Assert.That(mail.Text, Is.EqualTo(
            "Opgave 1 (sendt ind af Jane Doe)\nOpgave 2 (sendt ind af Jane Doe)\nOpgave 3 (sendt ind af Jane Doe)"));
        foreach (var id in ids)
        {
            Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
        }
    }

    [Test]
    public async Task Summary_TwoAddresses_TwoMails()
    {
        var task = await TaskAsync();
        await EmailRowAsync(task.Id, Leader, summary: true);
        await EmailRowAsync(task.Id, "second@example.com", summary: true);

        await TickAsync();

        Assert.That(Email.Sent.Select(m => m.To), Is.EquivalentTo(new[] { Leader, "second@example.com" }));
        Assert.That(Email.Sent.All(m => m.Subject == "Adhoc: 1 opgave venter på fordeling"), "the single-task subject");
    }

    [Test]
    public async Task Summary_DropsRemovedTask()
    {
        var kept = await TaskAsync();
        var removed = await TaskAsync();
        await RemoveTaskAsync(removed.Id);
        var keptId = await EmailRowAsync(kept.Id, Leader, summary: true, line: "Beholdt");
        var removedId = await EmailRowAsync(removed.Id, Leader, summary: true, line: "Slettet");

        await TickAsync();

        var mail = Email.Sent.Single();
        Assert.That((mail.Subject, mail.Text), Is.EqualTo(("Adhoc: 1 opgave venter på fordeling", "Beholdt")));
        Assert.That((await ReloadAsync(keptId)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
        var dropped = await ReloadAsync(removedId);
        Assert.That((dropped.Status, dropped.LastError), Is.EqualTo((AdhocNotificationStatus.Skipped, "task removed")));
    }

    [Test]
    public async Task Summary_OnlyRemovedTasks_SendsNothing()
    {
        var removed = await TaskAsync();
        await RemoveTaskAsync(removed.Id);
        await EmailRowAsync(removed.Id, Leader, summary: true);

        await TickAsync();

        Assert.That(Email.Sent, Is.Empty);
    }

    [Test]
    public async Task Summary_TwoInstances_MailOnce()
    {
        for (var i = 0; i < 5; i++)
        {
            var task = await TaskAsync();
            await EmailRowAsync(task.Id, Leader, summary: true);
        }

        var otherEmail = new FakeAdhocEmailSender();
        var other = AdhocJobs.Notification(DbHelper, new FakeAdhocReminderSender(), Clock, otherEmail, Groups, Languages);
        await Task.WhenAll(Task.Run(() => Job().TickAsync()), Task.Run(() => other.TickAsync()));

        var mails = Email.Sent.Concat(otherEmail.Sent).ToList();
        Assert.That(mails, Has.Count.EqualTo(1), "one summary, mailed by one instance");
        Assert.That(mails[0].Subject, Is.EqualTo("Adhoc: 5 opgaver venter på fordeling"));
        await using var db = DbHelper.GetDbContext();
        Assert.That(await db.AdhocNotifications.CountAsync(n => n.Status == AdhocNotificationStatus.Sent), Is.EqualTo(5));
    }

    [Test]
    public async Task Summary_WithoutSingularSubject_FallsBackToTheTemplate()
    {
        // A row written before the plugin added subjectOne.
        var task = await TaskAsync();
        var id = await EmailRowAsync(task.Id, Leader, summary: true);
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocNotifications.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.PayloadJson,
                "{\"mode\":\"summary\",\"to\":\"leader@example.com\",\"subject\":\"Adhoc: {n} opgaver venter på fordeling\",\"line\":\"L\"}"));
        }

        await TickAsync();

        Assert.That(Email.Sent.Single().Subject, Is.EqualTo("Adhoc: 1 opgaver venter på fordeling"));
    }

    [Test]
    public async Task Summary_IsNotCutByTheBatch()
    {
        // More due push rows than one batch holds, written first; the summary rows still go out together.
        await using (var db = DbHelper.GetDbContext())
        {
            for (var i = 0; i < AdhocNotificationJob.BatchSize + 5; i++)
            {
                db.AdhocNotifications.Add(new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AdhocNotification
                {
                    Type = AdhocNotificationType.Assigned, AdhocTaskId = 1, RecipientSiteId = Site,
                    Channel = AdhocNotificationChannel.Push, PayloadJson = "{}",
                    Status = AdhocNotificationStatus.Pending, NextAttemptAt = Clock.UtcNow.UtcDateTime,
                    DedupeKey = $"1:1:s{Site}:{i}", CreatedAt = DateTime.UtcNow, WorkflowState = "created",
                });
            }

            await db.SaveChangesAsync();
        }

        for (var i = 0; i < 2; i++)
        {
            var task = await TaskAsync();
            await EmailRowAsync(task.Id, Leader, summary: true);
        }

        await TickAsync();

        Assert.That(Email.Sent.Single().Subject, Is.EqualTo("Adhoc: 2 opgaver venter på fordeling"));
    }

    [Test]
    public async Task MalformedPayload_FailsThatRow_OthersAreSent()
    {
        var bad = await EmailRowAsync(4711, Leader, summary: false);
        var good = await EmailRowAsync(4712, Leader, summary: false);
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocNotifications.Where(n => n.Id == bad)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.PayloadJson, "{not json"));
        }

        await TickAsync();

        var failed = await ReloadAsync(bad);
        Assert.That((failed.Status, failed.LastError), Is.EqualTo((AdhocNotificationStatus.Failed, "unreadable payload")));
        Assert.That((await ReloadAsync(good)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
        Assert.That(Email.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public void Mask_HidesTheLocalPart()
    {
        Assert.That(AdhocNotificationJob.Mask("jane.doe@example.org"), Is.EqualTo("j***@example.org"));
        Assert.That(AdhocNotificationJob.Mask("nothing"), Is.EqualTo("***"));
    }
}
