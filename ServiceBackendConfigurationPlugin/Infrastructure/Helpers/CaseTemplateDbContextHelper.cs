// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using Microting.eFormCaseTemplateBase.Infrastructure.Data;
using Microting.eFormCaseTemplateBase.Infrastructure.Data.Factories;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

public sealed class CaseTemplateDbContextHelper(string connectionString)
{
    private string ConnectionString { get;} = connectionString;

    public CaseTemplatePnDbContext GetDbContext()
    {
        CaseTemplatePnContextFactory contextFactory = new CaseTemplatePnContextFactory();

        return contextFactory.CreateDbContext(new[] { ConnectionString });
    }
}