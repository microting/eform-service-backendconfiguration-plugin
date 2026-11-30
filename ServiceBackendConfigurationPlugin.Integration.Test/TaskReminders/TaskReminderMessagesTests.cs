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
using FirebaseAdmin.Messaging;
using Google.Apis.Json;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;

/// <summary>
/// The task_due message itself, serialized with the serializer FirebaseAdmin uses for the wire. The
/// snapshot is the message as it was before the app-icon badge existed (FirebaseAdmin 3.7.1).
/// </summary>
[TestFixture]
public class TaskReminderMessagesTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 6, 50, 0, DateTimeKind.Utc);

    private const string WithoutBadgeSnapshot =
        """{"token":"phone-1","data":{"type":"task_due","v":"1","event_id":"7","plan_day_key":"2026-11-23","property_id":"42","planned_start_utc":"2026-11-23T07:00:00Z","tag":"task:7:2026-11-23:20261123T0700Z","compliance_id":"900"},"notification":{"title":"Starter kl. 08:00","body":"Fodring af kalve · Gården"},"android":{"notification":{"tag":"task:7:2026-11-23:20261123T0700Z","channel_id":"tasks","sticky":false,"local_only":false,"default_vibrate_timings":false,"default_sound":false,"default_light_settings":false,"event_time":"0001-01-01T00:00:00.000000000Z"},"priority":"high","ttl":"600s"},"apns":{"headers":{"apns-collapse-id":"task:7:2026-11-23:20261123T0700Z","apns-expiration":"1795417200"},"payload":{"aps":{"thread-id":"tasks"}}}}""";

    private static TaskNotification Row() => new()
    {
        Id = 1, SdkSiteId = 31, PropertyId = 42, AreaRulePlanningId = 7, PlanDayKey = "2026-11-23", ComplianceId = 900,
        PlannedStartUtc = new DateTime(2026, 11, 23, 7, 0, 0, DateTimeKind.Utc),
        Title = "Starter kl. 08:00", Body = "Fodring af kalve · Gården"
    };

    private static string Wire(Message message) => NewtonsoftJsonSerializer.Instance.Serialize(message);

    [Test]
    public void TaskDue_WithoutBadge_IsByteIdenticalToTheMessageBeforeBadges()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Wire(TaskReminderMessages.TaskDue(Row(), "phone-1", Now)), Is.EqualTo(WithoutBadgeSnapshot));
            Assert.That(Wire(TaskReminderMessages.TaskDue(Row(), "phone-1", Now, badge: null)), Is.EqualTo(WithoutBadgeSnapshot));
        });
    }

    [TestCase(3)]
    [TestCase(0)]
    public void TaskDue_WithBadge_AddsOnlyApsBadgeAndAndroidNotificationCount(int badge)
    {
        var message = TaskReminderMessages.TaskDue(Row(), "phone-1", Now, badge);
        var wire = JObject.Parse(Wire(message));

        Assert.Multiple(() =>
        {
            Assert.That(message.Apns.Aps.Badge, Is.EqualTo(badge));
            Assert.That(message.Android.Notification.NotificationCount, Is.EqualTo(badge));
            Assert.That(wire.SelectToken("apns.payload.aps.badge")?.Value<int>(), Is.EqualTo(badge), "iOS: aps.badge on the wire");
            Assert.That(wire.SelectToken("android.notification.notification_count")?.Value<int>(), Is.EqualTo(badge),
                "Android: notification_count on the wire");
        });

        wire.SelectToken("apns.payload.aps.badge")!.Parent!.Remove();
        wire.SelectToken("android.notification.notification_count")!.Parent!.Remove();
        Assert.That(JToken.DeepEquals(wire, JObject.Parse(WithoutBadgeSnapshot)), Is.True,
            "nothing else differs from the reminder without a badge");
    }
}
