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
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

/// <summary>
/// The send log's dispatches for one send that may reach several worker sites: one
/// <see cref="NotificationDispatchBuilder"/> per (site, message slot). A slot is one distinct message
/// each device of the site gets (e.g. one of up to three chemical alerts); most senders have one.
/// The device count of a site is its number of distinct tokens; a targeted site without a token still
/// gets a dispatch with DeviceCount 0. No I/O; <see cref="RecordAll"/> hands the dispatches to the
/// background writer after the sender's own state is saved; it never throws (the log never blocks or fails a send).
/// </summary>
public sealed class NotificationDispatchSet
{
    private readonly Dictionary<(int SdkSiteId, int Slot), NotificationDispatchBuilder> _builders = new();
    private readonly List<NotificationDispatchBuilder> _ordered = [];

    /// <param name="sdkSiteIds">The targeted sites, including those without a device.</param>
    /// <param name="tokens">The devices the send goes to; their sites are targeted too.</param>
    /// <param name="slotCount">Distinct messages per device (at least 1).</param>
    /// <param name="subjectFor">The subject of a (site, slot) dispatch.</param>
    public NotificationDispatchSet(
        IEnumerable<int> sdkSiteIds,
        IEnumerable<DeviceToken> tokens,
        int slotCount,
        Func<int, int, NotificationDispatchSubject> subjectFor)
    {
        ArgumentNullException.ThrowIfNull(subjectFor);
        var devicesPerSite = (tokens ?? [])
            .Where(t => t != null)
            .GroupBy(t => t.SdkSiteId)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Id).Distinct().Count());
        var sites = (sdkSiteIds ?? []).Concat(devicesPerSite.Keys).Distinct().OrderBy(x => x);
        foreach (var site in sites)
        {
            for (var slot = 0; slot < Math.Max(1, slotCount); slot++)
            {
                var builder = new NotificationDispatchBuilder(subjectFor(site, slot), devicesPerSite.GetValueOrDefault(site));
                _builders[(site, slot)] = builder;
                _ordered.Add(builder);
            }
        }
    }

    /// <summary>One slot per device, the subject depending on the site only.</summary>
    public NotificationDispatchSet(
        IEnumerable<int> sdkSiteIds, IEnumerable<DeviceToken> tokens, Func<int, NotificationDispatchSubject> subjectFor)
        : this(sdkSiteIds, tokens, 1, (site, _) => subjectFor(site))
    {
    }

    /// <summary>Every dispatch, ordered by site then slot.</summary>
    internal IReadOnlyList<NotificationDispatchBuilder> Dispatches => _ordered;

    /// <summary>True when no targeted site has a device.</summary>
    public bool HasNoDevices => _ordered.All(d => d.DeviceCount == 0);

    /// <summary>The dispatch a token's result belongs to.</summary>
    internal NotificationDispatchBuilder For(DeviceToken token, int slot = 0) =>
        ForSite(token.SdkSiteId, slot)
        ?? throw new ArgumentException($"site {token.SdkSiteId} slot {slot} is not part of this send", nameof(token));

    /// <summary>The dispatch of a targeted site's slot; null when the site or slot is not part of this send.</summary>
    internal NotificationDispatchBuilder ForSite(int sdkSiteId, int slot = 0) =>
        _builders.GetValueOrDefault((sdkSiteId, slot));

    /// <summary>The pushed title and body on every dispatch, for a sender whose message is the same for
    /// every site (<see cref="NotificationDispatchBuilder.WithText"/>). Never throws.</summary>
    public NotificationDispatchSet WithText(string title, string body)
    {
        foreach (var builder in _ordered)
        {
            builder.WithText(title, body);
        }

        return this;
    }

    /// <summary>The entity every dispatch is about (<see cref="NotificationDispatchBuilder.WithSubject"/>). Never throws.</summary>
    public NotificationDispatchSet WithSubject(NotificationDispatchSubjectType? type, int? id)
    {
        foreach (var builder in _ordered)
        {
            builder.WithSubject(type, id);
        }

        return this;
    }

    /// <summary>FCM accepted the message for this token.</summary>
    public void Accepted(DeviceToken token, int slot = 0) => For(token, slot).Accepted(token);

    /// <summary>FCM answered with an error for this token.</summary>
    public void Failed(DeviceToken token, string errorCode, int slot = 0) => For(token, slot).Failed(token, errorCode);

    /// <summary>FCM answered every message of a batch, each with its own (error) code, and the sender
    /// treats them all as failed (e.g. a credential fault): one failure row per token.</summary>
    public void FailedAll(IReadOnlyList<DeviceToken> tokens, int offset, IReadOnlyList<MessagingErrorCode?> outcomes)
    {
        for (var i = 0; i < outcomes.Count && offset + i < tokens.Count; i++)
        {
            Failed(tokens[offset + i], FcmErrorCode.Of(outcomes[i]));
        }
    }

    /// <summary>The whole call failed: nothing is known about these tokens (no device rows).</summary>
    public void FailedUnanswered(IEnumerable<DeviceToken> tokens, string errorCode, int slot = 0)
    {
        foreach (var site in tokens.GroupBy(t => t.SdkSiteId))
        {
            For(site.First(), slot).FailedUnanswered(site.Count(), errorCode);
        }
    }

    /// <summary>The send call threw (<see cref="FcmErrorCode.OfException"/>): these (token, slot) messages are unanswered.</summary>
    public void FailedCall(IEnumerable<(DeviceToken Token, int Slot)> messages, Exception exception)
    {
        var code = FcmErrorCode.OfException(exception);
        foreach (var slot in messages.GroupBy(m => m.Slot))
        {
            FailedUnanswered(slot.Select(m => m.Token), code, slot.Key);
        }
    }

    /// <summary>
    /// Runs one send call; when it throws, <paramref name="unansweredOnFailure"/> (slot 0) are logged as
    /// unanswered (<see cref="FailedCall"/>) and the exception is rethrown unchanged.
    /// </summary>
    public Task<T> CallAsync<T>(Func<Task<T>> send, IEnumerable<DeviceToken> unansweredOnFailure) =>
        CallAsync(send, unansweredOnFailure.Select(t => (t, 0)));

    /// <summary>As <see cref="CallAsync{T}(Func{Task{T}}, IEnumerable{DeviceToken})"/>, for (token, slot) messages.</summary>
    public async Task<T> CallAsync<T>(Func<Task<T>> send, IEnumerable<(DeviceToken Token, int Slot)> unansweredOnFailure)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            FailedCall(unansweredOnFailure, e);
            throw;
        }
    }

    /// <summary>The token was soft-deleted: marks its failure rows (in every slot) pruned.</summary>
    public void Pruned(DeviceToken token)
    {
        foreach (var ((site, _), builder) in _builders)
        {
            if (site == token.SdkSiteId && builder.DeviceFailures.Any(f => f.DeviceTokenId == token.Id))
            {
                builder.Pruned(token);
            }
        }
    }

    /// <summary>
    /// Hands every dispatch of <paramref name="sets"/> to the background writer and returns at once (a
    /// slow log never delays a send or the next job). A null writer logs nothing. Never throws. The sets
    /// must not be changed afterwards.
    /// </summary>
    public static void RecordAll(BackgroundSendLog sendLog, IEnumerable<NotificationDispatchSet> sets)
    {
        if (sendLog == null)
        {
            return;
        }

        foreach (var builder in sets.SelectMany(s => s._ordered))
        {
            sendLog.Record(builder);
        }
    }
}
