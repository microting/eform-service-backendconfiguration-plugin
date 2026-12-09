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

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>Who is in a worker group on a property (spec §13.3, D-12), for the reminder recipients.</summary>
public interface IAdhocGroupMembers
{
    /// <summary>
    /// Live members of <paramref name="tagIds"/> (SiteTags not removed, site not removed, worker not resigned) that
    /// have a live PropertyWorkers row on <paramref name="propertyId"/>. Empty for no tags, without querying.
    /// </summary>
    Task<HashSet<int>> LiveMemberSiteIdsOnPropertyAsync(IReadOnlyCollection<int> tagIds, int propertyId,
        BackendConfigurationPnDbContext db);
}

/// <summary>
/// <see cref="IAdhocGroupMembers"/> over the SDK database. The membership predicate RESTATES the plugin's
/// <c>WorkerTagMembershipService.LiveMemberships</c> (eform-backendconfiguration-plugin,
/// Services/WorkerTagMembership/WorkerTagMembershipService.cs), which owns the rule: the service cannot reference the
/// plugin. Change both together (decision J17).
/// </summary>
public sealed class SdkAdhocGroupMembers(eFormCore.Core core) : IAdhocGroupMembers
{
    public async Task<HashSet<int>> LiveMemberSiteIdsOnPropertyAsync(IReadOnlyCollection<int> tagIds,
        int propertyId, BackendConfigurationPnDbContext db)
    {
        if (tagIds.Count == 0)
        {
            return [];
        }

        var propertySites = await db.PropertyWorkers.AsNoTracking()
            .LiveOnProperty(propertyId, taskManagementOnly: false)
            .Select(pw => pw.WorkerId)
            .Distinct()
            .ToListAsync();
        if (propertySites.Count == 0)
        {
            return [];
        }

        var tags = tagIds.Distinct().ToList();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var members = await sdk.SiteTags.AsNoTracking()
            .Where(st => st.TagId != null && st.SiteId != null
                         && tags.Contains(st.TagId.Value)
                         && propertySites.Contains(st.SiteId.Value)
                         && st.WorkflowState != Constants.WorkflowStates.Removed
                         && sdk.Sites.Any(s => s.Id == st.SiteId && s.WorkflowState != Constants.WorkflowStates.Removed)
                         && !sdk.SiteWorkers.Any(sw => sw.SiteId == st.SiteId && sw.Worker.Resigned))
            .Select(st => st.SiteId.Value)
            .Distinct()
            .ToListAsync();
        return [..members];
    }
}

/// <summary>The PropertyWorkers filter the Adhoc recipient rules share (spec §13.3).</summary>
public static class AdhocPropertyWorkers
{
    /// <summary>
    /// Live rows of <paramref name="propertyId"/>; with <paramref name="taskManagementOnly"/> (AdhocAccessEnforced on)
    /// only those that may receive tasks (TaskManagementEnabled not false).
    /// </summary>
    public static IQueryable<PropertyWorker> LiveOnProperty(this IQueryable<PropertyWorker> workers, int propertyId,
        bool taskManagementOnly) =>
        workers.Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Constants.WorkflowStates.Removed
                            && (!taskManagementOnly || pw.TaskManagementEnabled != false));
}
