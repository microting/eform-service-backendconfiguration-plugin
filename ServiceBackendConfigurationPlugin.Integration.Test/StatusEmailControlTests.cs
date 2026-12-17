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

namespace ServiceBackendConfigurationPlugin.Integration.Test.StatusEmail;

using System;
using System.Linq;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

/// <summary>The Monday status e-mail names the worker group in "Ansvarlig" on a control's rows.</summary>
[TestFixture]
[NonParallelizable]
public class StatusEmailControlTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 14, 9, 0, 0);

    [Test]
    public async Task ControlRow_NamesTheGroup()
    {
        var property = await StatusEmailSeed.PropertyAsync("Gård kontrol");
        var group = await StatusEmailSeed.TagAsync("Staldfolk");
        var control = await StatusEmailSeed.TaskAsync(property, "Kontrol af stald", null);
        await StatusEmailSeed.LinkAsControlAsync(property, control, group, ControlState.Running);
        await StatusEmailSeed.RoundAsync(property, control, "Kontrol af stald", FixedNow.Date.AddDays(-2));
        var ordinary = await StatusEmailSeed.TaskAsync(property, "Rengør stald", null);
        await StatusEmailSeed.RoundAsync(property, ordinary, "Rengør stald", FixedNow.Date.AddDays(-2));

        var lists = await StatusEmailSeed.ListsAsync(property, FixedNow);

        var controlRow = lists.Expired.Single(x => x.ItemName == "Kontrol af stald");
        var ordinaryRow = lists.Expired.Single(x => x.ItemName == "Rengør stald");
        Assert.Multiple(() =>
        {
            Assert.That(controlRow.Responsible, Is.EqualTo(new[] { new System.Collections.Generic.KeyValuePair<int, string>(0, "Staldfolk") }));
            Assert.That(ordinaryRow.Responsible, Is.Empty, "a task that is not a control keeps its blank column");
        });
    }

    [Test]
    public async Task ControlRow_WithPlanningSites_ListsTheSitesAsToday()
    {
        var property = await StatusEmailSeed.PropertyAsync("Gård kontrol med sites");
        var group = await StatusEmailSeed.TagAsync("Staldfolk");
        var site = await StatusEmailSeed.SiteAsync("Worker C");
        var control = await StatusEmailSeed.TaskAsync(property, "Kontrol med site", site);
        await StatusEmailSeed.LinkAsControlAsync(property, control, group, ControlState.Running);
        await StatusEmailSeed.RoundAsync(property, control, "Kontrol med site", FixedNow.Date.AddDays(-2));

        var lists = await StatusEmailSeed.ListsAsync(property, FixedNow);

        Assert.That(lists.Expired.Single().Responsible.Select(x => x.Value), Is.EqualTo(new[] { "Worker C" }));
    }

    [Test]
    public async Task ControlRows_CountedUnderTodaysHeadings_ByState()
    {
        var property = await StatusEmailSeed.PropertyAsync("Gård kontroller");
        var group = await StatusEmailSeed.TagAsync("Staldfolk");
        foreach (var state in new[] { ControlState.NotStarted, ControlState.Paused, ControlState.Closed })
        {
            // No open rounds: nothing of them is listed.
            var idle = await StatusEmailSeed.TaskAsync(property, $"Kontrol {state}", null);
            await StatusEmailSeed.LinkAsControlAsync(property, idle, group, state);
        }

        var running = await StatusEmailSeed.TaskAsync(property, "Kontrol Running", null);
        await StatusEmailSeed.LinkAsControlAsync(property, running, group, ControlState.Running);
        var today = await StatusEmailSeed.RoundAsync(property, running, "Kontrol Running", FixedNow.Date.AddDays(1));
        var overdue = await StatusEmailSeed.RoundAsync(property, running, "Kontrol Running", FixedNow.Date.AddDays(-5));
        var later = await StatusEmailSeed.RoundAsync(property, running, "Kontrol Running", FixedNow.Date.AddDays(10));

        var lists = await StatusEmailSeed.ListsAsync(property, FixedNow);

        Assert.Multiple(() =>
        {
            Assert.That(lists.ExpiredToday.Select(x => x.Id), Is.EqualTo(new[] { today }));
            Assert.That(lists.Expired.Select(x => x.Id), Is.EqualTo(new[] { overdue }));
            Assert.That(lists.ExpiringIn1Month.Select(x => x.Id), Is.EqualTo(new[] { later }));
            Assert.That(lists.DoneLast24Hours, Is.Empty);
            Assert.That(lists.ExpiringOver1Month, Is.Empty);
            Assert.That(lists.ExpiredToday.Concat(lists.Expired).Concat(lists.ExpiringIn1Month)
                .All(x => x.Responsible.Select(r => r.Value).SequenceEqual(new[] { "Staldfolk" })), Is.True);
        });
    }

    [Test]
    public async Task GroupChangedInPlanning_ShowsNewGroup()
    {
        var property = await StatusEmailSeed.PropertyAsync("Gård ny gruppe");
        var first = await StatusEmailSeed.TagAsync("Staldfolk");
        var second = await StatusEmailSeed.TagAsync("Marken");
        var control = await StatusEmailSeed.TaskAsync(property, "Kontrol af mark", null);
        await StatusEmailSeed.LinkAsControlAsync(property, control, first, ControlState.Running);
        await StatusEmailSeed.RoundAsync(property, control, "Kontrol af mark", FixedNow.Date.AddDays(-2));
        Assert.That((await StatusEmailSeed.ListsAsync(property, FixedNow)).Expired.Single().Responsible.Single().Value,
            Is.EqualTo("Staldfolk"));

        await StatusEmailSeed.SetGroupAsync(control, second);

        var row = (await StatusEmailSeed.ListsAsync(property, FixedNow)).Expired.Single();
        Assert.That(row.Responsible.Single(), Is.EqualTo(new System.Collections.Generic.KeyValuePair<int, string>(0, "Marken")));
    }

    [Test]
    public async Task GroupName_IsHtmlEncoded()
    {
        const string name = "Team <b>&amp; Co</b>";
        var property = await StatusEmailSeed.PropertyAsync("Gård kodning");
        var group = await StatusEmailSeed.TagAsync(name);
        var control = await StatusEmailSeed.TaskAsync(property, "Kontrol kodning", null);
        await StatusEmailSeed.LinkAsControlAsync(property, control, group, ControlState.Running);
        await StatusEmailSeed.RoundAsync(property, control, "Kontrol kodning", FixedNow.Date.AddDays(-2));

        var row = (await StatusEmailSeed.ListsAsync(property, FixedNow)).Expired.Single();

        Assert.That(row.Responsible.Single().Value, Is.EqualTo("Team &lt;b&gt;&amp;amp; Co&lt;/b&gt;"));
    }
}
