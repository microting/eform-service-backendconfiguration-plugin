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
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>The purge's batch loop, with the retention helper faked (no database).</summary>
[TestFixture]
public class NotificationSendLogPurgeTests
{
    private readonly DateTime _now = new(2026, 12, 10, 1, 30, 0, DateTimeKind.Utc);
    private List<string> _logs;
    private List<(DateTime Cutoff, int MaxRows)> _batches;
    private List<TimeSpan> _pauses;
    private Queue<Func<NotificationSendLogPurgeResult>> _answers;
    private Func<NotificationSendLogPurgeResult> _whenEmpty;

    [SetUp]
    public void SetUp()
    {
        _logs = [];
        _batches = [];
        _pauses = [];
        _answers = new Queue<Func<NotificationSendLogPurgeResult>>();
        _whenEmpty = () => new NotificationSendLogPurgeResult(0, 0, 0, false);
    }

    private NotificationSendLogPurge Purge() => new(
        _ => Task.FromResult<BackendConfigurationPnDbContext>(null),
        () => _now,
        _logs.Add,
        (_, cutoff, maxRows, _) =>
        {
            _batches.Add((cutoff, maxRows));
            return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue()() : _whenEmpty());
        },
        (pause, _) =>
        {
            _pauses.Add(pause);
            return Task.CompletedTask;
        });

    private static Func<NotificationSendLogPurgeResult> Batch(int dispatches, bool hasMore) =>
        () => new NotificationSendLogPurgeResult(dispatches, dispatches / 2, 1, hasMore);

    [Test]
    public async Task LoopsWhileHasMore_PausingBetweenBatches_WithAOneYearCutoff()
    {
        _answers.Enqueue(Batch(1000, true));
        _answers.Enqueue(Batch(1000, true));
        _answers.Enqueue(Batch(10, false));

        var outcome = await Purge().RunOnceAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_batches, Has.Count.EqualTo(3));
            Assert.That(_batches, Is.All.EqualTo((new DateTime(2025, 12, 10, 1, 30, 0, DateTimeKind.Utc), NotificationSendLogPurge.BatchSize)));
            Assert.That(_pauses, Is.EqualTo(new[] { NotificationSendLogPurge.BatchPause, NotificationSendLogPurge.BatchPause }));
            Assert.That(outcome, Is.EqualTo(new NotificationSendLogPurge.Outcome(3, 2010, 1005, 3, false, false)));
            Assert.That(_logs, Has.Count.EqualTo(1));
            Assert.That(_logs[0], Does.StartWith("info: NotificationSendLogPurge: deleted 2010 dispatch(es)"));
        });
    }

    [Test]
    public async Task ABacklog_StopsAtMaxBatches_AndIsLeftForTheNextRun()
    {
        _whenEmpty = Batch(1000, true);

        var outcome = await Purge().RunOnceAsync(CancellationToken.None);

        Assert.That((outcome.Batches, outcome.HasMore), Is.EqualTo((NotificationSendLogPurge.MaxBatches, true)));
        Assert.That(_batches, Has.Count.EqualTo(NotificationSendLogPurge.MaxBatches));
        Assert.That(_logs[0], Does.EndWith("more left for the next run"));
    }

    [Test]
    public async Task NothingToDelete_OneBatch_NothingLogged()
    {
        var outcome = await Purge().RunOnceAsync(CancellationToken.None);

        Assert.That(outcome, Is.EqualTo(new NotificationSendLogPurge.Outcome(1, 0, 0, 0, false, false)));
        Assert.That(_pauses, Is.Empty);
        Assert.That(_logs, Is.Empty);
    }

    [Test]
    public async Task AFailure_IsLogged_NotThrown()
    {
        _answers.Enqueue(() => throw new InvalidOperationException("log tables missing"));

        var outcome = await Purge().RunOnceAsync(CancellationToken.None);

        Assert.That(outcome.Failed, Is.True);
        Assert.That(_logs, Has.Count.EqualTo(1));
        Assert.That(_logs[0], Does.StartWith("warn: NotificationSendLogPurge:"));
        Assert.That(_logs[0], Does.Not.Contain("log tables missing"), "only the exception type is logged");
    }

    [Test]
    public async Task Cancellation_IsNotSwallowed()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        _answers.Enqueue(() => throw new OperationCanceledException(cancelled.Token));

        await Assert.ThrowsAsync<OperationCanceledException>(() => Purge().RunOnceAsync(cancelled.Token));
    }
}
