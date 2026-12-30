// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
// Own namespace on purpose: these tests need no database, so they run without any SetUpFixture.
namespace ServiceBackendConfigurationPlugin.Integration.Test.SendLog;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

[TestFixture]
public class BackgroundSendLogTests
{
    /// <summary>An inner log whose writes hang until released.</summary>
    private sealed class BlockingSendLog : INotificationSendLog
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Started;

        public Task RecordAsync(NotificationDispatchBuilder dispatch, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Started);
            return Release.Task;
        }
    }

    private static NotificationDispatchBuilder Dispatch() =>
        new(new NotificationDispatchSubject(NotificationDispatchKind.AdhocReminder, NotificationSender.ServiceContainer, "adhoc", 10), 1);

    [Test]
    public void ABlockedLog_ReturnsAtOnce_DropsBeyondTheLimit_AndReportsOnceAMinute()
    {
        var inner = new BlockingSendLog();
        var reports = new List<string>();
        var now = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        var log = new BackgroundSendLog(inner, (_, message) => reports.Add(message), () => now);

        var elapsed = Stopwatch.StartNew();
        for (var i = 0; i < BackgroundSendLog.MaxConcurrent + 3; i++)
        {
            log.Record(Dispatch());
        }

        Assert.Multiple(() =>
        {
            Assert.That(elapsed.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "never waits for the write");
            Assert.That(inner.Started, Is.EqualTo(BackgroundSendLog.MaxConcurrent));
            Assert.That(reports, Is.EqualTo(new[] { "Notification send log: send log saturated, 1 dispatch(es) dropped" }),
                "one report a minute; the other drops are counted for the next");
            Assert.That(log.PendingDrops, Is.EqualTo(2));
        });

        now = now.AddMinutes(1);
        log.Record(Dispatch());
        Assert.That(reports[^1], Is.EqualTo("Notification send log: send log saturated, 3 dispatch(es) dropped"));

        inner.Release.SetResult();
        Assert.That(() => { log.Record(Dispatch()); return inner.Started; },
            Is.GreaterThan(BackgroundSendLog.MaxConcurrent).After(5).Seconds.PollEvery(20).MilliSeconds,
            "slots are freed when the writes finish");
    }

    [Test]
    public void AnInnerLogThatThrows_IsSwallowed_AndFreesItsSlot()
    {
        var inner = new FakeNotificationSendLog { Throw = new InvalidOperationException("broken") };
        var log = new BackgroundSendLog(inner, maxConcurrent: 1);

        Assert.DoesNotThrow(() => log.Record(Dispatch()));
        Assert.DoesNotThrow(() => log.Record(Dispatch()));
        Assert.That(log.PendingDrops, Is.Zero);
    }

    [Test]
    public void For_ReusesTheContainersWriter_AndKeepsNullNull()
    {
        var background = new BackgroundSendLog(new FakeNotificationSendLog());

        Assert.That(BackgroundSendLog.For(background.AsSendLog()), Is.SameAs(background));
        Assert.That(BackgroundSendLog.For(null), Is.Null);
    }
}
