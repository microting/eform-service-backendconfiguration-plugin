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
