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
namespace ServiceBackendConfigurationPlugin.Integration.Test;

using System.Linq;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>The Overdue push copy (phase 4) in the plugin's 26 languages, with the plugin's language rule.</summary>
[TestFixture]
public class AdhocOverdueTextsTests
{
    [Test]
    public void SupportedLanguages_MatchThePluginList()
    {
        // AdhocNotificationOutbox.SupportedLanguages in eform-backendconfiguration-plugin.
        Assert.That(AdhocOverdueTexts.SupportedLanguages, Is.EquivalentTo(new[]
        {
            "da", "en", "de-DE", "uk-UA", "pl-PL", "no-NO", "sv-SE", "es-ES", "fr-FR", "it-IT", "nl-NL", "pt-BR",
            "pt-PT", "fi-FI", "et-ET", "lv-LV", "lt-LT", "ro-RO", "bg-BG", "sk-SK", "sl-SL", "is-IS", "cs-CZ",
            "hr-HR", "el-GR", "hu-HU",
        }));
    }

    [Test]
    public void EveryLanguageIsTranslated()
    {
        var english = AdhocOverdueTexts.Render("T", "en").Title;
        foreach (var language in AdhocOverdueTexts.SupportedLanguages)
        {
            var (title, body) = AdhocOverdueTexts.Render("Lækage", language);
            Assert.That(title, Is.Not.Empty, language);
            Assert.That(body, Is.EqualTo("Lækage · Adhoc"), language);
            if (language != "en")
            {
                Assert.That(title, Is.Not.EqualTo(english), language);
            }
        }

        Assert.That(AdhocOverdueTexts.SupportedLanguages.Select(l => AdhocOverdueTexts.Render("T", l).Title)
            .Distinct().Count(), Is.GreaterThan(20));
    }

    [Test]
    public void Danish()
    {
        Assert.That(AdhocOverdueTexts.Render("Lækage", "da-DK"), Is.EqualTo(("Fristen er overskredet", "Lækage · Adhoc")));
        Assert.That(AdhocOverdueTexts.Render("Leak", "en-US"), Is.EqualTo(("The deadline has passed", "Leak · Adhoc")));
        Assert.That(AdhocOverdueTexts.Render("T", "de-DE").Title, Is.EqualTo("Die Frist ist überschritten"));
    }

    [TestCase(null, "da")]
    [TestCase("", "da")]
    [TestCase("da", "da")]
    [TestCase("da-DK", "da")]
    [TestCase("en-US", "en")]
    [TestCase("de-DE", "de-DE")]
    [TestCase("DE-de", "de-DE")]
    [TestCase("pt-BR", "pt-BR")]
    [TestCase("pt-PT", "pt-PT")]
    [TestCase("tr-TR", "en")]
    [TestCase("xx", "en")]
    public void ResolveLanguage(string code, string expected)
    {
        Assert.That(AdhocOverdueTexts.ResolveLanguage(code), Is.EqualTo(expected));
    }
}
