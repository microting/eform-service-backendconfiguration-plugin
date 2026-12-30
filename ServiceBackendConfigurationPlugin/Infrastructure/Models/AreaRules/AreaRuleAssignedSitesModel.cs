// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace ServiceBackendConfigurationPlugin.Infrastructure.Models.AreaRules;

public sealed class AreaRuleAssignedSitesModel
{
    public int SiteId { get; set; }

    public bool Checked { get; set; }
}