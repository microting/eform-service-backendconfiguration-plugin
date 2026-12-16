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
// Own namespace on purpose: these tests need no database, so they run without any SetUpFixture.
namespace ServiceBackendConfigurationPlugin.Integration.Test.SendLog;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Chemicals;
using ServiceBackendConfigurationPlugin.Infrastructure.SendLog;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

[TestFixture]
public class NotificationDispatchSetTests
{
    private static DeviceToken Token(int id, int sdkSiteId, string platform = "android") =>
        new() { Id = id, SdkSiteId = sdkSiteId, AppId = "adhoc", Platform = platform, FcmToken = $"fcm-{id}" };

    private static ChemicalDueAlert[] Alerts(int count) => Enumerable.Range(0, count)
        .Select(i => new ChemicalDueAlert(100 + i, 7, 200 + i, $"Product {i}", ChemicalAlertThresholdEnum.SixMonths,
            ChemicalDeadlineKindEnum.UseAndPossession, null, new DateOnly(2027, 3, 15)))
        .ToArray();

    private static NotificationDispatchSet AdhocSet(int[] sites, params DeviceToken[] tokens) =>
        new(sites, tokens, site => new NotificationDispatchSubject(
            NotificationDispatchKind.AdhocReminder, NotificationSender.ServiceContainer, "adhoc", site, PropertyId: 5));

    [Test]
    public void MixedSiteBatch_GivesOneDispatchPerSite_WithItsOwnCountersAndFailureRows()
    {
        var a1 = Token(1, 10);
        var a2 = Token(2, 10, "ios");
        var b1 = Token(3, 20);
        var set = AdhocSet([10, 20, 30], a1, a2, b1);

        set.Accepted(a1);
        set.Failed(a2, FcmErrorCode.Of(MessagingErrorCode.Unregistered));
        set.Pruned(a2);
        set.Failed(b1, FcmErrorCode.Of(MessagingErrorCode.Unavailable));

        var bySite = set.Dispatches.ToDictionary(d => d.Subject.SdkSiteId);
        Assert.Multiple(() =>
        {
            Assert.That(bySite.Keys, Is.EqualTo(new[] { 10, 20, 30 }));
            Assert.That(set.Dispatches.Select(d => d.Subject.Kind), Is.All.EqualTo(NotificationDispatchKind.AdhocReminder));
            Assert.That(set.Dispatches.Select(d => d.Subject.Sender), Is.All.EqualTo(NotificationSender.ServiceContainer));
            Assert.That(set.Dispatches.Select(d => d.Subject.PropertyId), Is.All.EqualTo(5));

            var site10 = bySite[10];
            Assert.That((site10.DeviceCount, site10.SuccessCount, site10.FailureCount, site10.PrunedCount), Is.EqualTo((2, 1, 1, 1)));
            Assert.That(site10.ErrorCode, Is.EqualTo("unregistered"));
            var row = site10.DeviceFailures.Single();
            Assert.That((row.DeviceTokenId, row.Platform, row.ErrorCode, row.Pruned), Is.EqualTo((2, "ios", "unregistered", true)));

            var site20 = bySite[20];
            Assert.That((site20.DeviceCount, site20.SuccessCount, site20.FailureCount, site20.PrunedCount), Is.EqualTo((1, 0, 1, 0)));
            Assert.That(site20.DeviceFailures.Single().ErrorCode, Is.EqualTo("unavailable"));
            Assert.That(site20.DeviceFailures.Single().Pruned, Is.False);

            var site30 = bySite[30];
            Assert.That((site30.DeviceCount, site30.SuccessCount, site30.FailureCount), Is.EqualTo((0, 0, 0)), "a targeted site without a device");
        });
    }

    [Test]
    public void WholeCallFailure_IsSplitPerSite_WithoutDeviceRows()
    {
        var set = AdhocSet([], Token(1, 10), Token(2, 10), Token(3, 20));

        set.FailedUnanswered([Token(1, 10), Token(2, 10), Token(3, 20)], "timeout");

        Assert.Multiple(() =>
        {
            Assert.That(set.Dispatches.Select(d => (d.Subject.SdkSiteId, d.DeviceCount, d.FailureCount, d.ErrorCode)),
                Is.EqualTo(new[] { (10, 2, 2, "timeout"), (20, 1, 1, "timeout") }));
            Assert.That(set.Dispatches.SelectMany(d => d.DeviceFailures), Is.Empty);
        });
    }

