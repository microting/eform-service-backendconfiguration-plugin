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
using System.Collections.Generic;
using System.Linq;

namespace ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>
/// Lets a key through at most once per UTC day. Used for sends that retry with nobody to reach (e.g. an
/// adhoc one-shot reminder whose sites have no device retries hourly): dashboards count dispatch rows
/// as sends, so such a zero-device dispatch is logged once a day, not once an hour. In memory, per
/// process: a restart may log one more. Thread-safe.
/// </summary>
public sealed class DailyOnceGate<TKey>
{
    private readonly Dictionary<TKey, DateOnly> _lastDay = new();

    /// <summary>True the first time <paramref name="key"/> is seen on <paramref name="utcNow"/>'s UTC day.</summary>
    public bool TryPass(TKey key, DateTime utcNow)
    {
        var today = DateOnly.FromDateTime(utcNow);
        lock (_lastDay)
        {
            if (_lastDay.TryGetValue(key, out var day) && day == today)
            {
                return false;
            }

            // Forget earlier days so the map stays as small as one day's keys.
            foreach (var stale in _lastDay.Where(x => x.Value != today).Select(x => x.Key).ToList())
            {
                _lastDay.Remove(stale);
            }

            _lastDay[key] = today;
            return true;
        }
    }
}
