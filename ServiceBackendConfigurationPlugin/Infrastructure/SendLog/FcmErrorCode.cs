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
