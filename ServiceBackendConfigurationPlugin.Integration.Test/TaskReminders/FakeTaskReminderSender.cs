// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace ServiceBackendConfigurationPlugin.Integration.Test.TaskReminders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FirebaseAdmin.Messaging;
using ServiceBackendConfigurationPlugin.Infrastructure.TaskReminders;

/// <summary>Records every send; answers with <see cref="Respond"/> (default: every message accepted).</summary>
public sealed class FakeTaskReminderSender : ITaskReminderSender
{
    private readonly object _gate = new();

    public bool Ready { get; set; } = true;

    public bool IsReady => Ready;

    public List<string> Initializations { get; } = [];

    public List<List<Message>> Calls { get; } = [];

    public Func<IReadOnlyList<Message>, IReadOnlyList<TaskReminderSendOutcome>> Respond { get; set; } =
        messages => messages.Select(_ => new TaskReminderSendOutcome(true, null)).ToList();

    /// <summary>Runs before answering; a test can block a send here.</summary>
    public Func<CancellationToken, Task> BeforeSend { get; set; } = _ => Task.CompletedTask;

    public void Initialize(string serviceAccountJson)
    {
        Initializations.Add(serviceAccountJson);
        if (!serviceAccountJson.StartsWith("{", StringComparison.Ordinal))
        {
            throw new FormatException("not a service-account key");
        }

        Ready = true;
    }

    public async Task<IReadOnlyList<TaskReminderSendOutcome>> SendEachAsync(
        IReadOnlyList<Message> messages, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Calls.Add(messages.ToList());
        }

        await BeforeSend(cancellationToken);
        return Respond(messages);
    }

    public List<Message> AllMessages()
    {
        lock (_gate)
        {
            return Calls.SelectMany(x => x).ToList();
        }
    }
}
