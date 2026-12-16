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

// In the LiveFeed namespace although the file is not in that folder: NUnit runs LiveFeedDatabases (the
// fixture that creates the three databases used here) only for tests in its own namespace.
namespace ServiceBackendConfigurationPlugin.Integration.Test.LiveFeed;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure.Helpers;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NUnit.Framework;
using SendGrid.Helpers.Mail;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Infrastructure.Models;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;
using ServiceBackendConfigurationPlugin.Integration.Test.TaskReminders;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;
using BackendProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using ItemsPlanningSite = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;

/// <summary>
/// "Frequency per field" in the background service: a round may leave fields out (SDK CaseExcludedField),
/// and a round may be shown on another day than its own day in the pattern (Compliance.Deadline against
/// the new Compliance.OriginalDate). The service reads neither CaseExcludedField nor OriginalDate, and
/// these tests pin that the Monday status e-mail and the task reminders stay as they are.
/// <para>The e-mail is built by SearchListJob.BuildStatusEmailListsAsync, which Execute calls with
/// DateTime.Now; sending it is not covered (Execute does that inline, only on Mondays, through a
/// SendGridClient it creates itself). Nothing here sends an e-mail or calls Firebase.</para>
/// </summary>
[TestFixture]
[NonParallelizable]
[SetCulture("")] // The e-mail's dates are formatted with the machine's culture.
public class FieldFrequencyServiceTests : LiveFeedTestBase
{
    private static readonly ItemsPlanningDbContextHelper ItemsPlanningHelper =
        new(LiveFeedDatabases.ConnectionString(LiveFeedDatabases.ItemsPlanningDb));

    private static eFormCore.Core SdkCore() =>
        new() { DbContextHelper = new DbContextHelper(LiveFeedDatabases.ConnectionString(LiveFeedDatabases.SdkDb)) };

    // ---------- the Monday e-mail ----------

    /// <summary>
    /// One task with a round of every heading: overdue, overdue in the last 24 hours, due today, due within
    /// a month, due later, and completed in the last 24 hours. Then every one of its cases leaves two of
    /// the form's fields out. Every list of the e-mail, as the job writes it, is the same before and after.
    /// </summary>
    [Test]
    public async Task MondayEmail_TaskWithLeftOutFields_IsTheSameAsWithout()
    {
        var now = DateTime.Today.AddHours(9);
        var seed = await SeedTaskAsync();
        var rounds = new[]
        {
            await RoundAsync(seed, now.Date.AddDays(-3)),
            await RoundAsync(seed, now.Date),
            await RoundAsync(seed, now.Date.AddDays(1)),
            await RoundAsync(seed, now.Date.AddDays(10)),
            await RoundAsync(seed, now.Date.AddDays(60)),
            await RoundAsync(seed, now.Date.AddDays(-7), completedAt: now.Date.AddDays(-1).AddHours(14)),
        };

        var before = await EmailTextAsync(seed.Property, now);
        Assert.That(before.Split('\n').Count(x => x.Contains("<tr")), Is.EqualTo(7),
            "every heading has its round (the overdue in the last 24 hours is in two lists)");

        await LeaveFieldsOutAsync(seed, rounds.Select(x => x.CaseId));
        var after = await EmailTextAsync(seed.Property, now);

        Assert.That(after, Is.EqualTo(before));
    }

    private const string MovedToTomorrow = "moved to tomorrow";
    private const string MovedFiveDaysOn = "moved five days on";

