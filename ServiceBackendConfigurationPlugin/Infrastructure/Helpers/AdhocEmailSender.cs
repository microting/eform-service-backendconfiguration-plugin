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
using System.Net;
using System.Threading.Tasks;
using SendGrid;
using SendGrid.Helpers.Mail;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>The leader e-mail of the Adhoc outbox (phase 4): per event or as the daily summary.</summary>
public interface IAdhocEmailSender
{
    /// <summary>The tenant's EmailSettings:SendGridKey, or null/empty when none is set (then no e-mail is sent).</summary>
    string ReadKey();

    /// <summary>Plain text. Throws when not accepted; <see cref="AdhocEmailAuthException"/> when the key is rejected.</summary>
    Task SendAsync(string key, string to, string subject, string text);
}

/// <summary>SendGrid answered 401/403: the key is wrong, retrying cannot help.</summary>
public sealed class AdhocEmailAuthException(string message) : InvalidOperationException(message);

/// <summary>SendGrid with the tenant's key and Microting's no-reply sender, as the chemical digest uses.</summary>
public sealed class SendGridAdhocEmailSender(Func<string> readKey, Func<string, SendGridMessage, Task<Response>> send)
    : IAdhocEmailSender
{
    public const string FromAddress = "no-reply@microting.com";
    public const string FromName = "Microting Adhoc";

    public string ReadKey() => readKey();

    public async Task SendAsync(string key, string to, string subject, string text)
    {
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("EmailSettings:SendGridKey is not set.");
        }

        var response = await send(key, MailHelper.CreateSingleEmail(
            new EmailAddress(FromAddress, FromName), new EmailAddress(to), subject, text, null));
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new AdhocEmailAuthException($"SendGrid answered {(int)response.StatusCode} for an Adhoc e-mail.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"SendGrid answered {(int)response.StatusCode} for an Adhoc e-mail.");
        }
    }

    /// <summary>A pass-through to SendGrid; tests and CI use a fake sender instead.</summary>
    public static Task<Response> SendWithSendGridAsync(string key, SendGridMessage message) =>
        new SendGridClient(key).SendEmailAsync(message);
}
