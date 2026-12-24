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

namespace ServiceBackendConfigurationPlugin.Integration.Test
{
    using System;
    using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
    using NUnit.Framework;
    using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;

    [TestFixture]
    public class AdhocReminderEvaluatorTests
    {
        // 2026-07-20 is a Monday; the surrounding week gives us every
        // weekday/weekend combination the repeat logic cares about.
        private static readonly DateTime Monday = new(2026, 7, 20);
        private static readonly DateTime Friday = new(2026, 7, 24);
        private static readonly DateTime Saturday = new(2026, 7, 25);
        private static readonly DateTime Sunday = new(2026, 7, 26);

        private static AdhocTaskEntity VisibleReminderTask(
            DateTime visibleFrom, int timeMinutes = 480, DateTime? lastSentAt = null)
        {
            return new AdhocTaskEntity
            {
                VisibleReminder = true,
                VisibleFrom = visibleFrom,
                VisibleReminderTimeMinutes = timeMinutes,
                LastVisibleReminderSentAt = lastSentAt
            };
        }

        private static AdhocTaskEntity DeadlineReminderTask(
            DateTime deadline, int repeat = 0, int timeMinutes = 480, DateTime? lastSentAt = null)
        {
            return new AdhocTaskEntity
            {
                DeadlineReminder = true,
                Deadline = deadline,
                DeadlineReminderRepeat = repeat,
                DeadlineReminderTimeMinutes = timeMinutes,
                LastDeadlineReminderSentAt = lastSentAt
            };
        }

        /// <summary>The deadline instant for a task whose deadline date is its legacy <c>Deadline</c>'s date.</summary>
        private static DateTime? DueDeadline(AdhocTaskEntity task, DateTime now) =>
            AdhocReminderEvaluator.DueDeadlineReminderInstant(
                task, task.Deadline is { } deadline ? DateOnly.FromDateTime(deadline) : null, now);

        // --- visible-from reminder -------------------------------------