    /// <summary>
    /// A round of ten days ago (OriginalDate) that was moved to a coming day (Deadline) is not overdue: the
    /// job places a round by its Deadline and does not read OriginalDate. The same round not moved is
    /// overdue, so the test would see it. Moved to tomorrow, it is under "Udløber i dag", as any round whose
    /// Deadline is tomorrow: the job lists a round by the day before its Deadline.
    /// </summary>
    [TestCase(MovedToTomorrow, 1, "ExpiredToday")]
    [TestCase(MovedFiveDaysOn, 5, "ExpiringIn1Month")]
    public async Task MondayEmail_RoundMovedToAComingDay_IsNotInTheOverduePart(string how, int days, string heading)
    {
        var now = DateTime.Today.AddHours(9);
        var seed = await SeedTaskAsync();
        var ownDay = now.Date.AddDays(-10);
        var moved = await RoundAsync(seed, now.Date.AddDays(days), originalDate: ownDay);
        var notMoved = await RoundAsync(seed, ownDay, originalDate: ownDay);

        var lists = await BuildListsAsync(seed.Property, now);

        string HeadingOf(int complianceId) => string.Join(", ", new (string Name, List<ComplianceModel> List)[]
            {
                ("DoneLast24Hours", lists.DoneLast24Hours), ("ExpiredLast24Hours", lists.ExpiredLast24Hours),
                ("ExpiredToday", lists.ExpiredToday), ("ExpiringIn1Month", lists.ExpiringIn1Month),
                ("ExpiringOver1Month", lists.ExpiringOver1Month), ("Expired", lists.Expired),
            }.Where(x => x.List.Any(m => m.Id == complianceId)).Select(x => x.Name));

        Assert.Multiple(() =>
        {
            Assert.That(HeadingOf(moved.ComplianceId), Is.EqualTo(heading), how);
            Assert.That(HeadingOf(notMoved.ComplianceId), Is.EqualTo("Expired"), "the same round, not moved");
            Assert.That(lists.Expired.Select(x => x.Id), Is.EqualTo(new[] { notMoved.ComplianceId }),
                "the overdue part, whose count is the e-mail's number of overdue tasks");
        });
    }

    // ---------- the task reminder ----------

    /// <summary>
    /// The reminder for a round, sent as it is today; then the round's case leaves two of the form's fields
    /// out, and the same reminder is planned again. Both sends are the same message. The service sends what
    /// the web host planned (title, body, round); it reads nothing of the case.
    /// </summary>
    [Test]
    public async Task TaskReminder_RoundWithLeftOutFields_IsTheSameAsWithout()
    {
        var seed = await SeedTaskAsync();
        var round = await RoundAsync(seed, new DateTime(2026, 11, 24));
        var reminderNow = new DateTime(2026, 11, 23, 6, 50, 0, DateTimeKind.Utc);
        var site = Random.Shared.Next(800_000_000, 900_000_000);
        var contexts = new TaskReminderContextSource(
            LiveFeedDatabases.ConnectionString(LiveFeedDatabases.BackendConfigurationDb));

        await using (var db = DbHelper.GetDbContext())
        {
            await new DeviceToken
            {
                AppId = TaskReminderDeliverer.EformAppId, InstallationId = Guid.NewGuid().ToString("N"),
                FcmToken = "phone", SdkSiteId = site, Platform = "android", TaskReminders = true,
            }.Create(db);
        }

        async Task<List<string>> SendAsync()
        {
            await using (var db = DbHelper.GetDbContext())
            {
                await db.TaskNotifications.Where(x => x.SdkSiteId == site).ExecuteDeleteAsync();
                var start = reminderNow.AddMinutes(10);
                await TaskNotificationOutbox.PlanAsync(db,
                [
                    new TaskNotificationPlan(site, seed.Property.Id, seed.Task.Id, "2026-11-23", round.ComplianceId,
                        TaskNotificationKinds.TaskDue, start, reminderNow, "Starter kl. 08:00", "Tjek pumpe · Gården")
                ], reminderNow);
            }

            var sender = new FakeTaskReminderSender();
            var result = await new TaskReminderDeliverer(contexts.CreateAsync, sender, () => reminderNow, _ => { })
                .RunOnceAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.That(result.Sent, Is.EqualTo(1));
            return sender.AllMessages().Select(Describe).ToList();
        }

        try
        {
            var before = await SendAsync();
            Assert.That(before, Has.Count.EqualTo(1));
            Assert.That(before[0], Does.Contain($"compliance_id={round.ComplianceId}"));

            await LeaveFieldsOutAsync(seed, [round.CaseId]);
            var after = await SendAsync();

            Assert.That(after, Is.EqualTo(before));
        }
        finally
        {
            await using var db = DbHelper.GetDbContext();
            await db.TaskNotifications.Where(x => x.SdkSiteId == site).ExecuteDeleteAsync();
            await db.DeviceTokenVersions.Where(x => x.SdkSiteId == site).ExecuteDeleteAsync();
            await db.DeviceTokens.Where(x => x.SdkSiteId == site).ExecuteDeleteAsync();
        }
    }

#pragma warning disable CS0618 // Message.Token: the FCM registration token field (see TaskReminderMessages)
    /// <summary>Everything the deliverer puts in a message.</summary>
    private static string Describe(Message message) => string.Join("\n", new[]
    {
        $"recipient={message.Token}",
        $"title={message.Notification?.Title}", $"body={message.Notification?.Body}",
        $"data={string.Join(";", (message.Data ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}"))}",
        $"android={message.Android?.Priority}|{message.Android?.TimeToLive}|{message.Android?.CollapseKey}|" +
        $"{message.Android?.Notification?.ChannelId}|{message.Android?.Notification?.Tag}|" +
        $"{message.Android?.Notification?.NotificationCount}",
        $"apns={string.Join(";", (message.Apns?.Headers ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}"))}|" +
        $"{message.Apns?.Aps?.ThreadId}|{message.Apns?.Aps?.ContentAvailable}|{message.Apns?.Aps?.Badge}|{message.Apns?.Aps?.Sound}",
    });
