// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>Each push recipient's own preferences, set from the Adhoc app (SetUserPrefs, app_id "adhoc").</summary>
public static class AdhocRecipientPrefs
{
    /// <summary>
    /// The stored, live (site, "adhoc") rows of <paramref name="siteIds"/>. A site without one is missing: it has not
    /// used the new app's settings, so it keeps today's behaviour (owner decision 2026-12-10: no quiet hours; the
    /// categories default to on).
    /// </summary>
    public static async Task<Dictionary<int, UserNotificationPreference>> LoadAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> siteIds)
    {
        var ids = siteIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return (await db.UserNotificationPreferences.AsNoTracking()
                .Where(p => p.SdkSiteId != null && ids.Contains(p.SdkSiteId.Value)
                            && p.AppId == AdhocReminderJob.AdhocAppId
                            && p.WorkflowState != Constants.WorkflowStates.Removed)
                .ToListAsync())
            .ToDictionary(p => p.SdkSiteId!.Value);
    }
}
