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
namespace ServiceBackendConfigurationPlugin.Integration.Test.TaskReminders;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;
using ServiceBackendConfigurationPlugin.Integration.Test.SendLog;

/// <summary>
/// What the deliverer writes to the push-notification send log (a fake log; the reminders and tokens are
/// in the private test database on localhost:3306, so these run in CI only).
/// </summary>
[TestFixture]
public class TaskReminderSendLogTests : TaskReminderTestBase
{
    private FakeNotificationSendLog _sendLog;

    [SetUp]
    public void NewLog() => _sendLog = new FakeNotificationSendLog();

    private Task<TaskReminderDeliverer.PassResult> RunLoggedAsync() =>
        new TaskReminderDeliverer(Contexts.CreateAsync, Sender, () => Now, Logs.Add, _sendLog)
            .RunOnceAsync(TimeSpan.FromSeconds(30), CancellationToken.None);

#pragma warning disable CS0618 // Message.Token: the FCM registration token field (see TaskReminderMessages)
    private static string TokenOf(Message message) => message.Token;
#pragma warning restore CS0618

    [Test]
    public async Task AllAccepted_LogsOneDispatch_WithTheRowsSnapshot_AndNoFailureRows()
    {
        await TokenAsync(31, "a");
        await TokenAsync(31, "b");
        var row = await PlanAsync();

        await RunLoggedAsync();

        var dispatch = _sendLog.Recorded.Single();
        Assert.Multiple(() =>
        {
            Assert.That(dispatch.Subject, Is.EqualTo(new NotificationDispatchSubject(
                NotificationDispatchKind.TaskReminder, NotificationSender.ServiceContainer, "eform", 31,
                row.Id, 42, 7, "2026-11-23", row.PlannedStartUtc)));
            Assert.That((dispatch.DeviceCount, dispatch.SuccessCount, dispatch.FailureCount, dispatch.PrunedCount),
                Is.EqualTo((2, 2, 0, 0)));
            Assert.That(dispatch.DeviceFailures, Is.Empty);
        });
    }

    [Test]
    public async Task DeadToken_LogsAPrunedFailureRow_WhileTheOtherIsAccepted()
    {
        var dead = await TokenAsync(31, "dead", platform: "ios");
        await TokenAsync(31, "live");
        Sender.Respond = m => m.Select(x => TokenOf(x) == "dead"
            ? new TaskReminderSendOutcome(false, MessagingErrorCode.Unregistered)
            : new TaskReminderSendOutcome(true, null)).ToList();
        await PlanAsync();

        await RunLoggedAsync();

        var dispatch = _sendLog.Recorded.Single();
        var failure = dispatch.DeviceFailures.Single();
        Assert.Multiple(() =>
        {
            Assert.That((dispatch.DeviceCount, dispatch.SuccessCount, dispatch.FailureCount, dispatch.PrunedCount),
                Is.EqualTo((2, 1, 1, 1)));
            Assert.That((failure.DeviceTokenId, failure.Platform, failure.ErrorCode, failure.Pruned),
                Is.EqualTo((dead.Id, "ios", "unregistered", true)));
        });
    }

    [Test]
    public async Task UnprovenSenderIdMismatch_LogsFailureRows_NothingPruned()
    {
        await TokenAsync(31, "a");
        await TokenAsync(31, "b");
        Sender.Respond = m => m.Select(_ => new TaskReminderSendOutcome(false, MessagingErrorCode.SenderIdMismatch)).ToList();
        await PlanAsync();

        await RunLoggedAsync();

        var dispatch = _sendLog.Recorded.Single();
        Assert.Multiple(() =>
        {
            Assert.That((dispatch.SuccessCount, dispatch.FailureCount, dispatch.PrunedCount), Is.EqualTo((0, 2, 0)));
            Assert.That(dispatch.DeviceFailures.Select(f => (f.ErrorCode, f.Pruned)),
                Is.All.EqualTo(("sender-id-mismatch", false)));
        });
    }

