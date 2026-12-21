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
namespace ServiceBackendConfigurationPlugin.Integration.Test.ControlReminders;

using System;
using FirebaseAdmin.Messaging;
using Google.Apis.Json;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;

[TestFixture]
public class ControlReminderMessagesTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 6, 0, 0, DateTimeKind.Utc);

    private static TaskNotification Row(string kind) => new()
    {
        Id = 1, SdkSiteId = 31, PropertyId = 42, AreaRulePlanningId = 7, PlanDayKey = "2026-11-23", ComplianceId = null,
        Kind = kind,
        PlannedStartUtc = new DateTime(2026, 11, 23, 19, 0, 0, DateTimeKind.Utc),
        Title = "Control title", Body = "Control body"
    };

    private static string Wire(Message message) => NewtonsoftJsonSerializer.Instance.Serialize(message);

    [Test]
    public void ControlReminder_Payload_Tag_Ttl_NoBadge()
    {
        var message = TaskReminderMessages.ControlReminder(Row(TaskNotificationKinds.ControlReminder), "phone-1", Now);
        var wire = JObject.Parse(Wire(message));
        const string tag = "control:7:2026-11-23:20261123T1900Z";

        Assert.Multiple(() =>
        {
            Assert.That(message.Notification.Title, Is.EqualTo("Control title"));
            Assert.That(message.Notification.Body, Is.EqualTo("Control body"));
            Assert.That(message.Data, Is.EquivalentTo(new System.Collections.Generic.Dictionary<string, string>
            {
                ["type"] = "control_reminder",
                ["v"] = "1",
                ["event_id"] = "7",
                ["plan_day_key"] = "2026-11-23",
                ["property_id"] = "42",
                ["tag"] = tag
            }));
            Assert.That(message.Android.Priority, Is.EqualTo(Priority.High));
            Assert.That(message.Android.TimeToLive, Is.EqualTo(TimeSpan.FromHours(13)), "expires at the planned start");
            Assert.That(message.Android.Notification.ChannelId, Is.EqualTo("tasks"));
            Assert.That(message.Android.Notification.Tag, Is.EqualTo(tag));
            Assert.That(message.Android.Notification.NotificationCount, Is.Null);
            Assert.That(message.Apns.Headers["apns-collapse-id"], Is.EqualTo(tag));
            Assert.That(message.Apns.Headers["apns-expiration"], Is.EqualTo("1795460400"));
            Assert.That(message.Apns.Aps.ThreadId, Is.EqualTo("tasks"));
            Assert.That(message.Apns.Aps.Badge, Is.Null);
            Assert.That(wire.SelectToken("apns.payload.aps.badge"), Is.Null);
            Assert.That(wire.SelectToken("android.notification.notification_count"), Is.Null);
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(tag), Is.LessThanOrEqualTo(64));
        });
    }

    [Test]
    public void For_TaskDueAndUnknownKind_AreTheSameMessageAsTaskDue()
    {
        foreach (var kind in new[] { TaskNotificationKinds.TaskDue, "something_new", null })
        {
            var row = Row(kind);
            Assert.That(Wire(TaskReminderMessages.For(row, "phone-1", Now, 3)),
                Is.EqualTo(Wire(TaskReminderMessages.TaskDue(row, "phone-1", Now, 3))), $"kind {kind ?? "null"}");
        }

        var control = Row(TaskNotificationKinds.ControlReminder);
        Assert.That(Wire(TaskReminderMessages.For(control, "phone-1", Now, 3)),
            Is.EqualTo(Wire(TaskReminderMessages.ControlReminder(control, "phone-1", Now))), "badge ignored for control");
    }
}
