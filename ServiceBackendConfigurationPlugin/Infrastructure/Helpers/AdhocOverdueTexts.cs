// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using System.Linq;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>
/// The Overdue push (phase 4): one when a task's deadline has passed. The other Adhoc push texts are rendered by the
/// plugin (AdhocNotificationOutbox); this one is written by the service's overdue scanner, so its copy lives here in
/// the same 26 languages with the plugin's language rule. The body holds no words: the task title and "Adhoc".
/// </summary>
public static class AdhocOverdueTexts
{
    public const string Danish = "da";
    public const string English = "en";

    private const string Body = "{title} · Adhoc";

    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        [Danish] = "Fristen er overskredet",
        [English] = "The deadline has passed",
        ["de-DE"] = "Die Frist ist überschritten",
        ["uk-UA"] = "Термін минув",
        ["pl-PL"] = "Termin minął",
        ["no-NO"] = "Fristen er utløpt",
        ["sv-SE"] = "Tidsfristen har passerat",
        ["es-ES"] = "El plazo ha vencido",
        ["fr-FR"] = "Le délai est dépassé",
        ["it-IT"] = "La scadenza è passata",
        ["nl-NL"] = "De deadline is verstreken",
        ["pt-BR"] = "O prazo venceu",
        ["pt-PT"] = "O prazo expirou",
        ["fi-FI"] = "Määräaika on umpeutunut",
        ["et-ET"] = "Tähtaeg on möödas",
        ["lv-LV"] = "Termiņš ir beidzies",
        ["lt-LT"] = "Terminas praėjo",
        ["ro-RO"] = "Termenul a expirat",
        ["bg-BG"] = "Срокът е изтекъл",
        ["sk-SK"] = "Termín uplynul",
        ["sl-SL"] = "Rok je potekel",
        ["is-IS"] = "Fresturinn er liðinn",
        ["cs-CZ"] = "Termín vypršel",
        ["hr-HR"] = "Rok je istekao",
        ["el-GR"] = "Η προθεσμία έληξε",
        ["hu-HU"] = "A határidő lejárt",
    };

    /// <summary>The plugin's AdhocNotificationOutbox.SupportedLanguages: "da", "en" and 24 SDK codes.</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = Titles.Keys.ToList();

    /// <summary>The plugin's rule: missing or "da…" = Danish, a supported code matched in full, anything else English.</summary>
    public static string ResolveLanguage(string languageCode)
    {
        if (string.IsNullOrEmpty(languageCode) || languageCode.StartsWith(Danish, StringComparison.OrdinalIgnoreCase))
        {
            return Danish;
        }

        return SupportedLanguages.FirstOrDefault(code =>
            string.Equals(code, languageCode, StringComparison.OrdinalIgnoreCase)) ?? English;
    }

    public static (string Title, string Body) Render(string taskTitle, string languageCode) =>
        (Titles[ResolveLanguage(languageCode)], Body.Replace("{title}", taskTitle));
}
