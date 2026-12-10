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

/// <summary>Tenant wall-clock helpers for the outbox job: quiet hours, the overdue morning (D-8, the tenant zone).</summary>
public static class AdhocLocalTime
{
    public const int MinutesPerDay = 24 * 60;

    /// <summary>23:59, the minute a date-only deadline stands for in overdue keys.</summary>
    public const int EndOfDayMinutes = MinutesPerDay - 1;

    /// <summary>
    /// The first instant strictly after <paramref name="afterUtc"/> whose local time is <paramref name="minuteOfDay"/>,
    /// in UTC. A local time that does not exist (the spring DST gap) moves to the next minute that does; one that exists
    /// twice is read as standard time.
    /// </summary>
    public static DateTime NextLocalOccurrenceUtc(DateTime afterUtc, TimeZoneInfo zone, int minuteOfDay)
    {
        if (minuteOfDay is < 0 or >= MinutesPerDay)
        {
            throw new ArgumentOutOfRangeException(nameof(minuteOfDay), minuteOfDay, "Must be 0..1439.");
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), zone);
        for (var day = local.Date; ; day = day.AddDays(1))
        {
            var candidate = DateTime.SpecifyKind(day.AddMinutes(minuteOfDay), DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(candidate))
            {
                candidate = candidate.AddMinutes(1);
            }

            var utc = TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
            if (utc > afterUtc)
            {
                return utc;
            }
        }
    }
}
