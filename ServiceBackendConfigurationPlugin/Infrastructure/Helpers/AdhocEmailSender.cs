// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
