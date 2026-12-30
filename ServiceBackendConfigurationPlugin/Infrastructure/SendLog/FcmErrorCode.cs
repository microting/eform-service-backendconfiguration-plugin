// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Text;
using FirebaseAdmin.Messaging;

namespace ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>
/// FCM error codes as the service stores them (TaskNotifications.LastError and the send log): kebab
/// case, e.g. "unregistered", "sender-id-mismatch".
/// </summary>
public static class FcmErrorCode
{
    /// <summary>A per-message code; null (no code) is "send-error".</summary>
    public static string Of(MessagingErrorCode? code)
    {
        if (code == null)
        {
            return "send-error";
        }

        var name = code.Value.ToString();
        var result = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                result.Append('-');
            }

            result.Append(char.ToLowerInvariant(name[i]));
        }

        return result.ToString();
    }

    /// <summary>
    /// The code of a whole send call that threw: "timeout" for a cancelled (timed-out) call, the FCM code
    /// of a <see cref="FirebaseMessagingException"/>, otherwise "send-error".
    /// </summary>
    public static string OfException(Exception exception) => exception switch
    {
        OperationCanceledException => "timeout",
        FirebaseMessagingException { MessagingErrorCode: { } code } => Of(code),
        _ => "send-error"
    };
}
