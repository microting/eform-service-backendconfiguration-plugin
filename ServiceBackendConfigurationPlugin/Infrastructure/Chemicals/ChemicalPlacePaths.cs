#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Chemicals;

/// <summary>
/// Kemi places are shared areas (R15). The path of an area is the names from the top-level area down, joined with
/// " › " ("Stald 1 › Kemirum"); a top-level area's is its name, and the property root is never part of it. Any area
/// state counts: a placement is read by its area. Mirrors the plugin's ChemicalPlaces.PathsAsync.
/// </summary>
public static class ChemicalPlacePaths
{
    private const string Separator = " › ";

    /// <summary>The path of every area on the properties, in one read.</summary>
    public static async Task<Dictionary<int, string>> LoadAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> propertyIds)
    {
        var ids = propertyIds.Distinct().ToList();
        var areas = await db.PropertyLocations.AsNoTracking()
            .Where(a => ids.Contains(a.PropertyId))
            .Select(a => new Area(a.Id, a.ParentId, a.Name, a.Kind))
            .ToDictionaryAsync(a => a.Id);
        return areas.Values.ToDictionary(a => a.Id, a => PathOf(areas, a));
    }

    private sealed record Area(int Id, int? ParentId, string? Name, PropertyLocationKind Kind);

    /// <summary>The area's path; a cycle is walked once.</summary>
    private static string PathOf(IReadOnlyDictionary<int, Area> areas, Area area)
    {
        var names = new List<string>();
        var seen = new HashSet<int>();
        var at = area;
        while (at is not null && seen.Add(at.Id))
        {
            if (at.Kind != PropertyLocationKind.PropertyRoot)
            {
                names.Add(at.Name ?? string.Empty);
            }

            at = at.ParentId is { } parentId ? areas.GetValueOrDefault(parentId) : null;
        }

        names.Reverse();
        return string.Join(Separator, names);
    }
}
