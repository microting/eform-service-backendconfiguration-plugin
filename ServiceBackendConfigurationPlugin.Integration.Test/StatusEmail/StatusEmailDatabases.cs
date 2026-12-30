// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace ServiceBackendConfigurationPlugin.Integration.Test.StatusEmail;

using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Factories;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Factories;
using Microting.ItemsPlanningBase.Infrastructure.Data.Factories;
using MySqlConnector;
using NUnit.Framework;
using Testcontainers.MariaDb;

/// <summary>
/// The Monday status e-mail tests' own MariaDB: a Testcontainers container on a random port, with a
/// backend-configuration, an items-planning and an SDK database. Never port 3306.
/// </summary>
[SetUpFixture]
public class StatusEmailDatabases
{
    public const string BackendConfigurationDb = "status-email-backend-configuration";
    public const string ItemsPlanningDb = "status-email-items-planning";
    public const string SdkDb = "status-email-sdk";
    private const int CommandTimeoutSeconds = 600;

    private static readonly MariaDbContainer Container = new MariaDbBuilder("mariadb:11.2")
        .WithPassword("secretpassword")
        .Build();

    public static string ConnectionString(string database) =>
        new MySqlConnectionStringBuilder
        {
            Server = Container.Hostname, Port = Container.GetMappedPublicPort(3306), Database = database,
            UserID = "root", Password = "secretpassword", ConvertZeroDateTime = true,
        }.ConnectionString;

    [OneTimeSetUp]
    public async Task CreateDatabases()
    {
        await Container.StartAsync();
        using (var backendConfiguration = new BackendConfigurationPnContextFactory().CreateDbContext([ConnectionString(BackendConfigurationDb)]))
        {
            backendConfiguration.Database.SetCommandTimeout(CommandTimeoutSeconds);
            await backendConfiguration.Database.MigrateAsync();
        }

        using (var itemsPlanning = new ItemsPlanningPnContextFactory().CreateDbContext([ConnectionString(ItemsPlanningDb)]))
        {
            itemsPlanning.Database.SetCommandTimeout(CommandTimeoutSeconds);
            await itemsPlanning.Database.MigrateAsync();
        }

        using (var sdk = new MicrotingDbContextFactory().CreateDbContext([ConnectionString(SdkDb)]))
        {
            sdk.Database.SetCommandTimeout(CommandTimeoutSeconds);
            await sdk.Database.MigrateAsync();
        }
    }

    [OneTimeTearDown]
    public async Task StopContainer() => await Container.DisposeAsync();

    /// <summary>The statements the SDK database has been asked since <see cref="StartLoggingAsync"/>.</summary>
    public static async Task StartLoggingAsync()
    {
        await using var connection = new MySqlConnection(ConnectionString(SdkDb));
        await connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     "SET GLOBAL log_output = 'TABLE'", "TRUNCATE TABLE mysql.general_log", "SET GLOBAL general_log = 'ON'",
                 })
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    public static async Task<int> CountLoggedAsync(string like)
    {
        await using var connection = new MySqlConnection(ConnectionString(SdkDb));
        await connection.OpenAsync();
        await using var off = new MySqlCommand("SET GLOBAL general_log = 'OFF'", connection);
        await off.ExecuteNonQueryAsync();
        await using var command = new MySqlCommand(
            "SELECT COUNT(*) FROM mysql.general_log WHERE command_type = 'Query' AND argument LIKE @like", connection);
        command.Parameters.AddWithValue("@like", like);
        return System.Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}
