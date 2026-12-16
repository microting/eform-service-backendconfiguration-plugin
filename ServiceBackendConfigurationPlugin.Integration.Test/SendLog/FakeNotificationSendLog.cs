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
