// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>
/// Fire-and-forget front of the send log, so a slow database never delays a send or the next job:
/// <see cref="Record"/> starts the inner write and returns at once. At most <see cref="MaxConcurrent"/>
/// writes run at a time; a dispatch that finds every slot taken is dropped and counted, and the drops are
/// reported through the error hook at most once per <see cref="ReportInterval"/>. Safe because the inner
/// <see cref="INotificationSendLog.RecordAsync"/> snapshots the builder before its first await and never
/// throws; a builder must not be changed after it is handed over. Thread-safe; never throws.
/// </summary>
public sealed class BackgroundSendLog
{
    public const int MaxConcurrent = 4;
    public static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(1);

    private readonly INotificationSendLog _inner;
    private readonly Action<Exception, string> _reportError;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _slots;
    private readonly object _gate = new();
    private int _dropped;
    private DateTime _lastReport = DateTime.MinValue;

    public BackgroundSendLog(
        INotificationSendLog inner,
        Action<Exception, string> reportError = null,
        Func<DateTime> utcNow = null,
        int maxConcurrent = MaxConcurrent)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _reportError = reportError ?? ((e, message) => Console.WriteLine($"warn: {message} ({e.GetType().Name})"));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _slots = new SemaphoreSlim(Math.Max(1, maxConcurrent));
    }

    /// <summary>The background front of <paramref name="sendLog"/>; null stays null (nothing is logged).</summary>
    public static BackgroundSendLog For(INotificationSendLog sendLog) => sendLog switch
    {
        null => null,
        BackgroundSendLogAdapter adapter => adapter.Background,
        _ => new BackgroundSendLog(sendLog)
    };

    /// <summary>This writer as an <see cref="INotificationSendLog"/> (for the DI container).</summary>
    public INotificationSendLog AsSendLog() => new BackgroundSendLogAdapter(this);

    /// <summary>Dispatches dropped since the last report.</summary>
    internal int PendingDrops => Volatile.Read(ref _dropped);

    /// <summary>Starts writing <paramref name="dispatch"/> and returns at once.</summary>
    public void Record(NotificationDispatchBuilder dispatch)
    {
        if (dispatch == null)
        {
            return;
        }

        if (!_slots.Wait(0))
        {
            Interlocked.Increment(ref _dropped);
            ReportDrops();
            return;
        }

        Task write;
        try
        {
            write = _inner.RecordAsync(dispatch, CancellationToken.None) ?? Task.CompletedTask;
        }
        catch (Exception e)
        {
            write = Task.FromException(e);
        }

        write.ContinueWith(t =>
        {
            _ = t.Exception; // observed; the inner log reports its own failures
            _slots.Release();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ReportDrops()
    {
        int dropped;
        lock (_gate)
        {
            var now = _utcNow();
            if (now - _lastReport < ReportInterval)
            {
                return;
            }

            _lastReport = now;
            dropped = Interlocked.Exchange(ref _dropped, 0);
        }

        var message = $"Notification send log: send log saturated, {dropped} dispatch(es) dropped";
        try
        {
            _reportError(new InvalidOperationException(message), message);
        }
        catch
        {
            // The error hook must not break a sender.
        }
    }

    /// <summary>Lets the container hand the background writer out as an INotificationSendLog.</summary>
    private sealed class BackgroundSendLogAdapter(BackgroundSendLog background) : INotificationSendLog
    {
        public BackgroundSendLog Background { get; } = background;

        public Task RecordAsync(NotificationDispatchBuilder dispatch, CancellationToken cancellationToken = default)
        {
            Background.Record(dispatch);
            return Task.CompletedTask;
        }
    }
}