    [Test]
    public void PrunedWithoutAFailure_MarksNothing()
    {
        var token = Token(1, 10);
        var set = AdhocSet([10], token);

        set.Accepted(token);
        set.Pruned(token);

        Assert.That(set.Dispatches.Single().PrunedCount, Is.Zero);
    }

    [Test]
    public void ResultForASiteOutsideTheSend_Throws()
    {
        var set = AdhocSet([10]);
        Assert.Throws<ArgumentException>(() => set.Accepted(Token(1, 99)));
    }

    [Test]
    public void RecordAll_HandsEachDispatchOfEverySetToTheWriterOnce()
    {
        var log = new FakeNotificationSendLog();
        var first = AdhocSet([10, 20], Token(1, 10));
        var second = AdhocSet([30]);

        NotificationDispatchSet.RecordAll(new BackgroundSendLog(log), [first, second]);

        Assert.That(log.Recorded, Is.EqualTo(first.Dispatches.Concat(second.Dispatches)));
    }

    [Test]
    public void RecordAll_ALogThatThrows_DoesNotFailTheSend()
    {
        var log = new FakeNotificationSendLog { Throw = new InvalidOperationException("broken") };
        var set = AdhocSet([10, 20], Token(1, 10));

        Assert.DoesNotThrow(() => NotificationDispatchSet.RecordAll(new BackgroundSendLog(log), [set]));
        Assert.DoesNotThrow(() => NotificationDispatchSet.RecordAll(null, [set]));
    }

    [Test]
    public async Task CallAsync_WithSlots_LogsEachSlotUnanswered_WithTheCallsCode()
    {
        var a = Token(1, 10);
        var set = ChemicalAlertJob.SendLogDispatches(propertyId: 7, alerts: Alerts(2), siteIds: [10], tokens: [a]);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            set.CallAsync<int>(() => throw new OperationCanceledException(), [(a, 0), (a, 1)]));

