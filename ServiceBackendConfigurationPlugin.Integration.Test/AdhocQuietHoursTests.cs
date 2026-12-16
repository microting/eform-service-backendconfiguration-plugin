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
namespace ServiceBackendConfigurationPlugin.Integration.Test;

using System;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>Quiet hours in tenant wall clock (Europe/Copenhagen), the default window 21:00-07:00.</summary>
[TestFixture]
public class AdhocQuietHoursTests
{
    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private static DateTime Utc(int y, int m, int d, int h, int min) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    private static DateTime? Defer(DateTime utc, int start = 1260, int end = 420) =>
        AdhocQuietHours.DeferUntil(utc, Copenhagen, start, end);

    [Test]
    public void At2130_HeldTillNext0700() =>
        Assert.That(Defer(Utc(2026, 12, 10, 20, 30)), Is.EqualTo(Utc(2026, 12, 11, 6, 0)));

    [Test]
    public void At0659_HeldTill0700SameDay() =>
        Assert.That(Defer(Utc(2026, 12, 10, 5, 59)), Is.EqualTo(Utc(2026, 12, 10, 6, 0)));

    [Test]
    public void At0700_NotHeld() => Assert.That(Defer(Utc(2026, 12, 10, 6, 0)), Is.Null);

    [Test]
    public void At2059_NotHeld() => Assert.That(Defer(Utc(2026, 12, 10, 19, 59)), Is.Null);

    [Test]
    public void At2100_Held() => Assert.That(Defer(Utc(2026, 12, 10, 20, 0)), Is.EqualTo(Utc(2026, 12, 11, 6, 0)));

    [Test]
    public void NonWrappingWindow()
    {
        // 13:00-14:00 local = 12:00-13:00Z in winter.
        Assert.That(Defer(Utc(2026, 12, 10, 12, 30), 780, 840), Is.EqualTo(Utc(2026, 12, 10, 13, 0)));
        Assert.That(Defer(Utc(2026, 12, 10, 13, 0), 780, 840), Is.Null);
        Assert.That(Defer(Utc(2026, 12, 10, 11, 59), 780, 840), Is.Null);
    }

    [Test]
    public void StartEqualsEnd_IsAnEmptyWindow() =>
        Assert.That(Defer(Utc(2026, 12, 10, 22, 0), 600, 600), Is.Null);

    [Test]
    public void DeferUntil_AcrossDst()
    {
        // 22:30 CEST on 2026-10-24 → 07:00 CET on 2026-10-25 (06:00Z).
        Assert.That(Defer(Utc(2026, 10, 24, 20, 30)), Is.EqualTo(Utc(2026, 10, 25, 6, 0)));
        // 22:30 CET on 2027-03-27 → 07:00 CEST on 2027-03-28 (05:00Z).
        Assert.That(Defer(Utc(2027, 3, 27, 21, 30)), Is.EqualTo(Utc(2027, 3, 28, 5, 0)));
    }

    [Test]
    public void EndInTheSpringGap_MovesToTheNextValidMinute()
    {
        // A window ending 02:30 on 2027-03-28 (02:00-03:00 does not exist) ends at 03:00 CEST = 01:00Z.
        Assert.That(Defer(Utc(2027, 3, 27, 23, 0), 1260, 150), Is.EqualTo(Utc(2027, 3, 28, 1, 0)));
    }
}
