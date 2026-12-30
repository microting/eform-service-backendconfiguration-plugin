// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>FCM's answer for one message of a send: accepted, or the error code (null when FCM gave none).</summary>
public sealed record AdhocSendOutcome(bool Success, MessagingErrorCode? ErrorCode);

/// <summary>
/// The push seam of <see cref="AdhocReminderJob"/>. The real implementation is
/// <see cref="FirebaseAdhocReminderSender"/>; tests use a fake that records the messages.
/// </summary>
public interface IAdhocReminderSender
{
    /// <summary>Applies the adhoc service-account JSON. Called once per tick before any send;
    /// throws when the JSON is not a service-account key.</summary>
    void Prepare(string serviceAccountJson);

    /// <summary>One FCM call for up to 500 messages; one outcome per message, in order. A failure
    /// of the whole call (network, timeout, auth) is thrown.</summary>
    Task<IReadOnlyList<AdhocSendOutcome>> SendEachAsync(string serviceAccountJson, IReadOnlyList<Message> messages);
}

/// <summary>Sends through the job's own named FirebaseApp — see <see cref="AdhocReminderJob.EnsureAdhocMessaging"/>.</summary>
public sealed class FirebaseAdhocReminderSender : IAdhocReminderSender
{
    public void Prepare(string serviceAccountJson) => AdhocReminderJob.EnsureAdhocMessaging(serviceAccountJson);

    public async Task<IReadOnlyList<AdhocSendOutcome>> SendEachAsync(
        string serviceAccountJson, IReadOnlyList<Message> messages)
    {
        var batch = await AdhocReminderJob.EnsureAdhocMessaging(serviceAccountJson).SendEachAsync(messages);
        return batch.Responses
            .Select(x => new AdhocSendOutcome(x.IsSuccess, x.IsSuccess ? null : x.Exception?.MessagingErrorCode))
            .ToList();
    }
}
