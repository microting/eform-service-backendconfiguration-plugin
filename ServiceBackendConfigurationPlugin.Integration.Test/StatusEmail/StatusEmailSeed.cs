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
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NUnit.Framework;
using SendGrid.Helpers.Mail;
using ServiceBackendConfigurationPlugin.Infrastructure.Models;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;
using BackendProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using ItemsPlanningSite = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;

/// <summary>Seeds one property with tasks and rounds for the Monday status e-mail tests.</summary>
internal static class StatusEmailSeed
{
    public static readonly BackendConfigurationDbContextHelper DbHelper =
        new(StatusEmailDatabases.ConnectionString(StatusEmailDatabases.BackendConfigurationDb));

    public static readonly ItemsPlanningDbContextHelper ItemsPlanningHelper =
        new(StatusEmailDatabases.ConnectionString(StatusEmailDatabases.ItemsPlanningDb));

    public static eFormCore.Core SdkCore() =>
        new() { DbContextHelper = new DbContextHelper(StatusEmailDatabases.ConnectionString(StatusEmailDatabases.SdkDb)) };

    public sealed record SeededTask(int AreaRulePlanningId, int PlanningId, int AreaId, int FormId);

    public static async Task<BackendProperty> PropertyAsync(string name)
    {
        await using var db = DbHelper.GetDbContext();
        var property = new BackendProperty
        {
            Name = name, Address = "Markvej 1", CHR = Guid.NewGuid().ToString("N")[..8],
            CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await property.Create(db);
        return property;
    }

    public static async Task<int> SiteAsync(string name)
    {
        await using var sdk = SdkCore().DbContextHelper.GetDbContext();
        var site = new Site { Name = name, LanguageId = await DanishIdAsync(sdk) };
        sdk.Sites.Add(site);
        await sdk.SaveChangesAsync();
        return site.Id;
    }

    public static async Task<int> TagAsync(string name)
    {
        await using var sdk = SdkCore().DbContextHelper.GetDbContext();
        var tag = new Tag { Name = name };
        await tag.Create(sdk);
        return tag.Id;
    }

    private static async Task<int> DanishIdAsync(MicrotingDbContext sdk)
    {
        var danish = await sdk.Languages.FirstOrDefaultAsync(x => x.LanguageCode == "da");
        if (danish == null)
        {
            danish = new Language { LanguageCode = "da", Name = "Dansk" };
            sdk.Languages.Add(danish);
            await sdk.SaveChangesAsync();
        }

        return danish.Id;
    }

    /// <summary>
    /// A weekly task named <paramref name="name"/> in the folder <paramref name="folderName"/>: on <paramref name="siteId"/> when
    /// given, otherwise team-only (no planning site).
    /// </summary>
    public static async Task<SeededTask> TaskAsync(BackendProperty property, string name, int? siteId,
        string folderName = "Stalde")
    {
        int languageId;
        int formId;
        int folderId;
        await using (var sdk = SdkCore().DbContextHelper.GetDbContext())
        {
            languageId = await DanishIdAsync(sdk);
            var form = new CheckList { OriginalId = Guid.NewGuid().ToString("N") };
            var folder = new Folder { Name = folderName };
            sdk.CheckLists.Add(form);
            sdk.Folders.Add(folder);
            await sdk.SaveChangesAsync();
            sdk.FolderTranslations.Add(new FolderTranslation { FolderId = folder.Id, LanguageId = languageId, Name = folderName });
            await sdk.SaveChangesAsync();
            (formId, folderId) = (form.Id, folder.Id);
        }

        int planningId;
        await using (var itemsPlanning = ItemsPlanningHelper.GetDbContext())
        {
            var planning = new Planning
            {
                RepeatEvery = 1, RepeatType = RepeatType.Week, DayOfWeek = DayOfWeek.Monday, Enabled = true,
                StartDate = new DateTime(2026, 1, 5), RelatedEFormId = formId, SdkFolderId = folderId,
                SdkFolderName = folderName,
            };
            itemsPlanning.Plannings.Add(planning);
            await itemsPlanning.SaveChangesAsync();
            itemsPlanning.PlanningNameTranslation.Add(new PlanningNameTranslation
            {
                PlanningId = planning.Id, LanguageId = languageId, Name = name,
            });
            if (siteId != null)
            {
                itemsPlanning.PlanningSites.Add(new ItemsPlanningSite { PlanningId = planning.Id, SiteId = siteId.Value });
            }

            await itemsPlanning.SaveChangesAsync();
            planningId = planning.Id;
        }

        await using var db = DbHelper.GetDbContext();
        var area = new Area { CreatedByUserId = 1, UpdatedByUserId = 1 };
        await area.Create(db);
        var areaRule = new AreaRule { AreaId = area.Id, PropertyId = property.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await areaRule.Create(db);
        var task = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, AreaId = area.Id, PropertyId = property.Id, ItemPlanningId = planningId,
            ComplianceEnabled = true, Status = true, CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await task.Create(db);
        db.AreaTranslations.Add(new AreaTranslation { AreaId = area.Id, LanguageId = languageId, Name = "Område" });
        await db.SaveChangesAsync();
        return new SeededTask(task.Id, planningId, area.Id, formId);
    }

    /// <summary>An open round of the task with the given deadline.</summary>
    public static async Task<int> RoundAsync(BackendProperty property, SeededTask task, string name, DateTime deadline)
    {
        int caseId;
        await using (var sdk = SdkCore().DbContextHelper.GetDbContext())
        {
            var sdkCase = new SdkCase
            {
                CheckListId = task.FormId, Status = 66, WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created,
            };
            sdk.Cases.Add(sdkCase);
            await sdk.SaveChangesAsync();
            caseId = sdkCase.Id;
        }

        await using var db = DbHelper.GetDbContext();
        var compliance = new Compliance
        {
            PropertyId = property.Id, PlanningId = task.PlanningId, AreaId = task.AreaId, AreaName = "Område",
            ItemName = name, Deadline = deadline, StartDate = deadline.AddDays(-7), MicrotingSdkCaseId = caseId,
            MicrotingSdkeFormId = task.FormId, CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await compliance.Create(db);
        return compliance.Id;
    }

    /// <summary>Makes the task a control of <paramref name="state"/> with <paramref name="tagId"/> as its group.</summary>
    public static async Task LinkAsControlAsync(BackendProperty property, SeededTask task, int tagId, ControlState state)
    {
        await using var db = DbHelper.GetDbContext();
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await set.Create(db);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = new DateTime(2026, 12, 1),
            CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await rollout.Create(db);
        await new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = property.Id, ControlTemplateId = task.AreaRulePlanningId, LocationKey = 0, Part = ControlTaskPart.Main,
            Generation = 1, AreaRulePlanningId = task.AreaRulePlanningId, ItemPlanningId = task.PlanningId,
            State = state, WrittenName = "Kontrol", CreatedByUserId = 1, UpdatedByUserId = 1,
        }.Create(db);
        await SetGroupAsync(task, tagId);
    }

    /// <summary>Gives the task's live worker group (the one "Planlægning" edits).</summary>
    public static async Task SetGroupAsync(SeededTask task, int tagId)
    {
        await using var db = DbHelper.GetDbContext();
        foreach (var old in await db.AreaRulePlanningWorkerTags
                     .Where(x => x.AreaRulePlanningId == task.AreaRulePlanningId).ToListAsync())
        {
            await old.Delete(db);
        }

        await new AreaRulePlanningWorkerTag
        {
            AreaRulePlanningId = task.AreaRulePlanningId, TagId = tagId, CreatedByUserId = 1, UpdatedByUserId = 1,
        }.Create(db);
    }

    public static async Task<SearchListJob.StatusEmailLists> ListsAsync(BackendProperty property, DateTime now)
    {
        await using var sdk = SdkCore().DbContextHelper.GetDbContext();
        var danish = await sdk.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode == "da");
        var job = new SearchListJob(DbHelper, null, SdkCore(), ItemsPlanningHelper, null, null, null);
        return await job.BuildStatusEmailListsAsync(property, now, danish,
            new EmailAddress("sender@example.com", "Opgavestatus: test"), "1234");
    }

    /// <summary>Every list, with the row's stable fields only (no database ids), one line per row.</summary>
    public static string Describe(SearchListJob.StatusEmailLists lists) => string.Join("\n",
        new (string, List<ComplianceModel>)[]
        {
            ("DoneLast24Hours", lists.DoneLast24Hours), ("ExpiredLast24Hours", lists.ExpiredLast24Hours),
            ("ExpiredToday", lists.ExpiredToday), ("ExpiringIn1Month", lists.ExpiringIn1Month),
            ("ExpiringOver1Month", lists.ExpiringOver1Month), ("Expired", lists.Expired),
        }.SelectMany(l => l.Item2.OrderBy(m => m.Deadline).ThenBy(m => m.ItemName).Select(m =>
            $"{l.Item1}|{m.ItemName}|{m.ControlArea}|{m.FolderName}|{m.Deadline:yyyy-MM-dd HH:mm}|" +
            $"{string.Join(";", m.Responsible.Select(r => r.Value))}|{m.WorkflowState}")));
}
