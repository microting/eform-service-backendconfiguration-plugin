// Copyright (c) 2007 - 2020 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace ServiceBackendConfigurationPlugin.Messages;

public sealed class EformParsedByServer(int? caseId, int? MicrotingUId, int? checkId)
{
    public int? CaseId { get; } = caseId;
    public int? MicrotingUId { get; } = MicrotingUId;
    public int? CheckId { get; } = checkId;
}