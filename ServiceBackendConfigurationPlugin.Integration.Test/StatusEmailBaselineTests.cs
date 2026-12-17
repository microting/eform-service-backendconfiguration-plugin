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

namespace ServiceBackendConfigurationPlugin.Integration.Test.StatusEmail;

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

/// <summary>
/// Records what the Monday status e-mail lists for three properties without any control (a site task, a
/// team-only task whose "Ansvarlig" is blank, and overdue rounds) at a fixed "now", before the e-mail knows
/// controls; the files in TestData/StatusEmailBaseline are that recording. A missing file fails; set
/// STATUS_EMAIL_REWRITE_RECORDINGS=1 to rewrite them (the run then fails on purpose).
/// </summary>
[TestFixture]
[NonParallelizable]
public class StatusEmailBaselineTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 14, 9, 0, 0);

    private static string RecordingPath(string name, [CallerFilePath] string sourceFile = "") =>
        Path.Combine(Path.GetDirectoryName(sourceFile)!, "TestData", "StatusEmailBaseline", $"{name}.json");

    private static async Task<string> SeedAsync(string which)
    {
        var property = await StatusEmailSeed.PropertyAsync($"Gård {which}");
        switch (which)
        {
            case "p1":
                var site = await StatusEmailSeed.SiteAsync("Worker A");
                var siteTask = await StatusEmailSeed.TaskAsync(property, "Tjek pumpe", site);
                foreach (var days in new[] { -3, 0, 1, 10, 60 })
                {
                    await StatusEmailSeed.RoundAsync(property, siteTask, "Tjek pumpe", FixedNow.Date.AddDays(days));
                }

                break;
            case "p2":
                var teamOnly = await StatusEmailSeed.TaskAsync(property, "Rengør stald", null);
                foreach (var days in new[] { -2, 1, 5 })
                {
                    await StatusEmailSeed.RoundAsync(property, teamOnly, "Rengør stald", FixedNow.Date.AddDays(days));
                }

                break;
            default:
                var site3 = await StatusEmailSeed.SiteAsync("Worker B");
                var overdue = await StatusEmailSeed.TaskAsync(property, "Kontrol af alarm", site3);
                foreach (var days in new[] { -30, -9, -2 })
                {
                    await StatusEmailSeed.RoundAsync(property, overdue, "Kontrol af alarm", FixedNow.Date.AddDays(days));
                }

                break;
        }

        return Describe(await StatusEmailSeed.ListsAsync(property, FixedNow));
    }

    private static string Describe(ServiceBackendConfigurationPlugin.Scheduler.Jobs.SearchListJob.StatusEmailLists lists) =>
        StatusEmailSeed.Describe(lists);

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Lists_EqualRecording(string which)
    {
        var actual = await SeedAsync(which);
        var path = RecordingPath(which);
        if (Environment.GetEnvironmentVariable("STATUS_EMAIL_REWRITE_RECORDINGS") == "1")
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(actual.Split('\n')) + "\n");
            Assert.Fail($"rewrote {path}; unset STATUS_EMAIL_REWRITE_RECORDINGS and run again");
        }

        Assert.That(File.Exists(path), Is.True, $"recording missing: {path}");
        var recorded = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(path))!;
        Assert.That(actual.Split('\n'), Is.EqualTo(recorded));
    }

    [Test]
    public async Task NoLinks_NoSdkTagQuery()
    {
        await StatusEmailDatabases.StartLoggingAsync();
        var property = await StatusEmailSeed.PropertyAsync("Gård ingen");
        var task = await StatusEmailSeed.TaskAsync(property, "Rengør stald", null);
        await StatusEmailSeed.RoundAsync(property, task, "Rengør stald", FixedNow.Date.AddDays(1));
        await StatusEmailSeed.ListsAsync(property, FixedNow);

        Assert.That(await StatusEmailDatabases.CountLoggedAsync("%`Tags`%"), Is.Zero);
    }
}
