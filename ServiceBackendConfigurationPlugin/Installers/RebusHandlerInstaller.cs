// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


using Castle.MicroKernel.Registration;
using Castle.MicroKernel.SubSystems.Configuration;
using Castle.Windsor;
using Rebus.Handlers;
using ServiceBackendConfigurationPlugin.Handlers;
using ServiceBackendConfigurationPlugin.Messages;

namespace ServiceBackendConfigurationPlugin.Installers;

public sealed class RebusHandlerInstaller : IWindsorInstaller
{
    public void Install(IWindsorContainer container, IConfigurationStore store)
    {
        container.Register(Component.For<IHandleMessages<eFormCompleted>>().ImplementedBy<EFormCompletedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<EformParsedByServer>>().ImplementedBy<EformParsedByServerHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<eFormRetrieved>>().ImplementedBy<EformRetrievedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<WorkOrderCaseCompleted>>().ImplementedBy<WorkOrderCaseCompletedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<OldWorkOrderCaseCompleted>>().ImplementedBy<OldWorkOrderCaseCompletedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<MorningTourCaseCompleted>>().ImplementedBy<MorningTourCaseCompletedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<PoolHourCaseCompleted>>().ImplementedBy<PoolHourCaseCompletedHandler>().LifestyleTransient());
        container.Register(Component.For<IHandleMessages<FloatingLayerCaseCompleted>>().ImplementedBy<FloatingLayerCaseCompletedHandler>().LifestyleTransient());
    }
}