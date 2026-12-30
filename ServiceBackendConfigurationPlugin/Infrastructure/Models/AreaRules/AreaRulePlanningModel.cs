// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Models.AreaRules;

public sealed class AreaRulePlanningModel
{
    public int? Id { get; set; }

    public int RuleId { get; set; }

    public bool Status { get; set; }

    public bool SendNotifications { get; set; }

    public DateTime StartDate { get; set; }

    public int PropertyId { get; set; }

    public AreaRuleTypePlanningModel TypeSpecificFields { get; set; }

    public List<AreaRuleAssignedSitesModel> AssignedSites { get; set; }
        = new ();

    public bool ComplianceEnabled { get; set; }
}