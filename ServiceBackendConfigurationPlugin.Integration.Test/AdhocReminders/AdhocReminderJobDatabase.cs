// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;
using NUnit.Framework;

/// <summary>
/// A private, migrated database for the AdhocReminderJob tests, created once per run on the MariaDB the
/// service CI job already starts (localhost:3306), as <c>TaskReminderDatabases</c> does.
/// </summary>
[SetUpFixture]
public class AdhocReminderJobDatabase
{
    private const string Db = "adhoc-reminder-job-backend-configuration";

    private const int CommandTimeoutSeconds = 600;

    public static string ConnectionString =>
        $"Server = localhost; port = 3306; Database = {Db}; user = root; password = secretpassword; Convert Zero Datetime = true;";

    [OneTimeSetUp]
    public void CreateDatabase()
    {
        using var db = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString]);
        db.Database.SetCommandTimeout(CommandTimeoutSeconds);
        db.Database.EnsureDeleted();
        db.Database.Migrate();
    }

    [OneTimeTearDown]
    public void DropDatabase()
    {
        using var db = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString]);
        db.Database.EnsureDeleted();
    }
}
