// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>
/// Mirrors <c>BackendConfiguration.Pn.Services.GoogleDrive.GoogleDriveAuthService.MintChannelJwt</c>.
/// Mints a <c>{typ:"channel", customerInstanceUrl, channelId, exp}</c>
/// HS256-signed JWT. Used by PR-6's daily channel renewal to mint fresh
/// channel-token JWTs that the OAuth proxy validates before fanning Drive
/// notifications back to the customer instance.
/// </summary>
internal static class DriveJwtMinter
{
    public static string MintChannelJwt(string customerInstanceUrl, string channelId, DateTime exp, string proxySigningKey)
    {
        if (string.IsNullOrEmpty(proxySigningKey))
        {
            throw new InvalidOperationException(
                "GoogleDrive:ProxySigningKey is not configured.");
        }

        var header = new Dictionary<string, object>
        {
            ["alg"] = "HS256",
            ["typ"] = "JWT"
        };
        var payload = new Dictionary<string, object>
        {
            ["typ"] = "channel",
            ["customerInstanceUrl"] = customerInstanceUrl,
            ["channelId"] = channelId,
            ["exp"] = ((DateTimeOffset)exp).ToUnixTimeSeconds()
        };

        var headerB64 = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(header));
        var payloadB64 = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signingInput = Encoding.UTF8.GetBytes($"{headerB64}.{payloadB64}");
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(proxySigningKey));
        var signature = Base64UrlEncode(hmac.ComputeHash(signingInput));
        return $"{headerB64}.{payloadB64}.{signature}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
