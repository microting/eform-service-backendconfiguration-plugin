// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>The SDK language code of each worker site, for pushes rendered by the service.</summary>
public interface IAdhocSiteLanguages
{
    /// <summary>Site id → SDK Languages.LanguageCode; a site without one is missing (rendered in Danish).</summary>
    Task<Dictionary<int, string>> LanguageCodesAsync(IReadOnlyCollection<int> siteIds);
}

/// <summary><see cref="IAdhocSiteLanguages"/> over the SDK database (the plugin's SiteLanguageCodesAsync).</summary>
public sealed class SdkAdhocSiteLanguages(eFormCore.Core core) : IAdhocSiteLanguages
{
    public async Task<Dictionary<int, string>> LanguageCodesAsync(IReadOnlyCollection<int> siteIds)
    {
        if (siteIds.Count == 0)
        {
            return [];
        }

        await using var sdk = core.DbContextHelper.GetDbContext();
        var ids = siteIds.ToList();
        return await (from site in sdk.Sites.AsNoTracking()
                join language in sdk.Languages.AsNoTracking() on site.LanguageId equals language.Id
                where ids.Contains(site.Id)
                select new { site.Id, language.LanguageCode })
            .ToDictionaryAsync(x => x.Id, x => x.LanguageCode ?? "");
    }
}
