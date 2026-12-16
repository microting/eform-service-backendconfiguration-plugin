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
