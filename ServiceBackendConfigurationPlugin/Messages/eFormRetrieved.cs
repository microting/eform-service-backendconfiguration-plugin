// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Messages;

public class eFormRetrieved(int caseId)
{
    public int CaseId { get; protected set; } = caseId;
}