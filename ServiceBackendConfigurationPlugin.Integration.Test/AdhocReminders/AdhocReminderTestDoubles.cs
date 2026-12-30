// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

/// <summary>Records every message the job hands to FCM; answers with <see cref="Outcome"/> (default: accepted).</summary>
public sealed class FakeAdhocReminderSender : IAdhocReminderSender
{
    public List<string> Prepared { get; } = [];

    public List<Message> Sent { get; } = [];

    public Func<Message, AdhocSendOutcome> Outcome { get; set; } = _ => new AdhocSendOutcome(true, null);

    public void Prepare(string serviceAccountJson) => Prepared.Add(serviceAccountJson);

    public Task<IReadOnlyList<AdhocSendOutcome>> SendEachAsync(
        string serviceAccountJson, IReadOnlyList<Message> messages)
    {
        Sent.AddRange(messages);
        return Task.FromResult<IReadOnlyList<AdhocSendOutcome>>(messages.Select(Outcome).ToList());
    }

#pragma warning disable CS0618 // Message.Token: see AdhocReminderJob for why the job uses it.
    public List<string> SentTokens() => Sent.Select(x => x.Token).ToList();
#pragma warning restore CS0618
}

/// <summary>A settable clock whose "server-local" zone is chosen by the test (UTC unless given).</summary>
public sealed class AdhocTestClock(TimeZoneInfo localZone = null) : TimeProvider
{
    private readonly TimeZoneInfo _localZone = localZone ?? TimeZoneInfo.Utc;

    public DateTimeOffset UtcNow { get; set; }

    /// <summary>Sets the clock to this wall-clock time in the clock's local zone.</summary>
    public DateTime LocalNow
    {
        set => UtcNow = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(value, DateTimeKind.Unspecified), _localZone));
    }

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public override TimeZoneInfo LocalTimeZone => _localZone;
}

/// <summary>
/// Group membership by table (tag id → site ids), with no SDK database behind it. Like the real lookup, only members
/// with a live PropertyWorkers row on the property are returned.
/// </summary>
public sealed class FakeAdhocGroupMembers : IAdhocGroupMembers
{
    public Dictionary<int, int[]> MembersByTag { get; } = [];

    public async Task<HashSet<int>> LiveMemberSiteIdsOnPropertyAsync(IReadOnlyCollection<int> tagIds,
        int propertyId, BackendConfigurationPnDbContext db)
    {
        var onProperty = db.PropertyWorkers
            .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != "removed")
            .Select(pw => pw.WorkerId)
            .ToHashSet();
        await Task.CompletedTask;
        return tagIds.SelectMany(id => MembersByTag.GetValueOrDefault(id, [])).Where(onProperty.Contains).ToHashSet();
    }
}

/// <summary>Site languages by table; a site not listed has none (Danish).</summary>
public sealed class FakeAdhocSiteLanguages : IAdhocSiteLanguages
{
    public Dictionary<int, string> BySite { get; } = [];

    public Task<Dictionary<int, string>> LanguageCodesAsync(IReadOnlyCollection<int> siteIds) =>
        Task.FromResult(siteIds.Where(BySite.ContainsKey).ToDictionary(id => id, id => BySite[id]));
}

/// <summary>Records every e-mail instead of sending it; <see cref="Key"/> is the tenant key, <see cref="Throw"/> fails the send.</summary>
public sealed class FakeAdhocEmailSender : IAdhocEmailSender
{
    // Not a real key: nothing is ever sent.
    public string Key { get; set; } = "fake-sendgrid-" + "key";

    public Exception Throw { get; set; }

    public List<(string To, string Subject, string Text)> Sent { get; } = [];

    public string ReadKey() => Key;

    public Task SendAsync(string key, string to, string subject, string text)
    {
        if (Throw != null)
        {
            return Task.FromException(Throw);
        }

        Sent.Add((to, subject, text));
        return Task.CompletedTask;
    }
}

/// <summary>The outbox job as Core.cs builds it, with fakes for FCM, e-mail, groups and languages.</summary>
public static class AdhocJobs
{
    public static ServiceBackendConfigurationPlugin.Scheduler.Jobs.AdhocNotificationJob Notification(
        BackendConfigurationDbContextHelper db, IAdhocReminderSender sender, TimeProvider clock,
        IAdhocEmailSender email = null, IAdhocGroupMembers groups = null, IAdhocSiteLanguages languages = null) =>
        new(db, sender, clock,
            new ServiceBackendConfigurationPlugin.Scheduler.Jobs.AdhocOverdueScanner(
                groups ?? new FakeAdhocGroupMembers(), languages ?? new FakeAdhocSiteLanguages()),
            email ?? new FakeAdhocEmailSender());
}
