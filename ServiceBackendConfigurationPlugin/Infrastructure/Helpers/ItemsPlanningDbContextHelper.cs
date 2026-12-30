// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Factories;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

public sealed class ItemsPlanningDbContextHelper(string connectionString)
{
    private string ConnectionString { get;} = connectionString;

    public ItemsPlanningPnDbContext GetDbContext()
    {
        ItemsPlanningPnContextFactory contextFactory = new ItemsPlanningPnContextFactory();

        return contextFactory.CreateDbContext(new[] { ConnectionString });
    }
}