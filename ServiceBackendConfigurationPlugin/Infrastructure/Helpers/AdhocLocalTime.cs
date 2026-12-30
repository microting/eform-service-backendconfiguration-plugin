// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
