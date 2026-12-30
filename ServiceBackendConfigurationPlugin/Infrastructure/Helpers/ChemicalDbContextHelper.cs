// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using ChemicalsBase.Infrastructure;
using ChemicalsBase.Infrastructure.Data.Factories;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

public sealed class ChemicalDbContextHelper(string connectionString)
{
    private string ConnectionString { get;} = connectionString;

    public ChemicalsDbContext GetDbContext()
    {
        ChemicalsContextFactory contextFactory = new ChemicalsContextFactory();

        return contextFactory.CreateDbContext(new[] { ConnectionString });
    }
}