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
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System;
using System.Linq;
using System.Threading.Tasks;
using Castle.MicroKernel.Registration;
using Castle.Windsor;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using AdhocTimeZone = Microting.EformBackendConfigurationBase.Infrastructure.Helpers.AdhocTimeZone;
using NUnit.Framework;
using Property = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Installers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;

/// <summary>
/// End to end through <c>AdhocReminderJob.ExecuteInner</c> — what Core's hourly tick runs via <c>Execute</c>,
/// minus <c>Execute</c>'s catch-all, so a failure fails the test instead of reading as "nothing sent" —
/// against a real migrated MariaDB database, with a fake FCM sender capturing the messages and a fixed clock.
/// Each test starts with no adhoc tasks, assignments, property workers, device tokens or adhoc settings.
///
/// Dates: 2026-12-09 is a Wednesday, 2026-12-11 a Friday, 2026-12-12/13 the weekend, 2026-12-14 a Monday.
/// </summary>
[TestFixture]
public class AdhocReminderJobTests
{
    private const int AssignedSite = 101;
    private const int OtherSite = 202;

    private const string ProjectId = "adhoc-test";

    // Not a real key: the fake sender never parses it and the job only checks that it is non-empty.
    private static readonly string ServiceAccountJson = $"{{\"type\":\"service_account\",\"project_id\":\"{ProjectId}\"}}";

    private static readonly TimeZoneInfo Copenhagen = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    private static readonly BackendConfigurationDbContextHelper DbHelper = new(AdhocReminderJobDatabase.ConnectionString);

    private FakeAdhocReminderSender _sender;
    private FakeAdhocGroupMembers _groups;
    private AdhocTestClock _clock;
    private int _propertyId;

    [SetUp]
    public async Task ResetAsync()
    {
        _sender = new FakeAdhocReminderSender();
        _groups = new FakeAdhocGroupMembers();
        // The tenant zone defaults to Copenhagen; a server in UTC (the clock's local zone) must not matter.
        _clock = new AdhocTestClock(Copenhagen);

        // Test data only, in a private test database.
        await using var db = DbHelper.GetDbContext();
        await db.AdhocTaskGroupAssignmentVersions.ExecuteDeleteAsync();
        await db.AdhocTaskGroupAssignments.ExecuteDeleteAsync();
        await db.AdhocTaskAssignmentVersions.ExecuteDeleteAsync();
        await db.AdhocTaskAssignments.ExecuteDeleteAsync();
        await db.AdhocTaskVersions.ExecuteDeleteAsync();
        await db.AdhocTasks.ExecuteDeleteAsync();
        await db.PropertyWorkerVersions.ExecuteDeleteAsync();
        await db.PropertyWorkers.ExecuteDeleteAsync();
        await db.DeviceTokenVersions.ExecuteDeleteAsync();
        await db.DeviceTokens.ExecuteDeleteAsync();
        await db.PluginConfigurationValues
            .Where(x => x.Name == AdhocReminderJob.FeatureFlagKey
                        || x.Name == AdhocReminderJob.ServiceAccountJsonKey
                        || x.Name == AdhocTimeZone.SettingName
                        || x.Name == AdhocReminderJob.AccessEnforcedKey)
            .ExecuteDeleteAsync();

        var property = new Property { Name = "Example Farm A/S", Address = "Eksempelvej 1" };
        await property.Create(db);
        _propertyId = property.Id;
        // Recipients are kept to the property's workers (J6): the assigned site works there.
        await PropertyWorkerAsync(AssignedSite);

        await SetSettingAsync(AdhocReminderJob.FeatureFlagKey, "true");
        await SetSettingAsync(AdhocReminderJob.ServiceAccountJsonKey, ServiceAccountJson);
    }

    // ---------------------------------------------------------------- visible-from