#pragma warning restore CS0618

    // ---------- seeding ----------

    private sealed record SeededTask(
        BackendProperty Property, AreaRulePlanning Task, int FormId, int[] FieldIds);

    private sealed record SeededRound(int ComplianceId, int CaseId);

    /// <summary>
    /// A weekly task with a form of four fields, a folder and one worker, with the Danish names the e-mail
    /// looks up. Its own property, so rounds of other tests are never in its e-mail.
    /// </summary>
    private static async Task<SeededTask> SeedTaskAsync()
    {
        int languageId;
        int formId;
        int folderId;
        int siteId;
        int[] fieldIds;
        await using (var sdk = SdkCore().DbContextHelper.GetDbContext())
        {
            var danish = await sdk.Languages.FirstOrDefaultAsync(x => x.LanguageCode == "da");
            if (danish == null)
            {
                danish = new Language { LanguageCode = "da", Name = "Dansk" };
                sdk.Languages.Add(danish);
                await sdk.SaveChangesAsync();
            }

            languageId = danish.Id;
            var form = new CheckList { OriginalId = Guid.NewGuid().ToString("N") };
            sdk.CheckLists.Add(form);
            var folder = new Folder { Name = "Stalde" };
            sdk.Folders.Add(folder);
            var site = new Site { Name = "Worker A", LanguageId = languageId };
            sdk.Sites.Add(site);
            await sdk.SaveChangesAsync();
            sdk.FolderTranslations.Add(new FolderTranslation { FolderId = folder.Id, LanguageId = languageId, Name = "Stalde" });
            var fields = Enumerable.Range(1, 4)
                .Select(i => new Field { CheckListId = form.Id, Label = $"Felt {i}", DisplayIndex = i }).ToList();
            sdk.Fields.AddRange(fields);
            await sdk.SaveChangesAsync();
            (formId, folderId, siteId) = (form.Id, folder.Id, site.Id);
            fieldIds = fields.Select(x => x.Id).ToArray();
        }

        int planningId;
        await using (var itemsPlanning = ItemsPlanningHelper.GetDbContext())
        {
            var planning = new Planning
            {
                RepeatEvery = 1, RepeatType = RepeatType.Week, DayOfWeek = DayOfWeek.Monday, Enabled = true,
                StartDate = new DateTime(2026, 1, 5), RelatedEFormId = formId, SdkFolderId = folderId,
                SdkFolderName = "Stalde",
            };
            itemsPlanning.Plannings.Add(planning);
            await itemsPlanning.SaveChangesAsync();
            itemsPlanning.PlanningNameTranslation.Add(new PlanningNameTranslation
            {
                PlanningId = planning.Id, LanguageId = languageId, Name = "Tjek pumpe",
            });
            itemsPlanning.PlanningSites.Add(new ItemsPlanningSite { PlanningId = planning.Id, SiteId = siteId });
            await itemsPlanning.SaveChangesAsync();
            planningId = planning.Id;
        }

        await using var db = DbHelper.GetDbContext();
        var property = await CreatePropertyAsync(db);
        var task = await CreateTaskAsync(db, property.Id, planningId);
        db.AreaTranslations.Add(new AreaTranslation { AreaId = task.AreaId, LanguageId = languageId, Name = "Område" });
        await db.SaveChangesAsync();
        return new SeededTask(property, task, formId, fieldIds);
    }

    /// <summary>
    /// A round of the task with its own case: open, or completed at <paramref name="completedAt"/> (then
    /// its Compliance is removed, as the completion handler leaves it). <paramref name="originalDate"/> is
    /// the round's own day in the pattern; null, as for every round made before "frequency per field".
    /// </summary>
    private static async Task<SeededRound> RoundAsync(
        SeededTask seed, DateTime deadline, DateTime? originalDate = null, DateTime? completedAt = null)
    {
        int caseId;
        await using (var sdk = SdkCore().DbContextHelper.GetDbContext())
        {
            var sdkCase = new SdkCase
            {
                CheckListId = seed.FormId, Status = completedAt == null ? 66 : 100,
                DoneAtUserModifiable = completedAt, DoneAt = completedAt,
                WorkflowState = Constants.WorkflowStates.Created,
            };
            sdk.Cases.Add(sdkCase);
            await sdk.SaveChangesAsync();
            caseId = sdkCase.Id;
        }

        await using var db = DbHelper.GetDbContext();
        var compliance = new Compliance
        {
            PropertyId = seed.Property.Id, PlanningId = seed.Task.ItemPlanningId, AreaId = seed.Task.AreaId,
            AreaName = "Område", ItemName = "Tjek pumpe", Deadline = deadline, StartDate = deadline.AddDays(-7),
            OriginalDate = originalDate, MicrotingSdkCaseId = caseId, MicrotingSdkeFormId = seed.FormId,
            CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await compliance.Create(db);
        if (completedAt != null)
        {
            await compliance.Delete(db);
        }

        return new SeededRound(compliance.Id, caseId);
    }

    /// <summary>Every given case leaves the form's second and fourth field out.</summary>
    private static async Task LeaveFieldsOutAsync(SeededTask seed, IEnumerable<int> caseIds)
    {
        await using var sdk = SdkCore().DbContextHelper.GetDbContext();
        foreach (var caseId in caseIds)
        {
            foreach (var fieldId in new[] { seed.FieldIds[1], seed.FieldIds[3] })
            {
                await new CaseExcludedField { CaseId = caseId, FieldId = fieldId }.Create(sdk);
            }
        }
    }

    // ---------- the job ----------

    /// <summary>A job built as in production but without the contexts the e-mail does not use.</summary>
    private static SearchListJob Job() =>
        new(DbHelper, null, SdkCore(), ItemsPlanningHelper, null, null, null);

    private static async Task<SearchListJob.StatusEmailLists> BuildListsAsync(BackendProperty property, DateTime now)
    {
        await using var sdk = SdkCore().DbContextHelper.GetDbContext();
        var danish = await sdk.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode == "da");
        return await Job().BuildStatusEmailListsAsync(property, now, danish,
            new EmailAddress("sender@example.com", "Opgavestatus: test"), "1234");
    }

    /// <summary>Every list of the e-mail as the job writes it into the template, one line per row.</summary>
    private static async Task<string> EmailTextAsync(BackendProperty property, DateTime now)
    {
        var lists = await BuildListsAsync(property, now);
        var method = typeof(SearchListJob).GetMethod("GenerateComplianceList", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        var job = Job();
        var parts = new List<string>();
        foreach (var (placeholder, models) in new (string, List<ComplianceModel>)[]
                 {
                     ("{{doneLast24Hours}}", lists.DoneLast24Hours), ("{{expiredLast24Hours}}", lists.ExpiredLast24Hours),
                     ("{{expiredTodayProducts}}", lists.ExpiredToday), ("{{expiringIn1Month}}", lists.ExpiringIn1Month),
                     ("{{expiringOver1Month}}", lists.ExpiringOver1Month), ("{{expiredProducts}}", lists.Expired),
                 })
        {
            var html = await (Task<string>)method!.Invoke(job, [models, property.Name])!;
            parts.Add($"{placeholder}\n{html.Replace("</tr>", "</tr>\n")}");
        }

        parts.Add($"{{{{numberOfExpiredTasks}}}} {lists.Expired.Count}");
        return string.Join("\n", parts);
    }
}
