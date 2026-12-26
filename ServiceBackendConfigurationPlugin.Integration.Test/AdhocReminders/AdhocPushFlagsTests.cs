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
