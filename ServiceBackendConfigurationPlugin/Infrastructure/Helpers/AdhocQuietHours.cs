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

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>A recipient's quiet hours (phase 4): pushes inside the window are held until it ends, then sent once.</summary>
public static class AdhocQuietHours
{
    private const int MinutesPerDay = 24 * 60;

    /// <summary>
    /// The UTC end of the quiet window when <paramref name="utcNow"/> is inside it, else null. The window is tenant
    /// wall clock [start, end) and wraps midnight when start &gt; end; start == end is an empty window. A local end
    /// that does not exist (the spring DST gap) moves to the next minute that does.
    /// </summary>
    public static DateTime? DeferUntil(DateTime utcNow, TimeZoneInfo zone, int startMinutes, int endMinutes)
    {
        if (startMinutes == endMinutes)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
        var minute = (int)local.TimeOfDay.TotalMinutes;
        var wraps = startMinutes > endMinutes;
        var inside = wraps
            ? minute >= startMinutes || minute < endMinutes
            : minute >= startMinutes && minute < endMinutes;
        if (!inside)
        {
            return null;
        }

        // Wrapping and still before midnight: the window ends tomorrow.
        var endDay = wraps && minute >= startMinutes ? local.Date.AddDays(1) : local.Date;
        var end = DateTime.SpecifyKind(endDay.AddMinutes(endMinutes % MinutesPerDay), DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(end))
        {
            end = end.AddMinutes(1);
        }

        return TimeZoneInfo.ConvertTimeToUtc(end, zone);
    }
}
