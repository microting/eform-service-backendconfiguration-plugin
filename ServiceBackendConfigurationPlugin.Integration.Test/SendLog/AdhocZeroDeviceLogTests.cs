// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
// Own namespace on purpose: these tests need no database, so they run without any SetUpFixture.
namespace ServiceBackendConfigurationPlugin.Integration.Test.SendLog;

using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.SendLog;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>An adhoc reminder retried hourly with nobody to reach logs its zero-device send once a UTC day.</summary>
[TestFixture]
public class AdhocZeroDeviceLogTests
{
    private static NotificationDispatchSet Send(params DeviceToken[] tokens) =>
        new([10, 20], tokens, site => new NotificationDispatchSubject(
            NotificationDispatchKind.AdhocReminder, NotificationSender.ServiceContainer, AdhocReminderJob.AdhocAppId, site));

    [Test]
    public void ZeroDeviceRetries_AreLoggedOncePerUtcDayPerTaskAndKind()
    {
        var gate = new DailyOnceGate<(int TaskId, bool IsDeadline)>();
        var morning = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);

        Assert.Multiple(() =>
        {
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, false, morning, gate), Is.True, "first try today");
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, false, morning.AddHours(1), gate), Is.False, "hourly retry");
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, false, morning.AddHours(17), gate), Is.False, "23:00 the same day");
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, true, morning.AddHours(1), gate), Is.True, "the deadline kind");
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 2, false, morning.AddHours(1), gate), Is.True, "another task");
            Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, false, morning.AddDays(1).Date, gate), Is.True, "the next UTC day");
        });
    }

    [Test]
    public void ASendThatReachesADevice_IsAlwaysLogged()
    {
        var gate = new DailyOnceGate<(int TaskId, bool IsDeadline)>();
        var now = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);
        var device = new DeviceToken { Id = 1, SdkSiteId = 10, AppId = AdhocReminderJob.AdhocAppId };

        Assert.That(AdhocReminderJob.ShouldLog(Send(), 1, false, now, gate), Is.True);
        Assert.That(AdhocReminderJob.ShouldLog(Send(device), 1, false, now, gate), Is.True);
        Assert.That(AdhocReminderJob.ShouldLog(Send(device), 1, false, now, gate), Is.True);
    }
}
