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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Helpers;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using MySqlConnector;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Handlers;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Infrastructure.Models;
using ServiceBackendConfigurationPlugin.Messages;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;
using BackendPlanningSite = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;
using SdkCheckList = Microting.eForm.Infrastructure.Data.Entities.CheckList;

/// <summary>
/// Records what the Monday status e-mail's rows and template look like, and what completing a case
/// changes in the databases, before "frequency per field". These tests must pass unedited afterwards.
/// Not covered, because SearchListJob does it inline, from the machine's clock, right before it sends
/// through a SendGridClient it creates itself: which tasks the e-mail lists and under which heading; the
/// printed deadline, which is the day before the Compliance's deadline; the done date that replaces it for
/// completed tasks; and the lookups of the task name, folder name and workers.
/// Nothing here runs SearchListJob.Execute, so no e-mail can be sent.
/// </summary>
[TestFixture]
[NonParallelizable]
[SetCulture("")] // The e-mail's dates are formatted with the machine's culture.
public class ComplianceBaselineTests : LiveFeedTestBase
{
    private static readonly ItemsPlanningDbContextHelper ItemsPlanningHelper =
        new(LiveFeedDatabases.ConnectionString(LiveFeedDatabases.ItemsPlanningDb));

    private static eFormCore.Core SdkCore() =>
        new() { DbContextHelper = new DbContextHelper(LiveFeedDatabases.ConnectionString(LiveFeedDatabases.SdkDb)) };

    // ---------- the Monday e-mail ----------

    /// <summary>
    /// Names are HTML-encoded in the email, so a name containing &lt; or &amp; shows as text in the
    /// mail client. Recorded with "Nord &amp; Syd" and "Kontrol &lt;daglig&gt;".
    /// </summary>
    [Test]
    public async Task MondayEmail_Rows_AreIdentical()
    {
        var html = await GenerateComplianceListAsync(
        [
            EmailRow(71, "Stalde", "Kontrol <daglig>", new DateTime(2026, 12, 31), "Worker A", "Worker B"),
            EmailRow(72, "Marker", "Tjek pumpe", new DateTime(2027, 1, 1), "Worker C"),
        ], "Nord & Syd");

        // The job writes one line; the line breaks below are only for reading.
        Assert.That(html, Is.EqualTo("""
            <tr valign="top">
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>71</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Nord &amp; Syd</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Stalde</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Kontrol &lt;daglig&gt;</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Worker A<br>Worker B<br></span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>31-12-2026</span></p></td>
            </tr>
            <tr valign="top">
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>72</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Nord &amp; Syd</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Marker</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Tjek pumpe</span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>Worker C<br></span></p></td>
            <td width="99"style="border-left: 1px solid #000000; border-right: 1px solid #000000; border-bottom: 1px solid #000000;  padding: 0 0.08in"><p align="left" style="orphans: 2; widows: 2"><span>01-01-2027</span></p></td>
            </tr>
            """.ReplaceLineEndings("")));
    }

    /// <summary>By the whole date and time (not the printed text), and equal deadlines keep the order they came in.</summary>
    [Test]
    public async Task MondayEmail_Rows_AreOrderedByDeadline()
    {
        var html = await GenerateComplianceListAsync(
        [
            EmailRow(1, "F", "January", new DateTime(2027, 1, 1), "Worker A"),
            EmailRow(2, "F", "Same day, later", new DateTime(2026, 12, 31, 14, 0, 0), "Worker A"),
            EmailRow(9, "F", "Tie, first in", new DateTime(2026, 12, 30), "Worker A"),
            EmailRow(3, "F", "Tie, second in", new DateTime(2026, 12, 30), "Worker A"),
            EmailRow(4, "F", "Same day, earlier", new DateTime(2026, 12, 31, 6, 0, 0), "Worker A"),
            EmailRow(5, "F", "February last year", new DateTime(2026, 2, 28), "Worker A"),
        ], "Gården");

        var rows = html.Split("</tr>", StringSplitOptions.RemoveEmptyEntries)
            .Select(row => string.Join(" | ", Regex.Matches(row, "<span>(.*?)</span>").Select(x => x.Groups[1].Value)));
        Assert.That(string.Join("\n", rows), Is.EqualTo("""
            5 | Gården | F | February last year | Worker A<br> | 28-02-2026
            9 | Gården | F | Tie, first in | Worker A<br> | 30-12-2026
            3 | Gården | F | Tie, second in | Worker A<br> | 30-12-2026
            4 | Gården | F | Same day, earlier | Worker A<br> | 31-12-2026
            2 | Gården | F | Same day, later | Worker A<br> | 31-12-2026
            1 | Gården | F | January | Worker A<br> | 01-01-2027
            """.ReplaceLineEndings("\n")));
    }