    [Test]
    public async Task VisibleFromReminder_FiresOnceAtItsTime_WithTheAdhocMessageShape()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Title = "Rens foderautomat";
            x.VisibleFrom = new DateTime(2026, 12, 9);
            x.VisibleReminder = true;
            x.VisibleReminderTimeMinutes = 8 * 60;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 7, 59, 0));
        Assert.That(_sender.Sent, Is.Empty, "before the reminder time nothing is due");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
        var message = _sender.Sent.Single();
        Assert.Multiple(() =>
        {
            Assert.That(_sender.SentTokens(), Is.EqualTo(new[] { "phone-1" }));
            Assert.That(message.Notification.Title, Is.EqualTo("Rens foderautomat"));
            Assert.That(message.Notification.Body, Is.EqualTo("Påmindelse: Opgaven er synlig fra 09-12-2026"));
            Assert.That(message.Data["taskId"], Is.EqualTo(task.Id.ToString()));
            Assert.That(message.Android.Priority, Is.EqualTo(Priority.High));
            Assert.That(message.Android.Notification.ChannelId, Is.EqualTo("high_importance_channel"));
            Assert.That(_sender.Prepared, Is.EqualTo(new[] { ServiceAccountJson }),
                "the credential is applied only on a tick that has something due");
        });

        var stored = await ReloadAsync(task.Id);
        Assert.That(stored.LastVisibleReminderSentAt, Is.EqualTo(new DateTime(2026, 12, 9, 8, 0, 0)));
        Assert.That(stored.LastDeadlineReminderSentAt, Is.Null);

        await RunAtAsync(new DateTime(2026, 12, 9, 9, 0, 0));
        await RunAtAsync(new DateTime(2026, 12, 10, 8, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1), "a visible-from reminder is one-shot");
    }

    [Test]
    public async Task EmptyTitle_IsSentAsOpgave()
    {
        await AssignedTaskWithTokenAsync(x =>
        {
            MakeDueVisible(x);
            x.Title = "";
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent.Single().Notification.Title, Is.EqualTo("Opgave"));
    }

    // ---------------------------------------------------------------- deadline

    [Test]
    public async Task DeadlineReminder_FiresOnce_IncludingALateCatchUp()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Title = "Bestil foder";
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
            x.DeadlineReminderTimeMinutes = 10 * 60;
        });

        // The service was down on the deadline day: the fixed instant still catches up the next day.
        await RunAtAsync(new DateTime(2026, 12, 10, 7, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
        Assert.That(_sender.Sent.Single().Notification.Body, Is.EqualTo("Påmindelse: Opgaven har deadline 09-12-2026"));

        var stored = await ReloadAsync(task.Id);
        Assert.That(stored.LastDeadlineReminderSentAt, Is.EqualTo(new DateTime(2026, 12, 10, 7, 0, 0)));
        Assert.That(stored.LastVisibleReminderSentAt, Is.Null);

        await RunAtAsync(new DateTime(2026, 12, 10, 8, 0, 0));
        await RunAtAsync(new DateTime(2026, 12, 11, 10, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1), "Repeat = 0 is one-shot");
    }

    [Test]
    public async Task VisibleAndDeadlineReminderDueInOneTick_SendTwoMessages_AndWriteBothMarkers()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.VisibleFrom = new DateTime(2026, 12, 9);
            x.VisibleReminder = true;
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent.Select(x => x.Notification.Body), Is.EquivalentTo(new[]
        {
            "Påmindelse: Opgaven er synlig fra 09-12-2026",
            "Påmindelse: Opgaven har deadline 09-12-2026"
        }));
        var stored = await ReloadAsync(task.Id);
        Assert.That(stored.LastVisibleReminderSentAt, Is.Not.Null);
        Assert.That(stored.LastDeadlineReminderSentAt, Is.Not.Null);
    }

    // ---------------------------------------------------------------- weekday repeat

    [Test]
    public async Task WeekdayRepeat_FiresOnTheDeadlineAndEveryWeekdayAfter_NotOnTheWeekend()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 11); // Friday
            x.DeadlineReminder = true;
            x.DeadlineReminderRepeat = 1;
            x.DeadlineReminderTimeMinutes = 8 * 60;
        });

        var expected = 0;
        async Task TickAsync(DateTime at, bool fires)
        {
            await RunAtAsync(at);
            if (fires)
            {
                expected++;
            }

            Assert.That(_sender.Sent, Has.Count.EqualTo(expected), $"after the tick at {at:ddd yyyy-MM-dd HH:mm}");
        }

        await TickAsync(new DateTime(2026, 12, 11, 8, 0, 0), fires: true);   // Fri, the deadline day
        await TickAsync(new DateTime(2026, 12, 11, 9, 0, 0), fires: false);  // Fri, same slot
        await TickAsync(new DateTime(2026, 12, 12, 8, 0, 0), fires: false);  // Sat
        await TickAsync(new DateTime(2026, 12, 13, 12, 0, 0), fires: false); // Sun
        await TickAsync(new DateTime(2026, 12, 14, 7, 0, 0), fires: false);  // Mon, before the slot
        await TickAsync(new DateTime(2026, 12, 14, 8, 0, 0), fires: true);   // Mon
        await TickAsync(new DateTime(2026, 12, 14, 9, 0, 0), fires: false);  // Mon, same slot
        await TickAsync(new DateTime(2026, 12, 15, 8, 0, 0), fires: true);   // Tue

        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2026, 12, 15, 8, 0, 0)));
    }

    [Test]
    public async Task WeekdayRepeat_WithNoTokens_MarksTodaysSlotDone_OneShotDoesNot()
    {
        var repeat = await TaskAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
            x.DeadlineReminderRepeat = 1;
        });
        var oneShot = await TaskAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
        });
        await AssignAsync(repeat, AssignedSite);
        await AssignAsync(oneShot, AssignedSite);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(repeat.Id)).LastDeadlineReminderSentAt, Is.Not.Null,
            "weekday repeat self-heals tomorrow, so today's slot is marked done");
        Assert.That((await ReloadAsync(oneShot.Id)).LastDeadlineReminderSentAt, Is.Null,
            "a one-shot reminder keeps retrying hourly until a token exists");

        await TokenAsync(AssignedSite, "phone-late");
        await RunAtAsync(new DateTime(2026, 12, 9, 9, 0, 0));
        Assert.That(_sender.Sent.Select(x => x.Data["taskId"]), Is.EqualTo(new[] { oneShot.Id.ToString() }));
    }

    // ---------------------------------------------------------------- idempotency markers

    [Test]
    public async Task Marker_StopsAResendOnTheNextRun_ButATransientFailureRetries()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
        });

        _sender.Outcome = _ => new AdhocSendOutcome(false, MessagingErrorCode.Unavailable);
        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt, Is.Null,
            "a transient failure leaves the marker unset");

        _sender.Outcome = _ => new AdhocSendOutcome(true, null);
        await RunAtAsync(new DateTime(2026, 12, 9, 9, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(2), "the next run retries");
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2026, 12, 9, 9, 0, 0)));

        await RunAtAsync(new DateTime(2026, 12, 9, 10, 0, 0));
        Assert.That(_sender.Sent, Has.Count.EqualTo(2), "the written marker stops a resend");
    }

    [Test]
    public async Task MarkerAlreadyWritten_BeforeTheFirstRun_SendsNothing()
    {
        await AssignedTaskWithTokenAsync(x =>
        {
            MakeDueVisible(x);
            x.LastVisibleReminderSentAt = new DateTime(2026, 12, 9, 8, 0, 0);
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 12, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
    }

    // ---------------------------------------------------------------- task state

    [Test]
    public async Task CompletedArchivedAndDeletedTasks_SendNothing()
    {
        var completed = await DueTaskAsync(x => x.Completed = true);
        var archived = await DueTaskAsync(x => x.Archived = true);
        var deleted = await DueTaskAsync(_ => { });
        await using (var db = DbHelper.GetDbContext())
        {
            await (await db.AdhocTasks.SingleAsync(x => x.Id == deleted.Id)).Delete(db);
        }

        var live = await DueTaskAsync(_ => { });
        foreach (var task in new[] { completed, archived, deleted, live })
        {
            await AssignAsync(task, AssignedSite);
        }

        await TokenAsync(AssignedSite, "phone-1");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent.Select(x => x.Data["taskId"]), Is.EqualTo(new[] { live.Id.ToString() }),
            "only the live task is reminded; the run itself did happen");
    }

    [Test]
    public async Task RemovedAssignment_IsNotARecipient()
    {
        var task = await DueTaskAsync(_ => { });
        var assignment = await AssignAsync(task, AssignedSite);
        await using (var db = DbHelper.GetDbContext())
        {
            await (await db.AdhocTaskAssignments.SingleAsync(x => x.Id == assignment.Id)).Delete(db);
        }

        await TokenAsync(AssignedSite, "phone-1");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
    }

    // ---------------------------------------------------------------- recipients and tokens

    [Test]
    public async Task OnlyLiveAdhocAppTokens_OfTheAssignedSite_AreTargeted()
    {
        var task = await DueTaskAsync(_ => { });
        await AssignAsync(task, AssignedSite);

        await TokenAsync(AssignedSite, "adhoc-phone");
        await TokenAsync(AssignedSite, "adhoc-tablet");
        await TokenAsync(AssignedSite, "eform-phone", appId: "eform");
        await TokenAsync(AssignedSite, "time-phone", appId: "time");
        await TokenAsync(AssignedSite, "adhoc-removed", removed: true);
        await TokenAsync(AssignedSite, null); // report-only install, no FCM token
        await TokenAsync(OtherSite, "adhoc-other-site");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.SentTokens(), Is.EquivalentTo(new[] { "adhoc-phone", "adhoc-tablet" }));
    }

    [Test]
    public async Task ExecutionRuleEveryone_TargetsTheLivePropertyWorkers_NotTheAssignees()
    {
        var task = await DueTaskAsync(x => x.ExecutionRule = 1);
        await AssignAsync(task, OtherSite);
        await PropertyWorkerAsync(303, removed: true);

        await TokenAsync(AssignedSite, "worker-phone");
        await TokenAsync(303, "removed-worker-phone");
        await TokenAsync(OtherSite, "assignee-phone");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.SentTokens(), Is.EqualTo(new[] { "worker-phone" }));
    }

    [Test]
    public async Task GroupAssignedTask_RemindsTheGroupMembers()
    {
        const int team = 77;
        var task = await DueTaskAsync(_ => { });
        await PropertyWorkerAsync(OtherSite);
        _groups.MembersByTag[team] = [OtherSite, 404];
        await using (var db = DbHelper.GetDbContext())
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = task.Id, WorkerTagId = team }.Create(db);
        }

        await TokenAsync(OtherSite, "member-phone");
        await TokenAsync(404, "member-elsewhere-phone");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.SentTokens(), Is.EqualTo(new[] { "member-phone" }),
            "only the group's members on the task's property");
    }

    [Test]
    public async Task EnforcedOn_SkipsTaskManagementDisabledWorkers_EnforcedOff_DoesNot()
    {
        var task = await DueTaskAsync(x => x.ExecutionRule = 1);
        await PropertyWorkerAsync(OtherSite, taskManagementEnabled: false);
        await TokenAsync(AssignedSite, "enabled-phone");
        await TokenAsync(OtherSite, "disabled-phone");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.SentTokens(), Is.EquivalentTo(new[] { "enabled-phone", "disabled-phone" }),
            "enforcement off: today's behaviour");

        _sender.Sent.Clear();
        await SetSettingAsync(AdhocReminderJob.AccessEnforcedKey, "true");
        await using (var db = DbHelper.GetDbContext())
        {
            await db.AdhocTasks.Where(x => x.Id == task.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastVisibleReminderSentAt, (DateTime?)null));
        }

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.SentTokens(), Is.EqualTo(new[] { "enabled-phone" }));
    }

    [Test]
    public async Task ExplicitSiteNoLongerOnProperty_IsNotReminded()
    {
        var task = await DueTaskAsync(_ => { });
        await AssignAsync(task, OtherSite);
        await PropertyWorkerAsync(OtherSite, removed: true);
        await TokenAsync(OtherSite, "gone-phone");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
    }

    // ---------------------------------------------------------------- stale one-shots

    [Test]
    public async Task OneShotDeadlineReminder_ThreeDaysOverdue_IsNotSent_AndNothingIsMarked()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.DeadlineDate = new DateOnly(2026, 12, 9);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 12, 9, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt, Is.Null);
    }

    [Test]
    public async Task OneShotDeadlineReminder_TwoHoursOverdue_IsSentOnce()
    {
        await AssignedTaskWithTokenAsync(x =>
        {
            x.DeadlineDate = new DateOnly(2026, 12, 9);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 10, 0, 0));
        await RunAtAsync(new DateTime(2026, 12, 9, 11, 0, 0));

        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task VisibleFromReminder_ThreeDaysOld_IsNotSent()
    {
        await AssignedTaskWithTokenAsync(MakeDueVisible);

        await RunAtAsync(new DateTime(2026, 12, 12, 9, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
    }

    [Test]
    public async Task WeekdayRepeatReminder_ThreeDaysAfterTheDeadline_StillFiresToday()
    {
        // 2026-12-09 is a Wednesday; Saturday 12-12 is skipped, Monday 12-14 fires its own slot.
        await AssignedTaskWithTokenAsync(x =>
        {
            x.DeadlineDate = new DateOnly(2026, 12, 9);
            x.DeadlineReminder = true;
            x.DeadlineReminderRepeat = 1;
        });

        await RunAtAsync(new DateTime(2026, 12, 14, 9, 0, 0));

        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
    }

    // ---------------------------------------------------------------- gates

    [Test]
    public async Task FeatureFlagFalse_SendsNothing()
    {
        await RemoveSettingAsync(AdhocReminderJob.FeatureFlagKey);
        await SetSettingAsync(AdhocReminderJob.FeatureFlagKey, "false");

        var task = await AssignedTaskWithTokenAsync(MakeDueVisible);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That(_sender.Prepared, Is.Empty, "the credential is not even applied");
        Assert.That((await ReloadAsync(task.Id)).LastVisibleReminderSentAt, Is.Null);
    }

    [TestCase(null)]
    [TestCase("not-a-bool")]
    public async Task FeatureFlagMissingOrUnparsable_StillReminds(string flag)
    {
        await RemoveSettingAsync(AdhocReminderJob.FeatureFlagKey);

        if (flag != null)
        {
            await SetSettingAsync(AdhocReminderJob.FeatureFlagKey, flag);
        }

        await AssignedTaskWithTokenAsync(MakeDueVisible);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task MissingCredential_SendsNothing_AndWritesNoMarker()
    {
        await RemoveSettingAsync(AdhocReminderJob.ServiceAccountJsonKey);

        var task = await AssignedTaskWithTokenAsync(MakeDueVisible);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That(_sender.Prepared, Is.Empty);
        Assert.That((await ReloadAsync(task.Id)).LastVisibleReminderSentAt, Is.Null);
    }

    // ---------------------------------------------------------------- status

    [TestCase(AdhocTaskStatus.ToDistribute)]
    [TestCase(AdhocTaskStatus.Done)]
    [TestCase(AdhocTaskStatus.Archived)]
    public async Task ToDistributeDoneArchivedTasks_SendNothing(AdhocTaskStatus status)
    {
        // The booleans are left false on purpose: Status alone decides.
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            MakeDueVisible(x);
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
            x.Status = status;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        var stored = await ReloadAsync(task.Id);
        Assert.That(stored.LastVisibleReminderSentAt, Is.Null);
        Assert.That(stored.LastDeadlineReminderSentAt, Is.Null);
    }

    [Test]
    public async Task InProgressTask_IsReminded()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            MakeDueVisible(x);
            x.Status = AdhocTaskStatus.InProgress;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent.Select(x => x.Data["taskId"]), Is.EqualTo(new[] { task.Id.ToString() }));
    }

    // ---------------------------------------------------------------- marker writes

    [Test]
    public async Task MarkerWrite_DoesNotBumpVersionOrUpdatedAt()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            MakeDueVisible(x);
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
        });
        var before = await ReloadAsync(task.Id);
        var versionRowsBefore = await VersionRowCountAsync(task.Id);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));

        Assert.That(_sender.Sent, Has.Count.EqualTo(2));
        var after = await ReloadAsync(task.Id);
        Assert.Multiple(async () =>
        {
            Assert.That(after.LastVisibleReminderSentAt, Is.EqualTo(new DateTime(2026, 12, 9, 8, 0, 0)));
            Assert.That(after.LastDeadlineReminderSentAt, Is.EqualTo(new DateTime(2026, 12, 9, 8, 0, 0)));
            Assert.That(after.Version, Is.EqualTo(before.Version));
            Assert.That(after.UpdatedAt, Is.EqualTo(before.UpdatedAt));
            Assert.That(await VersionRowCountAsync(task.Id), Is.EqualTo(versionRowsBefore));
        });
    }

    // ---------------------------------------------------------------- tenant time zone

    /// <summary>
    /// Replaces the pinned "server-local wall clock" behaviour: reminder times are tenant-local wall clock in
    /// the zone from <c>BackendConfigurationSettings:AdhocTimeZone</c> (default Europe/Copenhagen), whatever the
    /// server's own zone. The marker holds that tenant-local wall clock, the unit the evaluator compares in.
    /// </summary>
    [Test]
    public async Task NoZoneSetting_FiresAt0800Copenhagen_OnAUtcServer_MarkerStoredAsTenantLocal()
    {
        _clock = new AdhocTestClock(TimeZoneInfo.Utc);
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
            x.DeadlineReminderTimeMinutes = 8 * 60;
        });

        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 6, 59, 0, TimeSpan.Zero)); // 07:59 in Copenhagen
        Assert.That(_sender.Sent, Is.Empty);

        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.Zero)); // 08:00 in Copenhagen
        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2026, 12, 9, 8, 0, 0)), "the marker holds the Copenhagen wall clock");
    }

    [Test]
    public async Task TenantZoneLondon_FiresAt0800London()
    {
        await SetSettingAsync(AdhocTimeZone.SettingName, "Europe/London");
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 9);
            x.DeadlineReminder = true;
            x.DeadlineReminderTimeMinutes = 8 * 60;
        });

        // The server's own zone is Copenhagen (the fixture clock): 08:00 there is only 07:00 in London.
        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.Zero));
        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 7, 59, 0, TimeSpan.Zero));
        Assert.That(_sender.Sent, Is.Empty);

        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero)); // 08:00 in London
        Assert.That(_sender.Sent, Has.Count.EqualTo(1));
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2026, 12, 9, 8, 0, 0)));
    }

    [Test]
    public async Task DeadlineDateWithoutLegacyDeadline_IsUsed()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.DeadlineDate = new DateOnly(2026, 12, 9);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 7, 59, 0));
        Assert.That(_sender.Sent, Is.Empty);

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.Sent.Single().Notification.Body, Is.EqualTo("Påmindelse: Opgaven har deadline 09-12-2026"));
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt, Is.Not.Null);
    }

    [Test]
    public async Task DeadlineDate_WinsOverTheLegacyDeadline()
    {
        await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 1);
            x.DeadlineDate = new DateOnly(2026, 12, 10);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.Sent, Is.Empty, "the stale legacy date is not used");

        await RunAtAsync(new DateTime(2026, 12, 10, 8, 0, 0));
        Assert.That(_sender.Sent.Single().Notification.Body, Is.EqualTo("Påmindelse: Opgaven har deadline 10-12-2026"));
    }

    [Test]
    public async Task LegacyUtcDeadline_IsReadAsItsTenantLocalDate()
    {
        // An app-written deadline: local midnight of 2026-12-09 in Copenhagen, stored as UTC.
        await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 8, 23, 0, 0);
            x.DeadlineReminder = true;
        });

        await RunAtAsync(new DateTime(2026, 12, 8, 23, 30, 0));
        Assert.That(_sender.Sent, Is.Empty, "not the UTC date 2026-12-08");

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        Assert.That(_sender.Sent.Single().Notification.Body, Is.EqualTo("Påmindelse: Opgaven har deadline 09-12-2026"));
    }

    // ---------------------------------------------------------------- rollout: markers written by the old code

    /// <summary>
    /// The old code read an app-written deadline (Copenhagen midnight as UTC) as its UTC date, the day before,
    /// and wrote the marker then. The tenant-local date is a day later, but that one-shot reminder was sent.
    /// </summary>
    [Test]
    public async Task OneShotSentByTheOldCodeOnTheUtcDate_IsNotResent()
    {
        var task = await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 8, 23, 0, 0); // Copenhagen midnight of 2026-12-09
            x.DeadlineReminder = true;
            x.LastDeadlineReminderSentAt = new DateTime(2026, 12, 8, 8, 5, 0); // old code: 08:00 on 2026-12-08
        });

        await RunAtAsync(new DateTime(2026, 12, 9, 8, 0, 0));
        await RunAtAsync(new DateTime(2026, 12, 10, 8, 0, 0));
        await RunAtAsync(new DateTime(2027, 3, 1, 8, 0, 0));

        Assert.That(_sender.Sent, Is.Empty);
        Assert.That((await ReloadAsync(task.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2026, 12, 8, 8, 5, 0)), "the old marker is left as it was");
    }

    [Test]
    public async Task OneShotWithAUtcLegacyDeadline_NeverReminded_FiresOnceAt0800OnTheTenantDate()
    {
        await AssignedTaskWithTokenAsync(x =>
        {
            x.Deadline = new DateTime(2026, 12, 8, 23, 0, 0); // Copenhagen midnight of 2026-12-09
            x.DeadlineReminder = true;
        });

        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 6, 59, 0, TimeSpan.Zero)); // 07:59 Copenhagen
        Assert.That(_sender.Sent, Is.Empty);

        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.Zero)); // 08:00 Copenhagen
        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero));
        await RunAtUtcAsync(new DateTimeOffset(2026, 12, 10, 7, 0, 0, TimeSpan.Zero));
        Assert.That(_sender.Sent.Select(x => x.Notification.Body),
            Is.EqualTo(new[] { "Påmindelse: Opgaven har deadline 09-12-2026" }));
    }

    [Test]
    public async Task SummerTime_UtcLegacyDeadline_OldMarkerHolds_NewTaskFiresAt0800Copenhagen()
    {
        // 2027-06-15 00:00 in Copenhagen (UTC+2) is 2027-06-14 22:00Z.
        var sentByOldCode = await TaskAsync(x =>
        {
            x.Deadline = new DateTime(2027, 6, 14, 22, 0, 0);
            x.DeadlineReminder = true;
            x.LastDeadlineReminderSentAt = new DateTime(2027, 6, 14, 8, 0, 0);
        });
        var neverReminded = await TaskAsync(x =>
        {
            x.Deadline = new DateTime(2027, 6, 14, 22, 0, 0);
            x.DeadlineReminder = true;
        });
        await AssignAsync(sentByOldCode, AssignedSite);
        await AssignAsync(neverReminded, AssignedSite);
        await TokenAsync(AssignedSite, "phone-1");

        await RunAtUtcAsync(new DateTimeOffset(2027, 6, 15, 5, 59, 0, TimeSpan.Zero)); // 07:59 Copenhagen
        Assert.That(_sender.Sent, Is.Empty);

        await RunAtUtcAsync(new DateTimeOffset(2027, 6, 15, 6, 0, 0, TimeSpan.Zero)); // 08:00 Copenhagen
        await RunAtUtcAsync(new DateTimeOffset(2027, 6, 16, 6, 0, 0, TimeSpan.Zero));
        Assert.That(_sender.Sent.Select(x => x.Data["taskId"]), Is.EqualTo(new[] { neverReminded.Id.ToString() }));
        Assert.That(_sender.Sent.Single().Notification.Body, Is.EqualTo("Påmindelse: Opgaven har deadline 15-06-2027"));
        Assert.That((await ReloadAsync(neverReminded.Id)).LastDeadlineReminderSentAt,
            Is.EqualTo(new DateTime(2027, 6, 15, 8, 0, 0)));
    }

    // ---------------------------------------------------------------- wiring

    /// <summary>Core.cs resolves the job from Windsor on every hourly tick; the seam must resolve the same way
    /// (sender registered next to the job in Core.cs, TimeProvider by ChemicalJobsInstaller).</summary>
    [Test]
    public void Container_ResolvesTheJob_WithTheFirebaseSenderAndTheSystemClock()
    {
        using var container = new WindsorContainer();
        container.Register(
            Component.For<BackendConfigurationDbContextHelper>().Instance(new BackendConfigurationDbContextHelper("Server=unused")),
            Component.For<ChemicalDbContextHelper>().Instance(new ChemicalDbContextHelper("Server=unused")),
            Component.For<IAdhocReminderSender>().ImplementedBy<FirebaseAdhocReminderSender>(),
            Component.For<IAdhocGroupMembers>().Instance(new FakeAdhocGroupMembers()),
            Component.For<AdhocReminderJob>());
        container.Install(new ChemicalJobsInstaller(
            () => throw new InvalidOperationException("not opened while resolving"),
            () => throw new InvalidOperationException("not read while resolving")));

        Assert.That(container.Resolve<AdhocReminderJob>(), Is.Not.Null);
        Assert.That(container.Resolve<IAdhocReminderSender>(), Is.InstanceOf<FirebaseAdhocReminderSender>());
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>One hourly tick at this wall-clock time in the clock's local zone.</summary>
    private Task RunAtAsync(DateTime localNow)
    {
        _clock.LocalNow = localNow;
        return new AdhocReminderJob(DbHelper, _sender, _clock, _groups).ExecuteInner();
    }

    /// <summary>One hourly tick at this UTC instant.</summary>
    private Task RunAtUtcAsync(DateTimeOffset utcNow)
    {
        _clock.UtcNow = utcNow;
        return new AdhocReminderJob(DbHelper, _sender, _clock, _groups).ExecuteInner();
    }

    private static async Task SetSettingAsync(string name, string value)
    {
        await using var db = DbHelper.GetDbContext();
        db.PluginConfigurationValues.Add(new PluginConfigurationValue { Name = name, Value = value });
        await db.SaveChangesAsync();
    }

    private static async Task RemoveSettingAsync(string name)
    {
        await using var db = DbHelper.GetDbContext();
        await db.PluginConfigurationValues.Where(x => x.Name == name).ExecuteDeleteAsync();
    }

    private async Task<AdhocTaskEntity> TaskAsync(Action<AdhocTaskEntity> configure)
    {
        var task = new AdhocTaskEntity { Title = "Opgave i stalden", PropertyId = _propertyId };
        configure(task);
        await using var db = DbHelper.GetDbContext();
        await task.Create(db);
        return task;
    }

    /// <summary>Makes a visible-from reminder due at 2026-12-09 08:00 (the default reminder time).</summary>
    private static void MakeDueVisible(AdhocTaskEntity task)
    {
        task.VisibleFrom = new DateTime(2026, 12, 9);
        task.VisibleReminder = true;
    }

    /// <summary>A visible-from reminder due at 2026-12-09 08:00, with <paramref name="configure"/> applied after.</summary>
    private Task<AdhocTaskEntity> DueTaskAsync(Action<AdhocTaskEntity> configure) => TaskAsync(x =>
    {
        MakeDueVisible(x);
        configure(x);
    });

    /// <summary>A task assigned to <see cref="AssignedSite"/>, which has one live adhoc token "phone-1".</summary>
    private async Task<AdhocTaskEntity> AssignedTaskWithTokenAsync(Action<AdhocTaskEntity> configure)
    {
        var task = await TaskAsync(configure);
        await AssignAsync(task, AssignedSite);
        await TokenAsync(AssignedSite, "phone-1");
        return task;
    }

    private static async Task<AdhocTaskAssignment> AssignAsync(AdhocTaskEntity task, int sdkSiteId)
    {
        await using var db = DbHelper.GetDbContext();
        var assignment = new AdhocTaskAssignment { AdhocTaskId = task.Id, WorkerId = sdkSiteId };
        await assignment.Create(db);
        return assignment;
    }

    private async Task PropertyWorkerAsync(int sdkSiteId, bool removed = false, bool? taskManagementEnabled = null)
    {
        await using var db = DbHelper.GetDbContext();
        var worker = new PropertyWorker
        {
            PropertyId = _propertyId, WorkerId = sdkSiteId, TaskManagementEnabled = taskManagementEnabled
        };
        await worker.Create(db);
        if (removed)
        {
            await worker.Delete(db);
        }
    }

    private static async Task TokenAsync(
        int sdkSiteId, string fcmToken, string appId = AdhocReminderJob.AdhocAppId, bool removed = false)
    {
        await using var db = DbHelper.GetDbContext();
        var token = new DeviceToken
        {
            AppId = appId, InstallationId = Guid.NewGuid().ToString("N"), FcmToken = fcmToken,
            SdkSiteId = sdkSiteId, Platform = "android"
        };
        await token.Create(db);
        if (removed)
        {
            await token.Delete(db);
        }
    }

    private static async Task<int> VersionRowCountAsync(int taskId)
    {
        await using var db = DbHelper.GetDbContext();
        return await db.AdhocTaskVersions.CountAsync(x => x.AdhocTaskEntityId == taskId);
    }

    private static async Task<AdhocTaskEntity> ReloadAsync(int taskId)
    {
        await using var db = DbHelper.GetDbContext();
        return await db.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == taskId);
    }
}
