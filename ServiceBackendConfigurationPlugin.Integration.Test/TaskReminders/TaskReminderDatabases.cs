// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.TaskReminders;

using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;
using NUnit.Framework;

/// <summary>
/// Private databases for the task reminder tests, created once per run on the MariaDB the service CI
/// job already starts (localhost:3306), as <c>ChemicalJobDatabases</c> does. <see cref="NoTableDb"/>
/// is migrated and then loses its TaskNotifications table: a tenant whose web plugin has not migrated.
/// </summary>
[SetUpFixture]
public class TaskReminderDatabases
{
    public const string Db = "task-reminders-backend-configuration";
    public const string NoTableDb = "task-reminders-backend-configuration-no-table";

    private const int CommandTimeoutSeconds = 600;

    public static string ConnectionString(string database) =>
        $"Server = localhost; port = 3306; Database = {database}; user = root; password = secretpassword; Convert Zero Datetime = true;";

    [OneTimeSetUp]
    public void CreateDatabases()
    {
        foreach (var database in new[] { Db, NoTableDb })
        {
            using var db = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString(database)]);
            db.Database.SetCommandTimeout(CommandTimeoutSeconds);
            db.Database.EnsureDeleted();
            db.Database.Migrate();
        }

        using var noTable = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString(NoTableDb)]);
        noTable.Database.ExecuteSqlRaw("DROP TABLE `TaskNotifications`");
    }

    [OneTimeTearDown]
    public void DropDatabases()
    {
        foreach (var database in new[] { Db, NoTableDb })
        {
            using var db = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString(database)]);
            db.Database.EnsureDeleted();
        }
    }
}
