using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Sentry;
using ServiceBackendConfigurationPlugin.Infrastructure.Chemicals;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Infrastructure.SendLog;

namespace ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// flutter-chemistry deadline and status push (spec §9), once a day in the
/// first hourly tick from 05:00 UTC each day, after the 02:00 UTC register sync.
///
/// Opt-in per tenant, like AdhocReminderJob: nothing happens unless
/// <see cref="FeatureFlagKey"/> is "true" (absent = off; ops switch it on
/// with setup_firebase_push.py --app chemistry --with-reminder-flag). The FCM
/// credential is <see cref="ServiceAccountJsonKey"/> (Firebase project
/// microting-chemistry). Recipients are the SDK sites with Admin or Remove on
/// the property that are still active property workers; tokens are
/// DeviceTokens with AppId <see cref="ChemistryAppId"/>.
///
/// Dedupe is ChemicalAlertLog (Channel Push), across the MovedFromPlacementId
/// lineage (ChemicalAlertPlanner). A property's alerts are logged only when its
/// send reached at least one device (a run with transient failures only, or
/// credential/payload failures only, is retried the next day). DeadToken is
/// pruned at once; SenderIdMismatch and InvalidArgument tokens are pruned after
/// the loop, and only if the run delivered something.
/// See Plan D decisions 3–8.
/// </summary>
public class ChemicalAlertJob(
    BackendConfigurationDbContextHelper dbContextHelper,
    ChemicalDbContextHelper chemicalDbContextHelper,
    IChemicalSdkDirectory sdkDirectory,
    IChemicalPushSender pushSender,
    TimeProvider time,
    INotificationSendLog sendLog = null) : IJob
{
    public const string FeatureFlagKey = "BackendConfigurationSettings:ChemistryAlertPushEnabled";

    public const string ServiceAccountJsonKey = "BackendConfigurationSettings:ChemistryFirebaseServiceAccountJson";

    /// <summary>
    /// DeviceTokens.AppId flutter-chemistry registers with (Plan D Contract C2).
    /// Replicated in flutter-chemistry; nothing enforces agreement — see the
    /// same warning on AdhocReminderJob.AdhocAppId.
    /// </summary>
    public const string ChemistryAppId = "chemistry";

    public const int RunHourUtc = 5;

    private readonly BackgroundSendLog _sendLog = BackgroundSendLog.For(sendLog);

    // "Log once + skip" latch for a missing credential; resets when it appears.
    private static bool _missingCredentialsLogged;

    // Overlapping hourly ticks (a slow SearchListJob can outlast the 60-minute
    // period) must not run the job twice in one pod. Across pods (the two-pod
    // RollingUpdate overlap) the idempotent ChemicalAlertLog plus logging after
    // any delivery bounds a duplicate to the seconds of overlap; GET_LOCK is
    // deliberately not used (it is node-local on Galera).
    private static readonly SemaphoreSlim RunGate = new(1, 1);

    public async Task Execute()
    {
        if (!await RunGate.WaitAsync(0))
        {
            Console.WriteLine("info: ChemicalAlertJob - previous run still active; skipping this tick");
            return;
        }

        try
        {
            await RunAsync();
        }
        catch (Exception e)
        {
            if (await ChemicalSchemaGate.ShouldSkipTenantAsync(chemicalDbContextHelper, e))
            {
                Console.WriteLine("info: ChemicalAlertJob - chemical schema is not migrated yet (MySQL 1054/1146); skipping this tenant");
                return;
            }

            Console.WriteLine($"fail: ChemicalAlertJob - {e.Message}");
            SentrySdk.CaptureException(e);
        }
        finally
        {
            RunGate.Release();
        }
    }

    /// <summary>One tick. Public so tests can observe exceptions that Execute reports to Sentry.</summary>
    public async Task RunAsync()
    {
        var utcNow = time.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(utcNow);
        // Not "hour == 5": a slow earlier job in the tick could push every tick of that
        // hour out of the window and skip a day. Run at the first tick from 05:00 UTC
        // on, once per UTC day per process; the Push log dedupe makes a re-run after a
        // restart safe.
        if (utcNow.Hour < RunHourUtc || _lastCompletedRun == today)
        {
            return;
        }

        if (await RunCoreAsync(utcNow))
        {
            _lastCompletedRun = today;
        }
    }

    // Set only after a run that reached the planner; a missing flag/credential/customerNo retries next tick.
    private DateOnly? _lastCompletedRun;

    /// <returns>True when the run completed (even with nothing due); false when it must be retried on a later tick.</returns>
    private async Task<bool> RunCoreAsync(DateTime utcNow)
    {
        await using var db = dbContextHelper.GetDbContext();
        if (!bool.TryParse(await ReadValueAsync(db, FeatureFlagKey), out var enabled) || !enabled)
        {
            return false;
        }

        var serviceAccountJson = await ReadValueAsync(db, ServiceAccountJsonKey);
        if (string.IsNullOrEmpty(serviceAccountJson))
        {
            if (!_missingCredentialsLogged)
            {
                Console.WriteLine($"warn: ChemicalAlertJob - {ServiceAccountJsonKey} is not set; skipping");
                _missingCredentialsLogged = true;
            }

            // The flag is ON but nothing can be pushed: tell an operator, once per run.
            SentrySdk.CaptureMessage(
                $"ChemicalAlertJob - the push flag is on but {ServiceAccountJsonKey} is not set; no chemistry push can be sent.",
                scope => scope.SetFingerprint(["chemical-alert-no-credential"]), SentryLevel.Error);
            return false;
        }

        _missingCredentialsLogged = false;

        var open = await (
                from placement in db.ChemicalPlacements
                // A placement is read by its area (a Kemi place is a shared area), whatever the area's state.
                join location in db.PropertyLocations on placement.PropertyLocationId equals location.Id
                join property in db.Properties on location.PropertyId equals property.Id
                where placement.RemovedAt == null
                      && placement.WorkflowState != Constants.WorkflowStates.Removed
                      && property.WorkflowState != Constants.WorkflowStates.Removed
                select new { placement.Id, location.PropertyId, placement.ChemicalId, placement.ObservedStatus })
            .AsNoTracking()
            .ToListAsync();
        if (open.Count == 0)
        {
            return true;
        }

        var movedFrom = await db.ChemicalPlacements.AsNoTracking()
            .Where(p => p.MovedFromPlacementId != null)
            .Select(p => new { p.Id, p.MovedFromPlacementId })
            .ToDictionaryAsync(x => x.Id, x => x.MovedFromPlacementId);
        var placements = open
            .Select(p => new ChemicalAlertPlacement(p.Id, p.PropertyId, p.ChemicalId, p.ObservedStatus,
                ChemicalAlertPlanner.Lineage(p.Id, movedFrom)))
            .ToList();
        var lineageIds = placements.SelectMany(p => p.Lineage).Distinct().ToList();
        var sentLog = await db.ChemicalAlertLogs.AsNoTracking()
            .Where(x => x.Channel == ChemicalAlertChannelEnum.Push && lineageIds.Contains(x.PlacementId))
            .Select(x => new ChemicalAlertLogKey(x.PlacementId, x.Threshold, x.DeadlineKind, x.Status))
            .ToListAsync();
        var register = await ChemicalRegisterFactsReader.LoadAsync(
            chemicalDbContextHelper, placements.Select(p => p.ChemicalId).Distinct().ToList());
        if (register == null)
        {
            // The plugin has not migrated this tenant's chemical database yet; retry on a later tick.
            Console.WriteLine("info: ChemicalAlertJob - chemical schema is not migrated yet; skipping this tenant");
            return false;
        }

        var plan = ChemicalAlertPlanner.Plan(placements, register, sentLog, ChemicalAlertRules.CopenhagenToday(utcNow));
        await StoreObservedStatusAsync(db, plan.ObservedStatusUpdates);
        if (plan.DueAlerts.Count == 0)
        {
            return true;
        }

        var customerNo = await ChemicalCustomerNo.TryReadAsync(sdkDirectory, nameof(ChemicalAlertJob), "chemical-alert-customerno-empty");
        if (string.IsNullOrEmpty(customerNo))
        {
            return false;
        }

        var run = new RunTally();

        foreach (var property in plan.DueAlerts.GroupBy(a => a.PropertyId))
        {
            try
            {
                await SendForPropertyAsync(db, serviceAccountJson, customerNo, property.Key, property.ToList(), utcNow, run);
            }
            catch (Exception e)
            {
                // Nothing was logged for this property: it retries tomorrow and
                // must not sink the other properties. A failed SaveChanges leaves
                // its entities tracked; drop them so the next property starts clean.
                db.ChangeTracker.Clear();
                Console.WriteLine($"fail: ChemicalAlertJob property {property.Key} - {e.Message}");
                SentrySdk.CaptureException(e);
            }
        }

        try
        {
            await PruneSuspectTokensAsync(db, run);
        }
        finally
        {
            // Send log: written after the prune, so the suspect tokens pruned run-wide are marked too.
            NotificationDispatchSet.RecordAll(_sendLog, run.Dispatches);
        }

        return true;
    }

    /// <summary>SDK site ids with Admin or Remove on the property that are still active workers there.</summary>
    public static IQueryable<int> SelectRecipientSiteIds(
        IQueryable<ChemicalWorkerPermission> permissions, IQueryable<PropertyWorker> propertyWorkers, int propertyId) =>
        permissions
            .Where(p => p.PropertyId == propertyId
                        && p.WorkflowState != Constants.WorkflowStates.Removed
                        && (p.Admin || p.Remove))
            .Where(p => propertyWorkers.Any(w => w.PropertyId == propertyId
                                                 && w.WorkerId == p.WorkerId
                                                 && w.WorkflowState != Constants.WorkflowStates.Removed))
            .Select(p => p.WorkerId)
            .Distinct();

    /// <summary>Live chemistry-app tokens of the given sites (AppId equality keeps the index usable);
    /// report-only installs without an FcmToken are skipped.</summary>
    public static IQueryable<DeviceToken> SelectRecipientTokens(IQueryable<DeviceToken> deviceTokens, List<int> sdkSiteIds) =>
        deviceTokens
            .Where(x => x.AppId == ChemistryAppId)
            .Where(x => x.WorkflowState == Constants.WorkflowStates.Created)
            .Where(x => sdkSiteIds.Contains(x.SdkSiteId))
            .Where(x => !string.IsNullOrEmpty(x.FcmToken));

    /// <summary>Run-wide evidence for the prune decision (see <see cref="PruneSuspectTokensAsync"/>).</summary>
    private sealed class RunTally
    {
        public int Delivered { get; set; }

        /// <summary>DeviceToken ids that answered SenderIdMismatch or InvalidArgument.</summary>
        public HashSet<int> SuspectTokenIds { get; } = [];

        /// <summary>DeviceToken ids that received at least one push: never pruned as suspects.</summary>
        public HashSet<int> DeliveredTokenIds { get; } = [];

        public List<int> SuspectProperties { get; } = [];

        /// <summary>The send log's dispatches of every property's send, recorded at the end of the run.</summary>
        public List<NotificationDispatchSet> Dispatches { get; } = [];
    }

    /// <summary>The send log's error code of a chemistry push outcome.</summary>
    internal static string SendLogErrorCode(ChemicalPushOutcome outcome) => outcome switch
    {
        ChemicalPushOutcome.DeadToken => "unregistered",
        ChemicalPushOutcome.InvalidArgument => "invalid-argument",
        ChemicalPushOutcome.SenderIdMismatch => "sender-id-mismatch",
        _ => "transient"
    };

    /// <summary>
    /// The send log's dispatches of one property's send: one per recipient site and message slot. Up to
    /// <see cref="ChemicalPushMessages.MaxIndividualAlertsPerProperty"/> alerts are one ChemicalAlert slot
    /// each, about its placement (in the order <see cref="ChemicalPushMessages.Compose"/> sends them); more
    /// are one ChemicalAlertSummary, about the property only.
    /// </summary>
    internal static NotificationDispatchSet SendLogDispatches(
        int propertyId, IReadOnlyList<ChemicalDueAlert> alerts, IEnumerable<int> siteIds, IEnumerable<DeviceToken> tokens)
    {
        var summary = alerts.Count > ChemicalPushMessages.MaxIndividualAlertsPerProperty;
        var kind = summary ? NotificationDispatchKind.ChemicalAlertSummary : NotificationDispatchKind.ChemicalAlert;
        var dispatches = new NotificationDispatchSet(siteIds, tokens, summary ? 1 : alerts.Count, (site, _) =>
            new NotificationDispatchSubject(kind, NotificationSender.ServiceContainer, ChemistryAppId, site,
                PropertyId: propertyId));
        if (!summary)
        {
            foreach (var site in siteIds)
            {
                for (var slot = 0; slot < alerts.Count; slot++)
                {
                    dispatches.ForSite(site, slot)
                        ?.WithSubject(NotificationDispatchSubjectType.ChemicalPlacement, alerts[slot].PlacementId);
                }
            }
        }

        return dispatches;
    }

    /// <summary>
    /// Puts each site's pushed title and body (in the site's language) on its dispatches: slot i holds
    /// <paramref name="contentsBySite"/>[site][i], the content its devices' FCM messages are built from.
    /// </summary>
    internal static void DescribeSendLog(
        NotificationDispatchSet dispatches, IReadOnlyDictionary<int, IReadOnlyList<ChemicalPushContent>> contentsBySite)
    {
        foreach (var (site, contents) in contentsBySite)
        {
            for (var slot = 0; slot < contents.Count; slot++)
            {
                dispatches.ForSite(site, slot)?.WithText(contents[slot].Title, contents[slot].Body);
            }
        }
    }

    /// <summary>
    /// Each recipient site's push contents, in its language; null when there is no recipient site. With
    /// <paramref name="forSend"/> the contents are pushed, so a failure throws as the send always did.
    /// Without (no device at all) they are for the send log only: any failure gives null (the dispatches
    /// keep their subject, Title/Body stay null), never failing the property.
    /// </summary>
    private async Task<Dictionary<int, IReadOnlyList<ChemicalPushContent>>> ComposeBySiteAsync(
        int propertyId, string propertyName, IReadOnlyList<ChemicalDueAlert> alerts, List<int> siteIds,
        string customerNo, bool forSend)
    {
        if (siteIds.Count == 0)
        {
            return null;
        }

        try
        {
            var languages = await sdkDirectory.LanguageCodesAsync(siteIds);
            return siteIds.ToDictionary(site => site, site => ChemicalPushMessages.Compose(
                propertyId, propertyName, alerts, languages.GetValueOrDefault(site), customerNo));
        }
        catch (Exception e) when (!forSend)
        {
            Console.WriteLine($"warn: ChemicalAlertJob property {propertyId} - send-log text not composed ({e.GetType().Name})");
            return null;
        }
    }

    private async Task SendForPropertyAsync(
        BackendConfigurationPnDbContext db, string serviceAccountJson, string customerNo, int propertyId,
        IReadOnlyList<ChemicalDueAlert> alerts, DateTime utcNow, RunTally run)
    {
        var propertyName = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.Name).SingleAsync();
        var siteIds = await SelectRecipientSiteIds(db.ChemicalWorkerPermissions, db.PropertyWorkers, propertyId).ToListAsync();
        List<DeviceToken> tokens = siteIds.Count == 0 ? [] : await SelectRecipientTokens(db.DeviceTokens, siteIds).ToListAsync();
        var dispatches = SendLogDispatches(propertyId, alerts, siteIds, tokens);
        run.Dispatches.Add(dispatches);

        // Each recipient site's contents, in its language, go to its devices and onto its dispatches.
        var contentsBySite = await ComposeBySiteAsync(
            propertyId, propertyName, alerts, siteIds, customerNo, forSend: tokens.Count > 0);
        if (contentsBySite != null)
        {
            DescribeSendLog(dispatches, contentsBySite);
        }

        if (tokens.Count > 0)
        {
            var sends = tokens
                .SelectMany(token => contentsBySite[token.SdkSiteId]
                    .Select((content, slot) =>
                        (Token: token, Slot: slot, Message: ChemicalPushMessages.ToFcmMessage(content, token.FcmToken))))
                .ToList();
            // A whole-send failure leaves every message unanswered in the send log.
            var outcomes = await dispatches.CallAsync(
                () => pushSender.SendAsync(serviceAccountJson, sends.Select(s => s.Message).ToList()),
                sends.Select(s => (s.Token, s.Slot)));

            var delivered = 0;
            var transientFailures = 0;
            var suspects = 0;
            var deadTokens = new HashSet<DeviceToken>();
            for (var i = 0; i < outcomes.Count; i++)
            {
                if (outcomes[i] == ChemicalPushOutcome.Delivered)
                {
                    dispatches.Accepted(sends[i].Token, sends[i].Slot);
                }
                else
                {
                    dispatches.Failed(sends[i].Token, SendLogErrorCode(outcomes[i]), sends[i].Slot);
                }

                switch (outcomes[i])
                {
                    case ChemicalPushOutcome.Delivered:
                        delivered++;
                        run.DeliveredTokenIds.Add(sends[i].Token.Id);
                        break;
                    case ChemicalPushOutcome.Transient:
                        transientFailures++;
                        break;
                    case ChemicalPushOutcome.DeadToken:
                        deadTokens.Add(sends[i].Token);
                        break;
                    case ChemicalPushOutcome.SenderIdMismatch:
                    case ChemicalPushOutcome.InvalidArgument:
                        // A wrong credential or a bad payload looks exactly like this
                        // for every token. Pruning waits for run-wide proof (a delivery).
                        suspects++;
                        run.SuspectTokenIds.Add(sends[i].Token.Id);
                        break;
                }
            }

            run.Delivered += delivered;
            foreach (var token in deadTokens)
            {
                Console.WriteLine($"info: ChemicalAlertJob - soft-deleting dead device token {token.Id} (site {token.SdkSiteId})");
                await token.Delete(db);
                dispatches.Pruned(token);
            }

            if (delivered == 0 && (transientFailures > 0 || suspects > 0))
            {
                // Nobody got it: leave the alerts unlogged so the next run retries.
                // (With at least one delivery the alerts ARE logged: a device that failed
                // transiently misses this push, but the delivered ones are never re-pushed,
                // and the in-app list and the digest still show the alert.)
                if (suspects > 0)
                {
                    run.SuspectProperties.Add(propertyId);
                }

                var undelivered = $"ChemicalAlertJob - nothing delivered for property {propertyId} " +
                                  $"({transientFailures} transient, {suspects} credential/payload failure(s)); " +
                                  "nothing logged, retrying on the next run";
                Console.WriteLine($"warn: {undelivered}");
                SentrySdk.CaptureMessage(undelivered, scope =>
                {
                    scope.SetFingerprint(["chemical-alert-undelivered"]);
                    scope.SetExtra("propertyId", propertyId);
                }, SentryLevel.Warning);
                return;
            }

            if (transientFailures > 0)
            {
                var message = $"ChemicalAlertJob - {transientFailures} of {outcomes.Count} message(s) failed transiently " +
                              $"for property {propertyId}; other devices were reached, so the alerts are logged.";
                Console.WriteLine($"warn: {message}");
                SentrySdk.CaptureMessage(message, scope => scope.SetFingerprint(["chemical-alert-transient"]), SentryLevel.Warning);
            }
        }

        await LogAsync(db, alerts, utcNow);
    }

    /// <summary>
    /// Soft-deletes the SenderIdMismatch / InvalidArgument tokens, but only when the run
    /// delivered at least one push: that proves the credential and the payload are good, so
    /// these tokens are the bad ones. With no delivery anywhere the cause is more likely
    /// systemic (wrong service-account JSON, malformed payload): prune nothing and raise ONE
    /// Sentry event for the run.
    /// </summary>
    private static async Task PruneSuspectTokensAsync(BackendConfigurationPnDbContext db, RunTally run)
    {
        if (run.SuspectTokenIds.Count == 0)
        {
            return;
        }

        if (run.Delivered == 0)
        {
            var fault = "ChemicalAlertJob - no push was delivered this run and some failed with SenderIdMismatch " +
                        $"or InvalidArgument: check {ServiceAccountJsonKey} and the payload. No tokens were pruned.";
            Console.WriteLine($"fail: {fault}");
            SentrySdk.CaptureMessage(fault, scope =>
            {
                scope.SetFingerprint(["chemical-alert-systemic"]);
                scope.SetExtra("properties", string.Join(", ", run.SuspectProperties));
            }, SentryLevel.Error);
            return;
        }

        // A token that delivered any push works; one alert-specific payload fault must not prune it.
        var ids = run.SuspectTokenIds.Except(run.DeliveredTokenIds).ToList();
        var rows = await db.DeviceTokens.Where(x => ids.Contains(x.Id)).ToListAsync();
        foreach (var token in rows)
        {
            Console.WriteLine($"info: ChemicalAlertJob - soft-deleting rejected device token {token.Id} (site {token.SdkSiteId})");
            await token.Delete(db);
            foreach (var dispatches in run.Dispatches)
            {
                dispatches.Pruned(token);
            }
        }
    }

    /// <summary>Writes the Push logs and, for status alerts, the new ObservedStatus — atomically.</summary>
    private static async Task LogAsync(BackendConfigurationPnDbContext db, IReadOnlyList<ChemicalDueAlert> alerts, DateTime utcNow)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            // Detach anything a failed earlier attempt left pending (execution-strategy retry).
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync();
            foreach (var alert in alerts)
            {
                await new ChemicalAlertLog
                {
                    PlacementId = alert.PlacementId,
                    Threshold = alert.Threshold,
                    DeadlineKind = alert.DeadlineKind,
                    Status = alert.Status,
                    Channel = ChemicalAlertChannelEnum.Push,
                    SentAt = utcNow,
                    CreatedByUserId = 0,
                    UpdatedByUserId = 0,
                }.Create(db);
            }

            var newStatuses = alerts
                .Where(a => a.Threshold == ChemicalAlertThresholdEnum.StatusChanged)
                .ToDictionary(a => a.PlacementId, a => a.Status);
            await StoreObservedStatusAsync(db, newStatuses);
            await transaction.CommitAsync();
        });
    }

    private static async Task StoreObservedStatusAsync(BackendConfigurationPnDbContext db, IReadOnlyDictionary<int, int?> updates)
    {
        if (updates.Count == 0)
        {
            return;
        }

        var ids = updates.Keys.ToList();
        var rows = await db.ChemicalPlacements.Where(p => ids.Contains(p.Id)).ToListAsync();
        foreach (var row in rows)
        {
            row.ObservedStatus = updates[row.Id];
            await row.Update(db);
        }
    }

    private static Task<string> ReadValueAsync(BackendConfigurationPnDbContext db, string name) =>
        db.PluginConfigurationValues.AsNoTracking().Where(x => x.Name == name).Select(x => x.Value).FirstOrDefaultAsync();
}
