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
