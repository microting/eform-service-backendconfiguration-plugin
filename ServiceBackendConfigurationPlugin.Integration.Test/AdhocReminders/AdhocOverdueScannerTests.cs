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
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>The Overdue push (phase 4): one row per recipient and deadline value, written by the scanner in the tick.</summary>
[TestFixture]
public class AdhocOverdueScannerTests : AdhocOutboxTestBase
{
    // The clock is 2026-12-10 10:00Z = 11:00 in Copenhagen.
    private static readonly DateOnly Today = new(2026, 12, 10);

    private async Task<int> ScanAsync(DateTimeOffset? at = null)
    {
        await using var db = DbHelper.GetDbContext();
        return await Scanner().ScanAsync(db, (at ?? Clock.UtcNow).UtcDateTime);
    }

    [Test]
    public async Task PushDisabled_WritesNothing()
    {
        await SetSettingAsync(AdhocOverdueScanner.DispatchPushEnabledKey, "false");
        await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; });

        Assert.That(await ScanAsync(), Is.Zero);
        Assert.That(await RowsAsync(AdhocNotificationType.Overdue), Is.Empty);
    }

    [Test]
    public async Task TimedDeadline_PastInstant_WritesOneRowPerRecipient()
    {
        Languages.BySite[OtherSite] = "en-US";
        var task = await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; }, Site, OtherSite);

        Assert.That(await ScanAsync(), Is.EqualTo(2));

        var rows = await RowsAsync(AdhocNotificationType.Overdue);
        Assert.That(rows.Select(r => r.DedupeKey), Is.EquivalentTo(new[]
        {
            $"6:{task.Id}:s{Site}:d202612101030", $"6:{task.Id}:s{OtherSite}:d202612101030",
        }));
        Assert.That(rows.All(r => r.Channel == AdhocNotificationChannel.Push && r.Status == AdhocNotificationStatus.Pending));
        string Title(int site) => JsonDocument.Parse(rows.Single(r => r.RecipientSiteId == site).PayloadJson)
            .RootElement.GetProperty("title").GetString();
        Assert.That((Title(Site), Title(OtherSite)), Is.EqualTo(("Fristen er overskredet", "The deadline has passed")));
        Assert.That(JsonDocument.Parse(rows[0].PayloadJson).RootElement.GetProperty("body").GetString(),
            Is.EqualTo("Lækage i stald 3 · Adhoc"));
    }

    [Test]
    public async Task PushSettingMissing_WritesRows()
    {
        await SetSettingAsync(AdhocOverdueScanner.DispatchPushEnabledKey, null);
        await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; }, Site, OtherSite);

        Assert.That(await ScanAsync(), Is.EqualTo(2));
        Assert.That(await RowsAsync(AdhocNotificationType.Overdue), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task TimedDeadline_NotYetPassed_WritesNothing()
    {
        await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 690; });

        Assert.That(await ScanAsync(), Is.Zero);
    }

    [Test]
    public async Task DateOnlyDeadline_NotifiesNextMorning()
    {
        var task = await TaskAsync(t => t.DeadlineDate = Today.AddDays(-1));

        Assert.That(await ScanAsync(new DateTimeOffset(2026, 12, 10, 5, 59, 0, TimeSpan.Zero)), Is.Zero, "06:59 local");
        Assert.That(await ScanAsync(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero)), Is.EqualTo(1), "07:00 local");
        Assert.That((await RowsAsync(AdhocNotificationType.Overdue)).Single().DedupeKey,
            Is.EqualTo($"6:{task.Id}:s{Site}:d202612092359"));
    }

    [Test]
    public async Task MorningSetting_IsUsed()
    {
        await SetSettingAsync(AdhocOverdueScanner.OverdueMorningMinutesKey, "720");
        await TaskAsync(t => t.DeadlineDate = Today.AddDays(-1));

        Assert.That(await ScanAsync(), Is.Zero, "11:00 local is before the 12:00 morning");
        Assert.That(await ScanAsync(new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero)), Is.EqualTo(1));
    }

    [Test]
    public async Task SecondScan_WritesNothingMore()
    {
        await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; });

        Assert.That(await ScanAsync(), Is.EqualTo(1));
        Assert.That(await ScanAsync(Clock.UtcNow.AddMinutes(5)), Is.Zero);
        Assert.That(await RowsAsync(AdhocNotificationType.Overdue), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task MovedDeadline_NotifiesOnceMore()
    {
        var task = await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 600; });
        await ScanAsync();
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocTasks.Where(t => t.Id == task.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.DeadlineTimeMinutes, 630));
        }

        Assert.That(await ScanAsync(Clock.UtcNow.AddMinutes(1)), Is.EqualTo(1));
        Assert.That((await RowsAsync(AdhocNotificationType.Overdue)).Select(r => r.DedupeKey[^12..]),
            Is.EqualTo(new[] { "202612101000", "202612101030" }));
    }

    [Test]
    public async Task OlderThanCatchUp_WritesNothing()
    {
        // 10:00 local yesterday = 25 h ago.
        await TaskAsync(t => { t.DeadlineDate = Today.AddDays(-1); t.DeadlineTimeMinutes = 600; });

        Assert.That(await ScanAsync(), Is.Zero);
    }

    [Test]
    public async Task DoneOrToDistributeOrArchived_WritesNothing()
    {
        foreach (var status in new[] { AdhocTaskStatus.Done, AdhocTaskStatus.ToDistribute, AdhocTaskStatus.Archived })
        {
            await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; t.Status = status; });
        }

        var removed = await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; });
        await RemoveTaskAsync(removed.Id);

        Assert.That(await ScanAsync(), Is.Zero);
    }

    [Test]
    public async Task Scanner_TwoInstances_WriteOneRowPerRecipient()
    {
        await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; }, Site, OtherSite);

        // Two service instances scan in the same minute; a duplicate key is swallowed, not a failed tick.
        await Task.WhenAll(Task.Run(() => ScanAsync()), Task.Run(() => ScanAsync()));

        Assert.That((await RowsAsync(AdhocNotificationType.Overdue)).Select(r => r.RecipientSiteId),
            Is.EquivalentTo(new int?[] { Site, OtherSite }));
    }

    [Test]
    public async Task Tick_SendsTheOverdueRowInTheSameTick()
    {
        await TokenAsync();
        var task = await TaskAsync(t => { t.DeadlineDate = Today; t.DeadlineTimeMinutes = 630; });

        await TickAsync();

        var message = Sender.Sent.Single();
        Assert.That((message.Data["kind"], message.Data["taskId"]), Is.EqualTo(("overdue", task.Id.ToString())));
        Assert.That(message.Notification.Title, Is.EqualTo("Fristen er overskredet"));
        Assert.That((await RowsAsync(AdhocNotificationType.Overdue)).Single().Status,
            Is.EqualTo(AdhocNotificationStatus.Sent));
    }
}
