// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace ServiceBackendConfigurationPlugin.Integration.Test
{
    using System.Linq;
    using System.Reflection;
    using NUnit.Framework;
    using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

    /// <summary>
    /// flutter-chemistry spec §12: the legacy eForm chemical flow is removed.
    /// The 02:00 register sync in SearchListJob stays; the 03:00/04:00
    /// entity-list and KemiKontrol report steps and the case handler go.
    /// </summary>
    [TestFixture]
    public class LegacyChemicalFlowRemovedTests
    {
        private static readonly Assembly ServiceAssembly = typeof(SearchListJob).Assembly;

        [Test]
        public void ChemicalCaseCompletedMessageAndHandlerAreGone()
        {
            var typeNames = ServiceAssembly.GetTypes().Select(t => t.Name).ToList();

            Assert.That(typeNames, Has.None.EqualTo("ChemicalCaseCompleted"));
            Assert.That(typeNames, Has.None.EqualTo("ChemicalCaseCompletedHandler"));
        }

        [Test]
        public void SearchListJob_NoLongerBuildsChemicalCasesOrReports()
        {
            var methodNames = typeof(SearchListJob)
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Select(m => m.Name)
                .ToList();

            Assert.That(methodNames, Has.None.EqualTo("ModifyChemicalMainElement"));
            Assert.That(methodNames, Has.None.EqualTo("GenerateProductList"));
        }

        [Test]
        public void KemiKontrolReportResourcesAreGone()
        {
            Assert.That(ServiceAssembly.GetManifestResourceNames(), Has.None.Contains("KemiKontrol_rapport"));
        }
    }
}