    [Test]
    public async Task MondayEmail_Template_HasExactlyThePlaceholdersTheJobFills()
    {
        // As the job loads it.
        var assembly = typeof(SearchListJob).Assembly;
        await using var stream = assembly.GetManifestResourceStream(
            $"{assembly.GetName().Name}.Resources.new_compliance_report.html");
        Assert.That(stream, Is.Not.Null, "the job throws 'Resource not found' without it");
        using var reader = new StreamReader(stream!);
        var template = await reader.ReadToEndAsync();

        var inTemplate = Regex.Matches(template, "{{.*?}}").Select(x => x.Value).ToList();
        // What the mail shows: every heading and column title, with the placeholder that follows it. The
        // markup is not pinned: not the link targets, nor where in the markup a placeholder sits.
        var body = Regex.Replace(template, "<style.*?</style>", "", RegexOptions.Singleline);
        var visible = Regex.Split(body, "<[^>]*>")
            .Select(x => Regex.Replace(x, @"\s+", " ").Trim()).Where(x => x != "");
        var visibleText = string.Join("\n", visible);

        Assert.Multiple(() =>
        {
            Assert.That(PlaceholdersInTheJob(), Is.EquivalentTo(new[]
            {
                "{{propertyName}}", "{{dato}}", "{{emailaddresses}}", "{{expiredTodayProducts}}", "{{expiredProducts}}",
                "{{expiringIn1Month}}", "{{expiredLast24Hours}}", "{{doneLast24Hours}}", "{{expiringOver1Month}}",
                "{{customerNo}}", "{{numberOfExpiredTasks}}",
            }), "the placeholders the job replaces");
            Assert.That(inTemplate, Is.EqualTo(new[]
            {
                "{{dato}}", "{{emailaddresses}}", "{{propertyName}}", "{{numberOfExpiredTasks}}", "{{doneLast24Hours}}",
                "{{expiredLast24Hours}}", "{{expiredTodayProducts}}", "{{expiringIn1Month}}", "{{expiringOver1Month}}",
                "{{expiredProducts}}", "{{customerNo}}", "{{customerNo}}",
            }), "the placeholders in the template, in order");
            Assert.That(inTemplate.Distinct(), Is.EquivalentTo(PlaceholdersInTheJob()), "none left unfilled, none filled in vain");
            Assert.That(visibleText, Is.EqualTo("""
                Rapport sendt fra: Microting eForm
                Rapport fremsendt: {{dato}}
                Rapport fremsendt til: {{emailaddresses}}
                Rapport gældende for: {{propertyName}}
                Antal overskredne opgaver:
                {{numberOfExpiredTasks}}
                Se evt. overskredne opgaver nederst i tabel og efterudfyld på web
                Udført sidste 24 timer
                Id
                Ejendomme
                Mapper
                Opgave
                Ansvarlig
                Udført
                {{doneLast24Hours}}
                Overskredet sidste 24 timer
                Id
                Ejendomme
                Mapper
                Opgave
                Ansvarlig
                Udløb
                {{expiredLast24Hours}}
                Udløber i dag
                Id
                Ejendomme
                Mapper
                Opgave
                Ansvarlig
                Udløber
                {{expiredTodayProducts}}
                Udløber 1-30 dage
                Id
                Ejendomme
                Mapper
                Opgave
                Ansvarlig
                Udløber
                {{expiringIn1Month}}
                Udløber over 30 dage
                Id
                Ejendomme
                Mappe
                Opgave
                Ansvarlig
                Udløber
                {{expiringOver1Month}}
                Overskredne opgaver
                Id
                Ejendomme
                Mapper
                Opgave
                Ansvarlig
                Udløb
                {{expiredProducts}}
                Log på
                https://{{customerNo}}.microting.com
                Vælg menupunktet ”Aktive planlagte opgaver” og tryk på
                Redigér (blå blyant)
                for at efterudfylde den overskredne opgave.
                Venlig hilsen
                Microting Support
                Tlf. 66 11 10 66
                """.ReplaceLineEndings("\n")), $"The whole text:\n{visibleText}\n");
        });
    }

