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

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>
/// Purges the push-notification send log (NotificationDispatches, their device failure rows and the
/// silent daily counts) older than <see cref="NotificationSendLogRetention.RetentionAge"/> (one year),
/// on its own timer, so it never delays reminder delivery. As the TaskNotifications retention in
/// TaskReminderDeliveryLoop: every <see cref="Every"/>, up to <see cref="MaxBatches"/> batches of
/// <see cref="BatchSize"/> while the helper reports more, with <see cref="BatchPause"/> between batches.
/// Deleting rows older than a year is idempotent, so a backlog simply continues on the next run.
/// Hard delete is approved for these log tables only. Non-reentrant; never throws (a failure, e.g.
/// tables that do not exist yet, is logged and the next run tries again). The service is the one
/// process per tenant (the plugin's web replicas do not purge).
/// </summary>
public sealed class NotificationSendLogPurge : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(10);
    public const int BatchSize = 1000;
    public const int MaxBatches = 20;
    public static readonly TimeSpan BatchPause = TimeSpan.FromMilliseconds(200);

    /// <summary>One batch: (context, cut-off, max rows, token) → what was deleted.</summary>
    internal delegate Task<NotificationSendLogPurgeResult> DeleteBatch(
        BackendConfigurationPnDbContext db, DateTime cutoffUtc, int maxRows, CancellationToken cancellationToken);

    /// <summary>What one run did (for logs and tests).</summary>
    public sealed record Outcome(int Batches, int Dispatches, int DeviceFailures, int DailyCounts, bool HasMore, bool Failed);

    private readonly Func<CancellationToken, Task<BackendConfigurationPnDbContext>> _createContext;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<string> _log;
    private readonly DeleteBatch _deleteBatch;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;
    private readonly CancellationTokenSource _stopping = new();
    private Timer _timer;
    private int _running;

    public NotificationSendLogPurge(
        Func<CancellationToken, Task<BackendConfigurationPnDbContext>> createContext,
        Func<DateTime> utcNow = null,
        Action<string> log = null)
        : this(createContext, utcNow, log, null, null)
    {
    }

    internal NotificationSendLogPurge(
        Func<CancellationToken, Task<BackendConfigurationPnDbContext>> createContext,
        Func<DateTime> utcNow,
        Action<string> log,
        DeleteBatch deleteBatch,
        Func<TimeSpan, CancellationToken, Task> pause)
    {
        _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _log = log ?? Console.WriteLine;
        _deleteBatch = deleteBatch ?? ((db, cutoff, maxRows, token) =>
            NotificationSendLogRetention.DeleteOlderThanAsync(db, cutoff, maxRows, token));
        _pause = pause ?? Task.Delay;
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ = RunSafelyAsync(), null, FirstRunAfter, Every);
    }

    /// <summary>Stops the timer and cancels a running purge.</summary>
    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        try
        {
            _stopping.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        Stop();
        _stopping.Dispose();
    }

    private async Task RunSafelyAsync()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await RunOnceAsync(_stopping.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>One run. Never throws, apart from cancellation.</summary>
    public async Task<Outcome> RunOnceAsync(CancellationToken cancellationToken)
    {
        var cutoff = NotificationSendLogRetention.CutoffFor(DateTime.SpecifyKind(_utcNow(), DateTimeKind.Utc));
        int batches = 0, dispatches = 0, failures = 0, dailyCounts = 0;
        var hasMore = false;
        try
        {
            await using var db = await _createContext(cancellationToken).ConfigureAwait(false);
            do
            {
                if (batches > 0)
                {
                    await _pause(BatchPause, cancellationToken).ConfigureAwait(false);
                }

                var result = await _deleteBatch(db, cutoff, BatchSize, cancellationToken).ConfigureAwait(false);
                batches++;
                dispatches += result.Dispatches;
                failures += result.DeviceFailures;
                dailyCounts += result.DailyCounts;
                hasMore = result.HasMore;
            }
            while (hasMore && batches < MaxBatches);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            _log($"warn: NotificationSendLogPurge: the send log purge failed ({e.GetType().Name}); the next run tries again");
            return new Outcome(batches, dispatches, failures, dailyCounts, false, true);
        }

        if (dispatches + failures + dailyCounts > 0)
        {
            _log($"info: NotificationSendLogPurge: deleted {dispatches} dispatch(es), {failures} device failure row(s) and {dailyCounts} daily count row(s) older than {cutoff:yyyy-MM-dd} UTC{(hasMore ? "; more left for the next run" : "")}");
        }

        return new Outcome(batches, dispatches, failures, dailyCounts, hasMore, false);
    }
}