        Assert.That(set.Dispatches.Select(d => (d.FailureCount, d.ErrorCode)),
            Is.EqualTo(new[] { (1, "timeout"), (1, "timeout") }));
    }

    [Test]
    public void FailedAll_GivesEachAnsweredTokenAFailureRowWithItsCode()
    {
        DeviceToken[] tokens = [Token(1, 10), Token(2, 10), Token(3, 20)];
        var set = AdhocSet([], tokens);

        set.FailedAll(tokens, 1, [MessagingErrorCode.SenderIdMismatch, MessagingErrorCode.SenderIdMismatch]);

        Assert.That(set.Dispatches.SelectMany(d => d.DeviceFailures).Select(f => (f.DeviceTokenId, f.ErrorCode)),
            Is.EqualTo(new[] { (2, "sender-id-mismatch"), (3, "sender-id-mismatch") }));
    }

    [Test]
    public async Task CallAsync_ACallThatThrows_LogsTheTokensUnanswered_AndRethrows()
    {
        DeviceToken[] tokens = [Token(1, 10), Token(2, 20)];
        var set = AdhocSet([], tokens);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            set.CallAsync<int>(() => throw new TimeoutException(), tokens.Skip(1)));
        Assert.That(await set.CallAsync(() => Task.FromResult(7), tokens), Is.EqualTo(7));

        Assert.That(set.Dispatches.Select(d => (d.Subject.SdkSiteId, d.FailureCount, d.ErrorCode)),
            Is.EqualTo(new[] { (10, 0, (string)null), (20, 1, "send-error") }));
    }

    [Test]
    public void ErrorCodeOfAFailedCall_IsTimeoutForACancelledCall_ElseSendError()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FcmErrorCode.OfException(new OperationCanceledException()), Is.EqualTo("timeout"));
            Assert.That(FcmErrorCode.OfException(new TaskCanceledException()), Is.EqualTo("timeout"));
            Assert.That(FcmErrorCode.OfException(new InvalidOperationException()), Is.EqualTo("send-error"));
        });
    }

    [Test]
    public void ErrorCode_IsKebabCase_AndSendErrorWithoutACode()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FcmErrorCode.Of(MessagingErrorCode.SenderIdMismatch), Is.EqualTo("sender-id-mismatch"));
            Assert.That(FcmErrorCode.Of(MessagingErrorCode.ThirdPartyAuthError), Is.EqualTo("third-party-auth-error"));
            Assert.That(FcmErrorCode.Of(null), Is.EqualTo("send-error"));
        });
    }

    [Test]
    public void ChemicalSend_UpToThreeAlerts_IsOneAlertDispatchPerSiteAndAlert()
    {
        var a = Token(1, 10);
        var b = Token(2, 20);
        var set = ChemicalAlertJob.SendLogDispatches(propertyId: 7, alerts: Alerts(2), siteIds: [10, 20], tokens: [a, b]);

        set.Accepted(a, slot: 0);
        set.Failed(a, ChemicalAlertJob.SendLogErrorCode(ChemicalPushOutcome.SenderIdMismatch), slot: 1);
        set.Accepted(b, slot: 0);
        set.Accepted(b, slot: 1);
        set.Pruned(a);

        Assert.Multiple(() =>
        {
            Assert.That(set.Dispatches, Has.Count.EqualTo(4));
            Assert.That(set.Dispatches.Select(d => d.Subject.Kind), Is.All.EqualTo(NotificationDispatchKind.ChemicalAlert));
            Assert.That(set.Dispatches.Select(d => d.Subject.AppId), Is.All.EqualTo(ChemicalAlertJob.ChemistryAppId));
            Assert.That(set.Dispatches.Select(d => (d.Subject.SdkSiteId, d.SuccessCount, d.FailureCount, d.PrunedCount)),
                Is.EqualTo(new[] { (10, 1, 0, 0), (10, 0, 1, 1), (20, 1, 0, 0), (20, 1, 0, 0) }));
        });
    }

    [Test]
    public void ChemicalSend_MoreThanThreeAlerts_IsOneSummaryDispatchPerSite()
    {
        var set = ChemicalAlertJob.SendLogDispatches(propertyId: 7, alerts: Alerts(5), siteIds: [10, 20], tokens: [Token(1, 10)]);

        Assert.That(set.Dispatches.Select(d => (d.Subject.Kind, d.Subject.SdkSiteId, d.DeviceCount)), Is.EqualTo(new[]
        {
            (NotificationDispatchKind.ChemicalAlertSummary, 10, 1),
            (NotificationDispatchKind.ChemicalAlertSummary, 20, 0)
        }));
    }

    [Test]
    public void WithTextAndSubject_ReachEveryDispatch_IncludingASiteWithoutADevice_AndTheBuiltRow()
    {
        var set = AdhocSet([10, 20], Token(1, 10))
            .WithText("  Title  ", "Body")
            .WithSubject(NotificationDispatchSubjectType.AdhocTask, 42);

        var rows = set.Dispatches.Select(d => d.Build(new DateTime(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc))).ToList();
        Assert.That(rows.Select(r => (r.SdkSiteId, r.DeviceCount, r.Title, r.Body, r.SubjectType, r.SubjectId)), Is.EqualTo(new[]
        {
            (10, 1, "Title", "Body", (NotificationDispatchSubjectType?)NotificationDispatchSubjectType.AdhocTask, (int?)42),
            (20, 0, "Title", "Body", (NotificationDispatchSubjectType?)NotificationDispatchSubjectType.AdhocTask, (int?)42)
        }));
    }

    [TestCase(true, "Påmindelse: Opgaven har deadline 24-12-2026", "2026-12-24")]
    [TestCase(false, "Påmindelse: Opgaven er synlig fra 20-12-2026", "2026-12-20")]
    public void AdhocReminder_StoresThePushedText_TheTask_AndTheReminderDate(bool isDeadline, string body, string planDayKey)
    {
        var task = new AdhocTaskEntity
        {
            Id = 42, PropertyId = 5, Title = "Rengør stald",
            Deadline = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
            VisibleFrom = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)
        };

        var (title, pushedBody, date) = AdhocReminderJob.ReminderText(task, isDeadline);
        var set = AdhocReminderJob.SendLogDispatches(task, title, pushedBody, date, [10, 20], [Token(1, 10)]);

        Assert.Multiple(() =>
        {
            Assert.That((title, pushedBody), Is.EqualTo(("Rengør stald", body)));
            Assert.That(set.Dispatches.Select(d => d.Subject.SdkSiteId), Is.EqualTo(new[] { 10, 20 }));
            Assert.That(set.Dispatches.Select(d => (d.Title, d.Body, d.SubjectType, d.SubjectId)),
                Is.All.EqualTo(("Rengør stald", body,
                    (NotificationDispatchSubjectType?)NotificationDispatchSubjectType.AdhocTask, (int?)42)));
            Assert.That(set.Dispatches.Select(d => (d.Subject.PlanDayKey, d.Subject.PropertyId, d.Subject.Kind)),
                Is.All.EqualTo((planDayKey, (int?)5, NotificationDispatchKind.AdhocReminder)));
        });
    }

    [Test]
    public void AdhocReminder_WithoutATitle_StoresTheFallbackTitleThatIsPushed()
    {
        var task = new AdhocTaskEntity { Id = 1, PropertyId = 5, Title = " ", Deadline = new DateTime(2026, 12, 24) };

        var (title, body, date) = AdhocReminderJob.ReminderText(task, isDeadlineReminder: true);
        var dispatch = AdhocReminderJob.SendLogDispatches(task, title, body, date, [10], []).Dispatches.Single();

        Assert.That((dispatch.Title, dispatch.DeviceCount), Is.EqualTo(("Opgave", 0)));
    }

    [Test]
    public void TailBiteReminder_StoresThePushedText_AndTheAction()
    {
        var reminder = new TailBiteReminder(ActionId: 77, OutbreakId: 3, PropertyId: 5, Description: "Tjek stien", RecipientSiteIds: [10, 20]);

        var set = TailBiteDailyJob.SendLogDispatches(reminder, reminder.RecipientSiteIds, [Token(1, 10)]);

        Assert.Multiple(() =>
        {
            Assert.That(TailBiteDailyJob.ReminderTitle, Is.EqualTo("Opfølgning på halebid"));
            Assert.That(set.Dispatches.Select(d => d.Subject.SdkSiteId), Is.EqualTo(new[] { 10, 20 }));
            Assert.That(set.Dispatches.Select(d => (d.Title, d.Body, d.SubjectType, d.SubjectId)),
                Is.All.EqualTo(("Opfølgning på halebid", "Tjek stien",
                    (NotificationDispatchSubjectType?)NotificationDispatchSubjectType.TailBiteAssessmentAction, (int?)77)));
        });
    }

    [Test]
    public void ChemicalSend_EachSlotIsAboutItsPlacement_WithEachSitesOwnText()
    {
        var alerts = Alerts(2);
        var set = ChemicalAlertJob.SendLogDispatches(propertyId: 7, alerts: alerts, siteIds: [10, 20], tokens: [Token(1, 10)]);
        var contents = new Dictionary<int, IReadOnlyList<ChemicalPushContent>>
        {
            [10] = ChemicalPushMessages.Compose(7, "Gården", alerts, "da", "4711"),
            [20] = ChemicalPushMessages.Compose(7, "Gården", alerts, "en-US", "4711")
        };

        ChemicalAlertJob.DescribeSendLog(set, contents);

        var expected = new[] { (Site: 10, Slot: 0), (Site: 10, Slot: 1), (Site: 20, Slot: 0), (Site: 20, Slot: 1) }
            .Select(x => (x.Site, contents[x.Site][x.Slot].Title, contents[x.Site][x.Slot].Body,
                (NotificationDispatchSubjectType?)NotificationDispatchSubjectType.ChemicalPlacement,
                (int?)alerts[x.Slot].PlacementId));
        Assert.Multiple(() =>
        {
            Assert.That(set.Dispatches.Select(d => (d.Subject.SdkSiteId, d.Title, d.Body, d.SubjectType, d.SubjectId)),
                Is.EqualTo(expected));
            Assert.That(contents[10][0].Title, Is.Not.EqualTo(contents[20][0].Title), "each site in its own language");
        });
    }

    [Test]
    public void ChemicalSummary_StoresTheSummaryTextAndThePropertyName_WithoutASubject()
    {
        var alerts = Alerts(5);
        var set = ChemicalAlertJob.SendLogDispatches(propertyId: 7, alerts: alerts, siteIds: [10], tokens: [Token(1, 10)]);

        ChemicalAlertJob.DescribeSendLog(set, new Dictionary<int, IReadOnlyList<ChemicalPushContent>>
        {
            [10] = ChemicalPushMessages.Compose(7, "Gården", alerts, "da", "4711")
        });

        var dispatch = set.Dispatches.Single();
        Assert.That((dispatch.Title, dispatch.Body, dispatch.SubjectType, dispatch.SubjectId),
            Is.EqualTo((ChemicalAlertTexts.For("da").SummaryTitle(5), "Gården", (NotificationDispatchSubjectType?)null, (int?)null)));
    }
}
