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
using FirebaseAdmin.Messaging;
using Google.Apis.Json;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;

/// <summary>
/// The app-icon number on a task reminder: the worker's <see cref="WorkerTaskBadgeCount"/>, only for
/// tokens that opted in (<c>AppBadge</c>), only while the count is at most three hours old.
/// </summary>
[TestFixture]
public class TaskReminderBadgeTests : TaskReminderTestBase
{
#pragma warning disable CS0618 // Message.Token: the FCM registration token field (see TaskReminderMessages)
    private static string TokenOf(Message message) => message.Token;
#pragma warning restore CS0618

    private static string Wire(Message message) => NewtonsoftJsonSerializer.Instance.Serialize(message);

    private Message MessageTo(string fcmToken) => Sender.AllMessages().Single(x => TokenOf(x) == fcmToken);

    private static void AssertNoBadge(Message message)
    {
        Assert.That(message.Apns.Aps.Badge, Is.Null, "no aps.badge");
        Assert.That(message.Android.Notification.NotificationCount, Is.Null, "no Android notification count");
    }

    [Test]
    public async Task FreshCount_IosAndAndroidBadgeTokens_GetTheCountAsApsBadgeAndAndroidNotificationCount()
    {
        await TokenAsync(31, "ios", platform: "ios", appBadge: true);
        await TokenAsync(31, "android", platform: "android", appBadge: true);
        await SeedBadgeCountAsync(31, 4, computedAt: Now.AddMinutes(-30));
        await SeedBadgeCountAsync(32, 9, computedAt: Now); // another worker's count is never used
        await PlanAsync();

        var result = await RunAsync();

        Assert.That(result.Sent, Is.EqualTo(1));
        foreach (var token in new[] { "ios", "android" })
        {
            var message = MessageTo(token);
            Assert.Multiple(() =>
            {
                Assert.That(message.Apns.Aps.Badge, Is.EqualTo(4), token);
                Assert.That(message.Android.Notification.NotificationCount, Is.EqualTo(4), token);
                Assert.That(message.Apns.Aps.ThreadId, Is.EqualTo("tasks"), "the rest of the reminder is unchanged");
                Assert.That(message.Android.Notification.ChannelId, Is.EqualTo("tasks"));
            });
        }
    }

    [Test]
    public async Task TokenWithoutAppBadge_GetsTheReminderExactlyAsBefore_WhileTheOptedInTokenGetsTheCount()
    {
        await TokenAsync(31, "released-app", platform: "ios", appBadge: false);
        await TokenAsync(31, "badge-app", platform: "ios", appBadge: true);
        await SeedBadgeCountAsync(31, 2, computedAt: Now);
        var row = await PlanAsync();

        await RunAsync();

        var released = MessageTo("released-app");
        AssertNoBadge(released);
        Assert.That(Wire(released), Is.EqualTo(Wire(TaskReminderMessages.TaskDue(row, "released-app", Now))),
            "byte-identical to a reminder without a badge");
        Assert.That(MessageTo("badge-app").Apns.Aps.Badge, Is.EqualTo(2));
    }

    [Test]
    public async Task CountExactlyThreeHoursOld_IsStillUsed()
    {
        await TokenAsync(31, "t", appBadge: true);
        await SeedBadgeCountAsync(31, 5, computedAt: Now - TimeSpan.FromHours(3));
        await PlanAsync();

        await RunAsync();

        Assert.That(MessageTo("t").Apns.Aps.Badge, Is.EqualTo(5));
        Assert.That(MessageTo("t").Android.Notification.NotificationCount, Is.EqualTo(5));
    }

    [Test]
    public async Task CountOlderThanThreeHours_IsNotSent()
    {
        await TokenAsync(31, "ios", platform: "ios", appBadge: true);
        await TokenAsync(31, "android", platform: "android", appBadge: true);
        await SeedBadgeCountAsync(31, 5, computedAt: Now - TimeSpan.FromHours(3) - TimeSpan.FromSeconds(1));
        var row = await PlanAsync();

        var result = await RunAsync();

        Assert.That(result.Sent, Is.EqualTo(1), "the reminder itself still goes out");
        AssertNoBadge(MessageTo("ios"));
        AssertNoBadge(MessageTo("android"));
        Assert.That(Wire(MessageTo("ios")), Is.EqualTo(Wire(TaskReminderMessages.TaskDue(row, "ios", Now))));
    }

    [Test]
    public async Task NoCountRow_IsNotSent()
    {
        await TokenAsync(31, "ios", platform: "ios", appBadge: true);
        await TokenAsync(31, "android", platform: "android", appBadge: true);
        await PlanAsync();

        var result = await RunAsync();

        Assert.That(result.Sent, Is.EqualTo(1));
        AssertNoBadge(MessageTo("ios"));
        AssertNoBadge(MessageTo("android"));
    }

    [Test]
    public async Task ZeroCount_IsSentExplicitly_SoTheIconIsCleared()
    {
        await TokenAsync(31, "ios", platform: "ios", appBadge: true);
        await SeedBadgeCountAsync(31, 0, computedAt: Now);
        await PlanAsync();

        await RunAsync();

        Assert.That(MessageTo("ios").Apns.Aps.Badge, Is.EqualTo(0));
        Assert.That(Wire(MessageTo("ios")), Does.Contain("\"badge\":0"));
    }

    [Test]
    public async Task Withdraw_ToABadgeToken_CarriesNoBadge()
    {
        await TokenAsync(31, "t", platform: "ios", appBadge: true);
        await SeedBadgeCountAsync(31, 3, computedAt: Now);
        var row = await PlanAsync();
        await RunAsync(); // sent
        await using (var db = DbHelper.GetDbContext())
        {
            await TaskNotificationOutbox.CancelOrWithdrawAsync(db, [row.Id], Now);
        }

        Sender.Calls.Clear();
        var result = await RunAsync();

        Assert.That(result.Withdrawn, Is.EqualTo(1));
        var message = MessageTo("t");
        Assert.That(message.Apns.Aps.Badge, Is.Null);
        Assert.That(Wire(message), Is.EqualTo(Wire(TaskReminderMessages.TaskWithdrawn(row, "t", Now))),
            "the withdraw is unchanged");
    }
}