        [Test]
        public void Visible_DueAtDefaultEightOClock()
        {
            var task = VisibleReminderTask(Monday);

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(8)),
                Is.EqualTo(Monday.AddHours(8)));
        }

        [Test]
        public void Visible_NotDueBeforeReminderTime()
        {
            var task = VisibleReminderTask(Monday);

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(7)),
                Is.Null);
        }

        [Test]
        public void Visible_NotDueWhenFlagOffOrDateMissing()
        {
            var flagOff = VisibleReminderTask(Monday);
            flagOff.VisibleReminder = false;
            var dateMissing = VisibleReminderTask(Monday);
            dateMissing.VisibleFrom = null;

            Assert.Multiple(() =>
            {
                Assert.That(
                    AdhocReminderEvaluator.DueVisibleReminderInstant(flagOff, Monday.AddHours(9)),
                    Is.Null);
                Assert.That(
                    AdhocReminderEvaluator.DueVisibleReminderInstant(dateMissing, Monday.AddHours(9)),
                    Is.Null);
            });
        }

        [Test]
        public void Visible_MarkerAtOrAfterInstantSuppresses()
        {
            var task = VisibleReminderTask(Monday, lastSentAt: Monday.AddHours(8).AddMinutes(5));

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(9)),
                Is.Null);
        }

        [Test]
        public void Visible_StaleMarkerBeforeInstantStillFires()
        {
            // Marker from an earlier (edited-away) reminder date must not
            // suppress the current instant.
            var task = VisibleReminderTask(Monday, lastSentAt: Monday.AddDays(-3).AddHours(8));

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(9)),
                Is.EqualTo(Monday.AddHours(8)));
        }

        [Test]
        public void Visible_CustomReminderTimeMinutesIsRespected()
        {
            var task = VisibleReminderTask(Monday, timeMinutes: 930); // 15:30

            Assert.Multiple(() =>
            {
                Assert.That(
                    AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(15)),
                    Is.Null);
                Assert.That(
                    AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(16)),
                    Is.EqualTo(Monday.AddMinutes(930)));
            });
        }

        [Test]
        public void Visible_TimeOfDayOnVisibleFromIsIgnored()
        {
            // The instant is the DATE at *ReminderTimeMinutes — an afternoon
            // timestamp on VisibleFrom must not push the instant.
            var task = VisibleReminderTask(Monday.AddHours(17));

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(9)),
                Is.EqualTo(Monday.AddHours(8)));
        }

        [Test]
        public void Visible_LateCatchUpFiresWithin24h_NotBeyond()
        {
            var task = VisibleReminderTask(Monday);

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(8 + 2)),
                Is.EqualTo(Monday.AddHours(8)));
            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(8 + 24)),
                Is.EqualTo(Monday.AddHours(8)), "exactly 24 h is still inside the window");
            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(8 + 24).AddMinutes(1)),
                Is.Null);
            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddDays(3).AddHours(12)),
                Is.Null, "a reminder 3 days old is dropped, not sent late");
        }

        // --- deadline reminder, fire once (Repeat == 0) -----------------

        [Test]
        public void DeadlineOnce_DueAtInstantAndSuppressedByMarker()
        {
            var due = DeadlineReminderTask(Friday);
            var sent = DeadlineReminderTask(Friday, lastSentAt: Friday.AddHours(8).AddMinutes(10));

            Assert.Multiple(() =>
            {
                Assert.That(
                    DueDeadline(due, Friday.AddHours(8)),
                    Is.EqualTo(Friday.AddHours(8)));
                Assert.That(
                    DueDeadline(sent, Friday.AddHours(9)),
                    Is.Null);
            });
        }

        [Test]
        public void DeadlineOnce_NotDueBeforeInstant()
        {
            var task = DeadlineReminderTask(Friday);

            Assert.That(
                DueDeadline(task, Friday.AddHours(7)),
                Is.Null);
        }

        [Test]
        public void DeadlineOnce_DoesNotRefireOnLaterDays()
        {
            var task = DeadlineReminderTask(Friday, lastSentAt: Friday.AddHours(8).AddMinutes(10));

            Assert.That(
                DueDeadline(task, Friday.AddDays(3).AddHours(9)),
                Is.Null);
        }

        [Test]
        public void DeadlineOnce_LateCatchUpFiresWithin24h_NotBeyond()
        {
            var task = DeadlineReminderTask(Friday);

            Assert.That(DueDeadline(task, Friday.AddHours(8 + 2)), Is.EqualTo(Friday.AddHours(8)));
            Assert.That(DueDeadline(task, Saturday.AddHours(8)), Is.EqualTo(Friday.AddHours(8)));
            Assert.That(DueDeadline(task, Saturday.AddHours(8).AddMinutes(1)), Is.Null);
            Assert.That(DueDeadline(DeadlineReminderTask(Monday), Monday.AddDays(3).AddHours(9)), Is.Null,
                "a reminder 3 days overdue is dropped, not sent late");
        }

        [Test]
        public void DeadlineRepeat_IsNotLimitedByTheCatchUpWindow()
        {
            var task = DeadlineReminderTask(Monday, repeat: 1);

            Assert.That(DueDeadline(task, Friday.AddHours(9)), Is.EqualTo(Friday.AddHours(8)));
        }

        [Test]
        public void Deadline_NotDueWhenFlagOffOrDateMissing()
        {
            var flagOff = DeadlineReminderTask(Friday);
            flagOff.DeadlineReminder = false;
            var dateMissing = DeadlineReminderTask(Friday);
            dateMissing.Deadline = null;

            Assert.Multiple(() =>
            {
                Assert.That(
                    DueDeadline(flagOff, Friday.AddHours(9)),
                    Is.Null);
                Assert.That(
                    DueDeadline(dateMissing, Friday.AddHours(9)),
                    Is.Null);
            });
        }

        // --- deadline reminder, weekday repeat (Repeat == 1) ------------

        [Test]
        public void DeadlineRepeat_FiresOnDeadlineDayEvenOnWeekend()
        {
            // The deadline-day fire mirrors Repeat == 0 (no weekday guard).
            var task = DeadlineReminderTask(Saturday, repeat: 1);

            Assert.That(
                DueDeadline(task, Saturday.AddHours(9)),
                Is.EqualTo(Saturday.AddHours(8)));
        }

        [Test]
        public void DeadlineRepeat_SkipsWeekendAfterDeadline()
        {
            var task = DeadlineReminderTask(Friday, repeat: 1, lastSentAt: Friday.AddHours(8).AddMinutes(10));

            Assert.Multiple(() =>
            {
                Assert.That(
                    DueDeadline(task, Saturday.AddHours(9)),
                    Is.Null);
                Assert.That(
                    DueDeadline(task, Sunday.AddHours(9)),
                    Is.Null);
            });
        }

        [Test]
        public void DeadlineRepeat_RefiresNextWeekday()
        {
            var task = DeadlineReminderTask(Friday, repeat: 1, lastSentAt: Friday.AddHours(8).AddMinutes(10));
            var nextMonday = Friday.AddDays(3);

            Assert.That(
                DueDeadline(task, nextMonday.AddHours(8)),
                Is.EqualTo(nextMonday.AddHours(8)));
        }

        [Test]
        public void DeadlineRepeat_OncePerDay()
        {
            var nextMonday = Friday.AddDays(3);
            var task = DeadlineReminderTask(
                Friday, repeat: 1, lastSentAt: nextMonday.AddHours(8).AddMinutes(10));

            Assert.Multiple(() =>
            {
                // Same day, later hour: suppressed by today's marker.
                Assert.That(
                    DueDeadline(task, nextMonday.AddHours(15)),
                    Is.Null);
                // Next weekday: due again.
                Assert.That(
                    DueDeadline(task, nextMonday.AddDays(1).AddHours(9)),
                    Is.EqualTo(nextMonday.AddDays(1).AddHours(8)));
            });
        }

        [Test]
        public void DeadlineRepeat_NotDueBeforeTodaysSlot()
        {
            var task = DeadlineReminderTask(Friday, repeat: 1, lastSentAt: Friday.AddHours(8).AddMinutes(10));
            var nextMonday = Friday.AddDays(3);

            Assert.That(
                DueDeadline(task, nextMonday.AddHours(7)),
                Is.Null);
        }

        [Test]
        public void DeadlineRepeat_NotDueBeforeDeadline()
        {
            var task = DeadlineReminderTask(Friday, repeat: 1);

            Assert.That(
                DueDeadline(task, Monday.AddHours(9)),
                Is.Null);
        }

        [Test]
        public void OneShot_LegacyMarkerGuard_OnlyWithoutDeadlineDate()
        {
            // Old code: deadline date = Deadline.Date (Thursday, the UTC date), marker written Thursday 08:05.
            var thursday = Friday.AddDays(-1);
            var legacyOnly = DeadlineReminderTask(thursday.AddHours(23), lastSentAt: thursday.AddHours(8).AddMinutes(5));
            var withDate = DeadlineReminderTask(thursday.AddHours(23), lastSentAt: thursday.AddHours(8).AddMinutes(5));
            withDate.DeadlineDate = DateOnly.FromDateTime(Friday);
            var friday = DateOnly.FromDateTime(Friday);

            Assert.Multiple(() =>
            {
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(legacyOnly, friday, Friday.AddHours(9)),
                    Is.Null, "the old code's marker counts as sent");
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(withDate, friday, Friday.AddHours(9)),
                    Is.EqualTo(Friday.AddHours(8)), "a row with DeadlineDate was never evaluated by the old code");
            });
        }

        [Test]
        public void DeadlineDateParameter_DrivesTheInstant()
        {
            // The job passes the tenant-local deadline date (DeadlineDate, or the legacy Deadline read in the
            // tenant zone); the evaluator no longer reads task.Deadline itself.
            var legacyMonday = DeadlineReminderTask(Monday);
            var noLegacy = DeadlineReminderTask(Monday);
            noLegacy.Deadline = null;
            var friday = DateOnly.FromDateTime(Friday);

            Assert.Multiple(() =>
            {
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(legacyMonday, friday, Monday.AddHours(9)),
                    Is.Null, "the passed Friday wins over the stored Monday");
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(legacyMonday, friday, Friday.AddHours(8)),
                    Is.EqualTo(Friday.AddHours(8)));
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(noLegacy, friday, Friday.AddHours(8)),
                    Is.EqualTo(Friday.AddHours(8)), "no legacy Deadline is needed");
                Assert.That(
                    AdhocReminderEvaluator.DueDeadlineReminderInstant(legacyMonday, null, Friday.AddHours(8)),
                    Is.Null, "no date, no reminder");
            });
        }

        // --- marker-write policy (ShouldWriteMarker) ---------------------

        [Test]
        public void Marker_OneShot_ZeroDeliveries_IsNotWritten()
        {
            Assert.Multiple(() =>
            {
                // Visible reminder is always one-shot...
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: false, deadlineReminderRepeat: 0,
                        deliveredCount: 0, transientFailures: 0),
                    Is.False);
                // ...even when the task's DEADLINE repeat is weekdays.
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: false, deadlineReminderRepeat: 1,
                        deliveredCount: 0, transientFailures: 0),
                    Is.False);
                // Deadline reminder with Repeat == 0 is one-shot too.
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: true, deadlineReminderRepeat: 0,
                        deliveredCount: 0, transientFailures: 0),
                    Is.False);
            });
        }

        [Test]
        public void Marker_OneShot_AllTokensDead_IsNotWritten()
        {
            // Every token purged as UNREGISTERED/invalid -> deliveredCount 0
            // with no transient failures: same rule as having no tokens at
            // all — the single delivery attempt must not be consumed.
            Assert.That(
                AdhocReminderEvaluator.ShouldWriteMarker(
                    isDeadlineReminder: true, deadlineReminderRepeat: 0,
                    deliveredCount: 0, transientFailures: 0),
                Is.False);
        }

        [Test]
        public void Marker_WeekdayRepeat_ZeroDeliveries_IsWritten()
        {
            // Self-heals next weekday, so today's slot may be marked done.
            Assert.That(
                AdhocReminderEvaluator.ShouldWriteMarker(
                    isDeadlineReminder: true, deadlineReminderRepeat: 1,
                    deliveredCount: 0, transientFailures: 0),
                Is.True);
        }

        [Test]
        public void Marker_AnyDelivery_IsWritten()
        {
            Assert.Multiple(() =>
            {
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: false, deadlineReminderRepeat: 0,
                        deliveredCount: 1, transientFailures: 0),
                    Is.True);
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: true, deadlineReminderRepeat: 1,
                        deliveredCount: 3, transientFailures: 0),
                    Is.True);
            });
        }

        [Test]
        public void Marker_TransientFailures_AlwaysBlock()
        {
            Assert.Multiple(() =>
            {
                // Even with deliveries, a transient failure defers the marker
                // so the stragglers retry next hour.
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: false, deadlineReminderRepeat: 0,
                        deliveredCount: 5, transientFailures: 1),
                    Is.False);
                Assert.That(
                    AdhocReminderEvaluator.ShouldWriteMarker(
                        isDeadlineReminder: true, deadlineReminderRepeat: 1,
                        deliveredCount: 0, transientFailures: 2),
                    Is.False);
            });
        }

        [Test]
        public void Marker_OneShotRetriesHourlyUntilDelivered()
        {
            // Tick 1 (09:00): due, but zero live tokens -> policy says no
            // marker; the task stays due on later ticks the same day.
            var task = VisibleReminderTask(Monday);
            var dueInstant = Monday.AddHours(8);

            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(9)),
                Is.EqualTo(dueInstant));
            Assert.That(
                AdhocReminderEvaluator.ShouldWriteMarker(
                    isDeadlineReminder: false, deadlineReminderRepeat: 0,
                    deliveredCount: 0, transientFailures: 0),
                Is.False);

            // Tick 2 (10:00): still due — a token registered in between now
            // receives the reminder, and the marker gets written.
            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(10)),
                Is.EqualTo(dueInstant));
            Assert.That(
                AdhocReminderEvaluator.ShouldWriteMarker(
                    isDeadlineReminder: false, deadlineReminderRepeat: 0,
                    deliveredCount: 1, transientFailures: 0),
                Is.True);
            task.LastVisibleReminderSentAt = Monday.AddHours(10);

            // Tick 3 (11:00): suppressed by the marker.
            Assert.That(
                AdhocReminderEvaluator.DueVisibleReminderInstant(task, Monday.AddHours(11)),
                Is.Null);
        }
    }
}
