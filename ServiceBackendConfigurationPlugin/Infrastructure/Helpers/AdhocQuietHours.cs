// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>A recipient's quiet hours (phase 4): pushes inside the window are held until it ends, then sent once.</summary>
public static class AdhocQuietHours
{
    /// <summary>
    /// The UTC end of the quiet window when <paramref name="utcNow"/> is inside it, else null. The window is tenant
    /// wall clock [start, end) and wraps midnight when start &gt; end; start == end is an empty window. A local end
    /// that does not exist (the spring DST gap) moves to the next minute that does.
    /// </summary>
    public static DateTime? DeferUntil(DateTime utcNow, TimeZoneInfo zone, int startMinutes, int endMinutes)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
        var minute = (int)local.TimeOfDay.TotalMinutes;
        var inside = startMinutes < endMinutes
            ? minute >= startMinutes && minute < endMinutes
            : startMinutes > endMinutes && (minute >= startMinutes || minute < endMinutes);
        // Inside the window, its end is the next local occurrence of the end minute.
        return inside ? AdhocLocalTime.NextLocalOccurrenceUtc(utcNow, zone, endMinutes) : null;
    }
}
