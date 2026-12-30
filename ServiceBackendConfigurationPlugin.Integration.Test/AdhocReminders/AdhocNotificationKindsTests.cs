// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.AdhocReminders;

using System.Linq;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;

/// <summary>Every notification type end to end: a Pending push row is sent once with data.taskId and data.kind.</summary>
[TestFixture]
public class AdhocNotificationKindsTests : AdhocOutboxTestBase
{
    [TestCase(AdhocNotificationType.Assigned, "assigned")]
    [TestCase(AdhocNotificationType.Resent, "resent")]
    [TestCase(AdhocNotificationType.CompletedToCreator, "completedToCreator")]
    [TestCase(AdhocNotificationType.SubmittedToLeaders, "submittedToLeaders")]
    [TestCase(AdhocNotificationType.Comment, "comment")]
    [TestCase(AdhocNotificationType.Overdue, "overdue")]
    public async Task PendingPush_IsSentOnce_WithTheKind(AdhocNotificationType type, string kind)
    {
        await TokenAsync();
        var task = await TaskAsync();
        var id = await PushRowAsync(type, task.Id);

        await TickAsync();
        await TickAsync(Clock.UtcNow.AddMinutes(1));

        var message = Sender.Sent.Single();
        Assert.That((message.Data["taskId"], message.Data["kind"]), Is.EqualTo((task.Id.ToString(), kind)));
        Assert.That((await ReloadAsync(id)).Status, Is.EqualTo(AdhocNotificationStatus.Sent));
    }
}
