// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
