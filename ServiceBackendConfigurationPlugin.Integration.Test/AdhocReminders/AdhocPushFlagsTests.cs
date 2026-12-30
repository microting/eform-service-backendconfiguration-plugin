// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>The visible adhoc push flags are on unless a parseable false is stored (D3).</summary>
[TestFixture]
public class AdhocPushFlagsTests : AdhocOutboxTestBase
{
    private static async Task<bool> IsOnAsync()
    {
        await using var db = DbHelper.GetDbContext();
        return await AdhocPushFlags.IsOnAsync(db, AdhocOverdueScanner.DispatchPushEnabledKey);
    }

    [TestCase(null, true)]
    [TestCase("true", true)]
    [TestCase("false", false)]
    [TestCase(" FALSE ", false)]
    [TestCase("junk", true)]
    public async Task IsOn_FollowsTheStoredValue(string stored, bool expected)
    {
        await SetSettingAsync(AdhocOverdueScanner.DispatchPushEnabledKey, stored);

        Assert.That(await IsOnAsync(), Is.EqualTo(expected));
    }

    [Test]
    public async Task Removed_false_row_counts_as_missing()
    {
        await SetSettingAsync(AdhocOverdueScanner.DispatchPushEnabledKey, null);
        await using (var db = DbHelper.GetDbContext())
        {
            db.PluginConfigurationValues.Add(new PluginConfigurationValue
            {
                Name = AdhocOverdueScanner.DispatchPushEnabledKey,
                Value = "false",
                WorkflowState = Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed,
            });
            await db.SaveChangesAsync();
        }

        Assert.That(await IsOnAsync(), Is.True);
    }
}
