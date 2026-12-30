// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Messages;

public sealed class eFormCompleted(int? caseId, int? microtingUId, int? checkId, int? siteUId)
{
    public int? CaseId { get;} = caseId;
    public int? MicrotingUId { get; } = microtingUId;
    public int? CheckId { get; } = checkId;
    public int? SiteUId { get; } = siteUId;
}