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
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;

/// <summary>Control reminders through the deliverer. Needs the CI database harness; never run locally.</summary>
[TestFixture]
public class ControlReminderDeliveryTests : TaskReminderTestBase
{
    private async Task<TaskNotification> PlanControlAsync(int eventId, DateTime plannedStart)
    {
        await using var db = DbHelper.GetDbContext();
        await TaskNotificationOutbox.PlanAsync(db,
        [
            new TaskNotificationPlan(31, 42, eventId, "2026-11-23", null, TaskNotificationKinds.ControlReminder,
                plannedStart, Now, "Control title", "Control body")
        ], Now);
        return await db.TaskNotifications.AsNoTracking().SingleAsync(x =>
            x.AreaRulePlanningId == eventId && x.Kind == TaskNotificationKinds.ControlReminder);
    }

    [Test]
    public async Task Deliverer_ControlReminder_SentAsControlType_TaskDueRowsUnchanged_GivesUpAtPlannedStart()
    {
        await TokenAsync(31, "opted-in", appBadge: true);
        await SeedBadgeCountAsync(31, 5, Now);
        var control = await PlanControlAsync(8, new DateTime(2026, 11, 23, 19, 0, 0, DateTimeKind.Utc));
        var due = await PlanAsync(eventId: 7);

        var result = await RunAsync();

        Assert.That(result.Sent, Is.EqualTo(2));
        var messages = Sender.AllMessages();
        var controlMessage = messages.Single(m => m.Data["type"] == "control_reminder");
        var dueMessage = messages.Single(m => m.Data["type"] == "task_due");
        Assert.Multiple(() =>
        {
            Assert.That(controlMessage.Data["tag"], Is.EqualTo("control:8:2026-11-23:20261123T1900Z"));
            Assert.That(controlMessage.Notification.Title, Is.EqualTo("Control title"));
            Assert.That(controlMessage.Apns.Aps.Badge, Is.Null, "no badge on a control reminder");
            Assert.That(dueMessage.Data["tag"], Is.EqualTo("task:7:2026-11-23:20261123T0700Z"));
            Assert.That(dueMessage.Apns.Aps.Badge, Is.EqualTo(5), "task_due keeps its badge");
        });
        Assert.That((await RowAsync(control.Id)).State, Is.EqualTo(TaskNotificationState.Sent));
        Assert.That((await RowAsync(due.Id)).State, Is.EqualTo(TaskNotificationState.Sent));

        // A control reminder at or after its planned start (20:00 local) is not sent.
        var late = await PlanControlAsync(9, new DateTime(2026, 11, 23, 19, 0, 0, DateTimeKind.Utc));
        Sender.Calls.Clear();
        Now = new DateTime(2026, 11, 23, 19, 0, 0, DateTimeKind.Utc);

        var lateResult = await RunAsync();

        Assert.That(lateResult.Sent, Is.EqualTo(0));
        Assert.That(Sender.AllMessages(), Is.Empty);
        Assert.That((await RowAsync(late.Id)).State, Is.EqualTo(TaskNotificationState.Expired));
    }
}
