// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
// Own namespace on purpose: these tests need no database, so they run without any SetUpFixture.
namespace ServiceBackendConfigurationPlugin.Integration.Test.SendLog;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>Keeps every recorded dispatch in memory; can be told to throw.</summary>
public sealed class FakeNotificationSendLog : INotificationSendLog
{
    private readonly object _gate = new();
    private readonly List<NotificationDispatchBuilder> _recorded = [];

    public Exception Throw { get; set; }

    /// <summary>Runs before a dispatch is kept; a test can look at the database here.</summary>
    public Func<NotificationDispatchBuilder, Task> OnRecord { get; set; } = _ => Task.CompletedTask;

    public IReadOnlyList<NotificationDispatchBuilder> Recorded
    {
        get
        {
            lock (_gate)
            {
                return _recorded.ToArray();
            }
        }
    }

    public async Task RecordAsync(NotificationDispatchBuilder dispatch, CancellationToken cancellationToken = default)
    {
        if (Throw != null)
        {
            throw Throw;
        }

        await OnRecord(dispatch);
        lock (_gate)
        {
            _recorded.Add(dispatch);
        }
    }
}