    [Test]
    public async Task WholeCallThrows_LogsUnansweredFailures_WithoutDeviceRows()
    {
        await TokenAsync(31, "a");
        await TokenAsync(31, "b");
        Sender.BeforeSend = _ => throw new InvalidOperationException("network");
        await PlanAsync();

        await RunLoggedAsync();

        var dispatch = _sendLog.Recorded.Single();
        Assert.That((dispatch.DeviceCount, dispatch.FailureCount, dispatch.ErrorCode), Is.EqualTo((2, 2, "send-error")));
        Assert.That(dispatch.DeviceFailures, Is.Empty);
    }

    [Test]
    public async Task RetryThenSuccess_LogsOneDispatchPerAttempt()
    {
        await TokenAsync(31, "t");
        Sender.Respond = m => m.Select(_ => new TaskReminderSendOutcome(false, MessagingErrorCode.Unavailable)).ToList();
        await PlanAsync();

        await RunLoggedAsync();
        Sender.Respond = m => m.Select(_ => new TaskReminderSendOutcome(true, null)).ToList();
        Now = Now.AddSeconds(2);
        await RunLoggedAsync();

        Assert.That(_sendLog.Recorded.Select(d => (d.SuccessCount, d.FailureCount, d.ErrorCode)),
            Is.EqualTo(new[] { (0, 1, "unavailable"), (1, 0, (string)null) }));
    }

    [Test]
    public async Task Withdraw_IsLoggedAsTaskReminderWithdraw()
    {
        await TokenAsync(31, "t");
        var row = await PlanAsync();
        await RunLoggedAsync();
        await using (var db = DbHelper.GetDbContext())
        {
            await TaskNotificationOutbox.CancelOrWithdrawAsync(db, [row.Id], Now);
        }

        await RunLoggedAsync();

        Assert.That(_sendLog.Recorded.Select(d => d.Subject.Kind), Is.EqualTo(new[]
        {
            NotificationDispatchKind.TaskReminder, NotificationDispatchKind.TaskReminderWithdraw
        }));
    }

    [Test]
    public async Task ExpiredBeforeAnySend_LogsNothing()
    {
        await TokenAsync(31, "t");
        await PlanAsync(startsIn: TimeSpan.Zero);

        await RunLoggedAsync();

        Assert.That(_sendLog.Recorded, Is.Empty);
    }

    [Test]
    public async Task NoOptedInToken_LogsAZeroDeviceDispatch()
    {
        await TokenAsync(31, "opted-out", taskReminders: false);
        await PlanAsync();

        await RunLoggedAsync();

        var dispatch = _sendLog.Recorded.Single();
        Assert.That((dispatch.DeviceCount, dispatch.SuccessCount, dispatch.FailureCount), Is.EqualTo((0, 0, 0)));
    }

    [Test]
    public async Task TheDispatchIsWritten_AfterTheRowIsMarked()
    {
        await TokenAsync(31, "t");
        var row = await PlanAsync();
        TaskNotificationState? stateWhenLogged = null;
        _sendLog.OnRecord = async _ => stateWhenLogged = (await RowAsync(row.Id)).State;

        await RunLoggedAsync();

        // Written in the background: wait for it.
        Assert.That(() => stateWhenLogged, Is.EqualTo(TaskNotificationState.Sent).After(5).Seconds.PollEvery(50).MilliSeconds);
    }

    [Test]
    public async Task ALogThatThrows_DoesNotStopTheReminder()
    {
        await TokenAsync(31, "t");
        _sendLog.Throw = new InvalidOperationException("log broken");
        var row = await PlanAsync();

        var result = await RunLoggedAsync();

        Assert.That(result.Sent, Is.EqualTo(1));
        Assert.That((await RowAsync(row.Id)).State, Is.EqualTo(TaskNotificationState.Sent));
    }
}
