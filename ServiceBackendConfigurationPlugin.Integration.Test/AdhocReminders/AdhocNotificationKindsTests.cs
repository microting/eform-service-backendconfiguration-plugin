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
