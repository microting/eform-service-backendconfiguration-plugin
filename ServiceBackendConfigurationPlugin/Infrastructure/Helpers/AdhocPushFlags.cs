// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.eForm.Infrastructure.Constants;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>
/// The visible adhoc push flags (<c>AdhocDispatchPushEnabled</c>, <c>AdhocReminderPushEnabled</c>) are on unless a
/// parseable <c>false</c> is stored: a missing, removed or unparsable row means on (D3).
/// </summary>
internal static class AdhocPushFlags
{
    public static async Task<bool> IsOnAsync(BackendConfigurationPnDbContext db, string name, CancellationToken ct = default)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return !bool.TryParse(value?.Trim(), out var on) || on;
    }
}
