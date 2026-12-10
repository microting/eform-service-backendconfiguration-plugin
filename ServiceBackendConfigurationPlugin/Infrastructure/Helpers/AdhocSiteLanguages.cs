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
