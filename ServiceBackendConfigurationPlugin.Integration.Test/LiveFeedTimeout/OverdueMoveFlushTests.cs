// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

// No database: the shipped loop helper of the hour-9 overdue move, with the loop body as a delegate.
namespace ServiceBackendConfigurationPlugin.Integration.Test.LiveFeedTimeout;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceBackendConfigurationPlugin.Infrastructure.Helpers;
using ServiceBackendConfigurationPlugin.Scheduler.Jobs;
using TaskChangeKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskChangeKinds;

[TestFixture]
public class OverdueMoveFlushTests
{
    private static TaskChangeHint Hint(int complianceId) =>
        new(TaskChangeKinds.Changed, PropertyId: 1, ComplianceId: complianceId);

    [Test]
    public async Task EveryMoveSucceeds_HintsOfTheMovesAreAppendedOnce_SkippedItemsGiveNone()
    {
        var appends = new List<IReadOnlyCollection<TaskChangeHint>>();

        await SearchListJob.ForEachThenAppendAsync(
            new[] { 1, 2, 3 },
            id => Task.FromResult(id == 2 ? null : Hint(id)),
            hints =>
            {
                appends.Add(hints);
                return Task.CompletedTask;
            });

        Assert.That(appends, Has.Count.EqualTo(1));
        Assert.That(appends[0], Is.EqualTo(new[] { Hint(1), Hint(3) }));
    }

    [Test]
    public async Task ALaterMoveThrows_TheEarlierMovesAreStillAppendedOnce_AndTheExceptionPropagatesUnchanged()
    {
        var appends = new List<IReadOnlyCollection<TaskChangeHint>>();
        var failure = new InvalidOperationException("move 3 failed");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => SearchListJob.ForEachThenAppendAsync(
            new[] { 1, 2, 3, 4 },
            id => id == 3 ? throw failure : Task.FromResult(Hint(id)),
            hints =>
            {
                appends.Add(hints);
                return Task.CompletedTask;
            }));

        Assert.That(thrown, Is.SameAs(failure));
        Assert.That(appends, Has.Count.EqualTo(1));
        Assert.That(appends[0], Is.EqualTo(new[] { Hint(1), Hint(2) }), "the saved moves 1 and 2 are not lost; 4 never ran");
    }
}