    private static ComplianceModel EmailRow(int id, string folder, string task, DateTime deadline, params string[] workers) =>
        new()
        {
            Id = id, FolderName = folder, ItemName = task, Deadline = deadline,
            Responsible = workers.Select((name, i) => new KeyValuePair<int, string>(i + 1, name)).ToList(),
        };

    /// <summary>The job's private row writer, on a job built as in production but without the contexts it does not use.</summary>
    private static async Task<string> GenerateComplianceListAsync(List<ComplianceModel> models, string propertyName)
    {
        var job = new SearchListJob(DbHelper, null, SdkCore(), ItemsPlanningHelper, null, null, null);
        var method = typeof(SearchListJob).GetMethod("GenerateComplianceList", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        return await (Task<string>)method!.Invoke(job, [models, propertyName])!;
    }

    /// <summary>Every "{{...}}" text constant in SearchListJob's compiled code, including its nested types (async methods, lambdas).</summary>
    private static List<string> PlaceholdersInTheJob()
    {
        const byte ldstr = 0x72;
        const int userStringTable = 0x70;
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var found = new HashSet<string>();
        static IEnumerable<Type> WithNested(Type type) => type.GetNestedTypes(all).SelectMany(WithNested).Prepend(type);
        foreach (var method in WithNested(typeof(SearchListJob)).SelectMany(x => x.GetMethods(all)))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != ldstr || il[i + 4] != userStringTable)
                {
                    continue;
                }

                string text;
                try
                {
                    text = method.Module.ResolveString(BitConverter.ToInt32(il, i + 1));
                }
                catch (ArgumentException)
                {
                    continue; // These bytes belong to another instruction.
                }

                if (Regex.IsMatch(text, "^{{.*}}$"))
                {
                    found.Add(text);
                }
            }
        }

        return found.ToList();
    }

    // ---------- a completed case ----------

    private const string FoundByItsCase = "found by its case";
    private const string FoundByDeadline = "found by deadline";

    private const string SecondCompletion = "second completion of the same round";

    private const string CompletedRoundFoundByItsCase = """
        new backend.ComplianceVersions
          AreaId: Area
          AreaName: Område
          CheckListSiteId: 0
          ComplianceId: FirstRound
          CreatedAt: 2020-01-02 03:04:05
          CreatedByUserId: 1
          Deadline: 2026-12-28 00:00:00
          ItemName: Tjek pumpe
          MicrotingSdkCaseId: CaseB
          MicrotingSdkeFormId: Form
          MovedToExpiredFolder: True
          PlanningCaseSiteId: PlanningCase
          PlanningId: Planning
          PropertyId: Property
          StartDate: 2026-12-21 00:00:00
          UpdatedAt: <now>
          UpdatedByUserId: 1
          Version: 2
          WorkflowState: removed
        changed backend.Compliances FirstRound
          MicrotingSdkCaseId: CaseA -> CaseB
          UpdatedAt: 2020-01-02 03:04:05 -> <now>
          Version: 1 -> 2
          WorkflowState: created -> removed
        changed backend.PlanningSites WorkerBOnTask
          Status: 70 -> 100
          UpdatedAt: 2020-01-02 03:04:05 -> <now>
          Version: 1 -> 2
        new backend.PlanningSitesVersions
          AreaId: Area
          AreaRuleId: AreaRule
          AreaRulePlanningsId: Task
          CreatedAt: 2020-01-02 03:04:05
          CreatedByUserId: 1
          PlanningId: 0
          PlanningSiteId: WorkerBOnTask
          SiteId: SiteB
          Status: 100
          UpdatedAt: <now>
          UpdatedByUserId: 1
          Version: 2
          WorkflowState: created
        new backend.TaskChangeFeedEntries
          AreaRulePlanningId: Task
          ComplianceId: FirstRound
          CreatedAt: <now>
          Kind: changed
          PlanDayKey: null
          PropertyId: Property
          SdkSiteId: null
          Source: EFormCompletedHandler
        """;

    private const string CompletedRoundFoundByDeadline = """
        new backend.ComplianceVersions
          AreaId: Area
          AreaName: Område
          CheckListSiteId: 0
          ComplianceId: FirstRound
          CreatedAt: 2020-01-02 03:04:05
          CreatedByUserId: 1
          Deadline: 2026-12-28 00:00:00
          ItemName: Tjek pumpe
          MicrotingSdkCaseId: CaseB
          MicrotingSdkeFormId: Form
          MovedToExpiredFolder: True
          PlanningCaseSiteId: PlanningCase
          PlanningId: Planning
          PropertyId: Property
          StartDate: 2026-12-21 00:00:00
          UpdatedAt: <now>
          UpdatedByUserId: 1
          Version: 2
          WorkflowState: removed
        changed backend.Compliances FirstRound
          MicrotingSdkCaseId: CaseA -> CaseB
          PlanningCaseSiteId: 0 -> PlanningCase
          UpdatedAt: 2020-01-02 03:04:05 -> <now>
          Version: 1 -> 2
          WorkflowState: created -> removed
        changed backend.PlanningSites WorkerBOnTask
          Status: 70 -> 100
          UpdatedAt: 2020-01-02 03:04:05 -> <now>
          Version: 1 -> 2
        new backend.PlanningSitesVersions
          AreaId: Area
          AreaRuleId: AreaRule
          AreaRulePlanningsId: Task
          CreatedAt: 2020-01-02 03:04:05
          CreatedByUserId: 1
          PlanningId: 0
          PlanningSiteId: WorkerBOnTask
          SiteId: SiteB
          Status: 100
          UpdatedAt: <now>
          UpdatedByUserId: 1
          Version: 2
          WorkflowState: created
        new backend.TaskChangeFeedEntries
          AreaRulePlanningId: Task
          ComplianceId: FirstRound
          CreatedAt: <now>
          Kind: changed
          PlanDayKey: null
          PropertyId: Property
          SdkSiteId: null
          Source: EFormCompletedHandler
        """;

    // Worker A completed the round first; this is what worker B's completion then changes. The handler finds
    // the removed Compliance again (its lookup by case has no WorkflowState filter) and deletes it again, but
    // the row does not change: no new version and no new UpdatedAt. The stored case is completed, so it is
    // kept, and the row is already removed, so there is nothing to save.
    private const string RoundCompletedASecondTime = """
        changed backend.PlanningSites WorkerBOnTask
          Status: 70 -> 100
          UpdatedAt: 2020-01-02 03:04:05 -> <now>
          Version: 1 -> 2
        new backend.PlanningSitesVersions
          AreaId: Area
          AreaRuleId: AreaRule
          AreaRulePlanningsId: Task
          CreatedAt: 2020-01-02 03:04:05
          CreatedByUserId: 1
          PlanningId: 0
          PlanningSiteId: WorkerBOnTask
          SiteId: SiteB
          Status: 100
          UpdatedAt: <now>
          UpdatedByUserId: 1
          Version: 2
          WorkflowState: created
        new backend.TaskChangeFeedEntries
          AreaRulePlanningId: Task
          ComplianceId: FirstRound
          CreatedAt: <now>
          Kind: changed
          PlanDayKey: null
          PropertyId: Property
          SdkSiteId: null
          Source: EFormCompletedHandler
        """;

    /// <summary>
    /// A weekly task with two workers and two open rounds; worker B completes the first round, whose
    /// compliance holds worker A's case. Compares every table of the backend-configuration, items-planning
    /// and SDK databases before and after, so a change not listed here fails, also in the next round or in
    /// the other task. In the last case worker A has already completed the round, and only what worker B's
    /// completion changes is recorded. Takes about 10 s per completion: the handler sleeps.
    /// <para>SUSPECT: the handler never updates the property's ComplianceStatus and
    /// ComplianceStatusThirty, so they stay as they were after a completion. The only code in this plugin
    /// that sets them, Core.CheckComplianceIntegrity, is not called. (The web plugin recomputes both when a
    /// case is completed there.)</para>
    /// <para>SUSPECT (first two cases): only the completing worker's PlanningSites row becomes 100, so worker A's row stays at
    /// 70 although the round's only compliance is gone.</para>
    /// </summary>
    [TestCase(FoundByItsCase)]
    [TestCase(FoundByDeadline)]
    [TestCase(SecondCompletion)]
    public async Task CompletedCase_ForACalendarTask_RecordsWhatChanges(string how)
    {
        var expected = (how switch
        {
            FoundByItsCase => CompletedRoundFoundByItsCase,
            FoundByDeadline => CompletedRoundFoundByDeadline,
            _ => RoundCompletedASecondTime,
        }).ReplaceLineEndings("\n");
        var workerAStatus = how == SecondCompletion ? 100 : 66;
        var firstRound = new DateTime(2026, 12, 28);
        var nextRound = new DateTime(2027, 1, 4);
        await GiveEveryTableItsOwnIdsAsync();
        var names = new Dictionary<long, string> { [SiteA] = "SiteA", [SiteB] = "SiteB" };

        int caseB;
        int form;
        int caseA;
        int nextCase;
        await using (var sdk = SdkCore().DbContextHelper.GetDbContext())
        {
            foreach (var originalId in new[] { "142663new2", "142664new2" })
            {
                if (!await sdk.CheckLists.AnyAsync(x => x.OriginalId == originalId))
                {
                    sdk.CheckLists.Add(new SdkCheckList { OriginalId = originalId });
                }
            }

            var taskForm = new SdkCheckList { OriginalId = "task-form" };
            sdk.CheckLists.Add(taskForm);
            await sdk.SaveChangesAsync();
            SdkCase NewCase(int status) => new()
            {
                CheckListId = taskForm.Id, Status = status, WorkflowState = Constants.WorkflowStates.Created,
            };
            SdkCase[] cases = [NewCase(workerAStatus), NewCase(100), NewCase(66)];
            foreach (var sdkCase in cases)
            {
                sdk.Cases.Add(sdkCase);
                await sdk.SaveChangesAsync();
            }

            form = taskForm.Id;
            (caseA, caseB, nextCase) = (cases[0].Id, cases[1].Id, cases[2].Id);
            names[form] = "Form";
            names[caseA] = "CaseA";
            names[caseB] = "CaseB";
            names[nextCase] = "NextCase";
        }

        Planning planning;
        Planning otherPlanning;
        PlanningCase planningCase;
        PlanningCase nextPlanningCase;
        await using (var itemsPlanning = ItemsPlanningHelper.GetDbContext())
        {
            Planning NewPlanning(DateTime nextExecution) => new()
            {
                RepeatEvery = 1, RepeatType = RepeatType.Week, DayOfWeek = DayOfWeek.Monday, Enabled = true,
                NextExecutionTime = nextExecution, LastExecutedTime = nextExecution.AddDays(-7),
                StartDate = new DateTime(2026, 11, 2), RelatedEFormId = form,
            };
            // Except when found by deadline, the planning has moved on to the next round, which must stay open.
            planning = NewPlanning((how == FoundByDeadline ? firstRound : nextRound).AddHours(5).AddMinutes(30));
            otherPlanning = NewPlanning(firstRound);
            itemsPlanning.Plannings.AddRange(planning, otherPlanning);
            await itemsPlanning.SaveChangesAsync();

            planningCase = new PlanningCase { PlanningId = planning.Id, MicrotingSdkeFormId = form, Status = 66 };
            nextPlanningCase = new PlanningCase { PlanningId = planning.Id, MicrotingSdkeFormId = form, Status = 66 };
            itemsPlanning.PlanningCases.AddRange(planningCase, nextPlanningCase);
            await itemsPlanning.SaveChangesAsync();

            PlanningCaseSite NewCaseSite(PlanningCase round, int site, int sdkCase, int status) => new()
            {
                PlanningId = planning.Id, PlanningCaseId = round.Id, MicrotingSdkSiteId = site,
                MicrotingSdkCaseId = sdkCase, MicrotingSdkeFormId = form, Status = status,
            };
            itemsPlanning.PlanningCaseSites.AddRange(
                NewCaseSite(planningCase, SiteA, caseA, workerAStatus),
                NewCaseSite(planningCase, SiteB, caseB, 100),
                NewCaseSite(nextPlanningCase, SiteB, nextCase, 66));
            await itemsPlanning.SaveChangesAsync();
        }

        names[planning.Id] = "Planning";
        names[planningCase.Id] = "PlanningCase";

        int propertyId;
        await using (var db = DbHelper.GetDbContext())
        {
            var property = await CreatePropertyAsync(db);
            propertyId = property.Id;
            property.ComplianceStatus = 2;
            property.ComplianceStatusThirty = 2;
            await property.Update(db);

            var task = await CreateTaskAsync(db, property.Id, planning.Id);
            var otherTask = await CreateTaskAsync(db, property.Id, otherPlanning.Id);
            async Task<int> SiteAsync(AreaRulePlanning owner, int site)
            {
                var planningSite = new BackendPlanningSite
                {
                    AreaRulePlanningsId = owner.Id, AreaRuleId = owner.AreaRuleId, AreaId = owner.AreaId, SiteId = site,
                    Status = 70, CreatedByUserId = 1, UpdatedByUserId = 1,
                };
                await planningSite.Create(db);
                return planningSite.Id;
            }

            names[await SiteAsync(task, SiteA)] = "WorkerAOnTask";
            names[await SiteAsync(task, SiteB)] = "WorkerBOnTask";
            names[await SiteAsync(otherTask, SiteB)] = "WorkerBOnOtherTask";

            async Task<int> RoundAsync(int planningId, DateTime deadline, int planningCaseId, int sdkCase)
            {
                var compliance = new Compliance
                {
                    PropertyId = property.Id, PlanningId = planningId, AreaId = task.AreaId, AreaName = "Område",
                    ItemName = "Tjek pumpe", Deadline = deadline, StartDate = deadline.AddDays(-7),
                    PlanningCaseSiteId = planningCaseId, MicrotingSdkCaseId = sdkCase, MicrotingSdkeFormId = form,
                    MovedToExpiredFolder = true, CreatedByUserId = 1, UpdatedByUserId = 1,
                };
                await compliance.Create(db);
                return compliance.Id;
            }

            names[await RoundAsync(planning.Id, firstRound, how == FoundByDeadline ? 0 : planningCase.Id, caseA)] = "FirstRound";
            names[await RoundAsync(planning.Id, nextRound, nextPlanningCase.Id, nextCase)] = "NextRound";
            names[await RoundAsync(otherPlanning.Id, firstRound, 0, 0)] = "OtherTaskRound";
            names[property.Id] = "Property";
            names[task.Id] = "Task";
            names[task.AreaRuleId] = "AreaRule";
            names[task.AreaId] = "Area";

            // Create() stamps the current time; a fixed one is told apart from what the handler writes.
            var seededAt = new DateTime(2020, 1, 2, 3, 4, 5);
            await db.Compliances.Where(x => x.PropertyId == property.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CreatedAt, seededAt).SetProperty(x => x.UpdatedAt, seededAt));
            await db.PlanningSites.Where(x => x.AreaRulePlanningsId == task.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CreatedAt, seededAt).SetProperty(x => x.UpdatedAt, seededAt));
        }

        Task CompleteAsync(int sdkCase) =>
            new EFormCompletedHandler(SdkCore(), ItemsPlanningHelper, DbHelper, null, Writer())
                .Handle(new eFormCompleted(sdkCase, null, null, null));

        var firstStartedAt = DateTime.UtcNow.AddMilliseconds(-1);
        if (how == SecondCompletion)
        {
            await CompleteAsync(caseA);
            await using var db = DbHelper.GetDbContext();
            var firstRoundId = (int)names.Single(x => x.Value == "FirstRound").Key;
            var removedRound = await db.Compliances.AsNoTracking().SingleAsync(x => x.Id == firstRoundId);
            Assert.That(removedRound.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed), "worker A's completion");
            Assert.That(removedRound.MicrotingSdkCaseId, Is.EqualTo(caseA), "worker A's completion");
        }

        // Only what worker B's completion changes is recorded.
        var before = await ReadAllTablesAsync();
        var startedAt = DateTime.UtcNow.AddMilliseconds(-1);
        await CompleteAsync(caseB);
        var endedAt = DateTime.UtcNow.AddMilliseconds(1);
        var after = await ReadAllTablesAsync();

        string Name(object value) => value switch
        {
            null => "null",
            DateTime time when time >= startedAt && time <= endedAt => "<now>",
            DateTime time when time >= firstStartedAt && time < startedAt => "<first completion>",
            DateTime time => time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture),
            int or long when names.TryGetValue(Convert.ToInt64(value), out var name) => name,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
        var changes = DescribeChanges(before, after, Name, expected);
        Assert.That(changes, Is.EqualTo(expected), $"All changes:\n{changes}\n");

        await using var check = DbHelper.GetDbContext();
        await using var itemsPlanningCheck = ItemsPlanningHelper.GetDbContext();
        var propertyAfter = await check.Properties.AsNoTracking().SingleAsync(x => x.Id == propertyId);
        var planningCaseAfter = await itemsPlanningCheck.PlanningCases.AsNoTracking().SingleAsync(x => x.Id == planningCase.Id);
        Assert.Multiple(() =>
        {
            Assert.That(propertyAfter.ComplianceStatus, Is.EqualTo(2), "not touched, see SUSPECT");
            Assert.That(propertyAfter.ComplianceStatusThirty, Is.EqualTo(2), "not touched, see SUSPECT");
            Assert.That(planningCaseAfter.Status, Is.EqualTo(66), "this handler leaves the PlanningCase alone");
        });
    }

    private const int SiteA = 910_000_001;
    private const int SiteB = 910_000_002;

    /// <summary>
    /// Starts each seeded table at its own id range, so an id has one meaning in all three databases: the
    /// recording can name it, and a wrong link (a PlanningCaseSite id where a PlanningCase id belongs) shows.
    /// </summary>
    private static async Task GiveEveryTableItsOwnIdsAsync()
    {
        var firstId = 910_000_000;
        foreach (var (database, tables) in new[]
                 {
                     (LiveFeedDatabases.SdkDb, new[] { "CheckLists", "Cases" }),
                     (LiveFeedDatabases.ItemsPlanningDb, ["Plannings", "PlanningCases", "PlanningCaseSites"]),
                     (LiveFeedDatabases.BackendConfigurationDb,
                         ["Properties", "Areas", "AreaRules", "AreaRulePlannings", "PlanningSites", "Compliances"]),
                 })
        {
            await using var connection = new MySqlConnection(LiveFeedDatabases.ConnectionString(database));
            await connection.OpenAsync();
            foreach (var table in tables)
            {
                firstId += 100_000;
                // The server keeps a higher counter when the table already has rows in this range.
                await using var command = new MySqlCommand($"ALTER TABLE `{table}` AUTO_INCREMENT = {firstId}", connection);
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    /// <summary>Every row of every table: table name, then row key, then column.</summary>
    private static async Task<SortedDictionary<string, Dictionary<string, SortedDictionary<string, object>>>> ReadAllTablesAsync()
    {
        var result = new SortedDictionary<string, Dictionary<string, SortedDictionary<string, object>>>(StringComparer.Ordinal);
        foreach (var (label, database) in new[]
                 {
                     ("backend", LiveFeedDatabases.BackendConfigurationDb), ("planning", LiveFeedDatabases.ItemsPlanningDb),
                     ("sdk", LiveFeedDatabases.SdkDb),
                 })
        {
            await using var connection = new MySqlConnection(LiveFeedDatabases.ConnectionString(database));
            await connection.OpenAsync();
            var tables = new List<string>();
            await using (var command = new MySqlCommand(
                             "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() " +
                             "AND TABLE_TYPE = 'BASE TABLE' AND TABLE_NAME <> '__EFMigrationsHistory'", connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            foreach (var table in tables)
            {
                var rows = new Dictionary<string, SortedDictionary<string, object>>();
                await using var command = new MySqlCommand($"SELECT * FROM `{table}`", connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var row = new SortedDictionary<string, object>(StringComparer.Ordinal);
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        row[reader.GetName(i)] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
                    }

                    // Padded, so the text order is the number order. A table without a numeric id: the whole row.
                    rows.Add(row.GetValueOrDefault("Id") is int or long
                        ? Convert.ToInt64(row["Id"]).ToString("D20", CultureInfo.InvariantCulture)
                        : string.Join("|", row.Select(x => Convert.ToString(x.Value, CultureInfo.InvariantCulture))), row);
                }

                result.Add($"{label}.{table}", rows);
            }
        }

        return result;
    }

    /// <summary>
    /// One block per changed, new or deleted row. A new row is shown whole, except its own id. A column that
    /// the recording does not know, because a later migration added it, is shown only when it holds
    /// something: an empty new column is no change for a tenant that does not use it.
    /// </summary>
    private static string DescribeChanges(
        SortedDictionary<string, Dictionary<string, SortedDictionary<string, object>>> before,
        SortedDictionary<string, Dictionary<string, SortedDictionary<string, object>>> after,
        Func<object, string> name, string recording)
    {
        var lines = new List<string>();
        foreach (var (table, rows) in after)
        {
            foreach (var key in rows.Keys.Union(before[table].Keys).Order(StringComparer.Ordinal))
            {
                before[table].TryGetValue(key, out var was);
                if (!rows.TryGetValue(key, out var now))
                {
                    lines.Add($"deleted {table} {name(was!.GetValueOrDefault("Id"))}");
                }
                else if (was != null)
                {
                    var changes = now.Where(x => !Equals(x.Value, was[x.Key])).ToList();
                    if (changes.Count > 0)
                    {
                        lines.Add($"changed {table} {name(now["Id"])}");
                        lines.AddRange(changes.Select(x => $"  {x.Key}: {name(was[x.Key])} -> {name(x.Value)}"));
                    }
                }
                else
                {
                    var header = $"new {table}";
                    var recorded = recording.Split('\n')
                        .SkipWhile(x => x != header).Skip(1).TakeWhile(x => x.StartsWith(' ')).ToList();
                    lines.Add(header);
                    lines.AddRange(now
                        .Where(x => x.Key != "Id")
                        .Where(x => recorded.Any(r => r.StartsWith($"  {x.Key}: ", StringComparison.Ordinal)) ||
                                    x.Value is not (null or 0 or 0L or false or ""))
                        .Select(x => $"  {x.Key}: {name(x.Value)}"));
                }
            }
        }

        return string.Join("\n", lines);
    }
}
