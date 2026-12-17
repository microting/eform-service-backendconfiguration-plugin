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
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;
using BackendProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;

/// <summary>Names written into the Monday status e-mail's HTML body are HTML-encoded; Danish letters stay literal.</summary>
[TestFixture]
[NonParallelizable]
public class StatusEmailEncodingTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 14, 9, 0, 0);
    private const string Hostile = "A<b>&\"x\"</b>";
    private const string HostileEncoded = "A&lt;b&gt;&amp;&quot;x&quot;&lt;/b&gt;";

    private static async Task<string> RenderAsync(BackendProperty property)
    {
        var lists = await StatusEmailSeed.ListsAsync(property, FixedNow);
        var job = new SearchListJob(StatusEmailSeed.DbHelper, null, StatusEmailSeed.SdkCore(),
            StatusEmailSeed.ItemsPlanningHelper, null, null, null);
        return await job.GenerateComplianceList(lists.Expired, property.Name);
    }

    [Test]
    public async Task PropertyTaskAndWorkerNames_AreEncodedInHtml()
    {
        var property = await StatusEmailSeed.PropertyAsync(Hostile + " gård");
        var site = await StatusEmailSeed.SiteAsync("W<1>&\"w\"");
        var task = await StatusEmailSeed.TaskAsync(property, "Task " + Hostile, site, "F" + Hostile);
        await StatusEmailSeed.RoundAsync(property, task, "Task " + Hostile, FixedNow.Date.AddDays(-2));

        var html = await RenderAsync(property);

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain($"<span>{HostileEncoded} gård</span>"));
            Assert.That(html, Does.Contain($"<span>Task {HostileEncoded}</span>"));
            Assert.That(html, Does.Contain($"<span>F{HostileEncoded}</span>"));
            Assert.That(html, Does.Contain("<span>W&lt;1&gt;&amp;&quot;w&quot;<br></span>"));
            Assert.That(html, Does.Not.Contain("<b>"));
        });
    }

    [Test]
    public void EncodeName_EncodesOnlyTheFourCharacters()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SearchListJob.EncodeName(Hostile), Is.EqualTo(HostileEncoded));
            Assert.That(SearchListJob.EncodeName("a&amp;b"), Is.EqualTo("a&amp;amp;b"));
            Assert.That(SearchListJob.EncodeName(null), Is.Null);
        });
    }

    [Test]
    public async Task DanishLetters_StayLiteral()
    {
        const string name = "Æblegård Øst – å";
        var property = await StatusEmailSeed.PropertyAsync(name);
        var site = await StatusEmailSeed.SiteAsync(name);
        var task = await StatusEmailSeed.TaskAsync(property, name, site);
        await StatusEmailSeed.RoundAsync(property, task, name, FixedNow.Date.AddDays(-2));

        var html = await RenderAsync(property);

        Assert.Multiple(() =>
        {
            Assert.That(html.Split($"<span>{name}</span>").Length - 1, Is.EqualTo(2), "property and task");
            Assert.That(html, Does.Contain($"<span>{name}<br></span>"));
            Assert.That(html, Does.Not.Contain("&#"));
        });
    }
}
