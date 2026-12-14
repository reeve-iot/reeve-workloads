using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Core.Providers;

/// <summary>Indexes the DI-registered <see cref="IWorkloadProvider"/> set by id. An empty set is allowed — <see cref="TryResolve"/> returns null. A duplicate id (wiring bug) has the last one win, deterministically; not fatal.</summary>
public sealed class WorkloadProviderRegistry : IWorkloadProviderRegistry
{
    private readonly IReadOnlyDictionary<WorkloadProviderId, IWorkloadProvider> _byId;
    private readonly IReadOnlyList<WorkloadProviderDescriptor> _descriptors;

    /// <summary>The DI constructor. Every provider is indexed BEHIND ITS DEADLINE — here rather than in each
    /// provider, because a provider a third party shipped cannot be asked to remember to have one.</summary>
    public WorkloadProviderRegistry(
        IEnumerable<IWorkloadProvider> providers,
        IOptions<WorkloadProviderTimeoutOptions> timeouts,
        ILoggerFactory loggerFactory)
        : this(Bounded(providers, timeouts?.Value ?? new WorkloadProviderTimeoutOptions(), loggerFactory))
    {
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<WorkloadProviderRegistry>();
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        foreach (var descriptor in _descriptors)
        {
            logger.LogInformation(
                "workloads.providers: provider={Provider} features={Features}.",
                descriptor.Key,
                string.Join(", ", WorkloadFeatures.All.Select(f => $"{WorkloadFeatures.Wire(f)}={descriptor.SupportOf(f)}")));
        }
    }

    public WorkloadProviderRegistry(IEnumerable<IWorkloadProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var byId = new Dictionary<WorkloadProviderId, IWorkloadProvider>();
        var descriptors = new List<WorkloadProviderDescriptor>();
        foreach (var provider in providers)
        {
            RefuseUnknownFeatures(provider.Descriptor);
            if (byId.ContainsKey(provider.Descriptor.Id))
            {
                descriptors.RemoveAll(d => d.Id == provider.Descriptor.Id);
            }

            byId[provider.Descriptor.Id] = provider;
            descriptors.Add(provider.Descriptor);
        }

        _byId = byId;
        _descriptors = descriptors;
    }

    public IReadOnlyCollection<WorkloadProviderId> RegisteredProviders => (IReadOnlyCollection<WorkloadProviderId>)_byId.Keys;

    public IReadOnlyCollection<WorkloadProviderDescriptor> Descriptors => _descriptors;

    public IWorkloadProvider? TryResolve(WorkloadProviderId provider)
        => _byId.TryGetValue(provider, out var impl) ? impl : null;

    public IWorkloadProvider Resolve(WorkloadProviderId provider)
        => TryResolve(provider) ?? throw new WorkloadProviderNotRegisteredException(provider);

    public WorkloadProviderDescriptor Describe(WorkloadProviderId provider)
        => TryResolve(provider)?.Descriptor ?? new WorkloadProviderDescriptor { Id = provider };

    private static void RefuseUnknownFeatures(WorkloadProviderDescriptor descriptor)
    {
        var unknown = descriptor.Features
            .Where(entry => !WorkloadFeatures.IsDefined(entry.Key) || !Enum.IsDefined(entry.Value))
            .Select(entry => $"{(int)entry.Key}={(int)entry.Value}")
            .ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException(
                $"Provider '{descriptor.Key}' declares feature support outside the catalog this build knows ({string.Join(", ", unknown)}). "
                + "Build the provider against the Reeve.Workloads.Abstractions version this host uses.");
        }
    }

    private static IEnumerable<IWorkloadProvider> Bounded(
        IEnumerable<IWorkloadProvider> providers,
        WorkloadProviderTimeoutOptions timeouts,
        ILoggerFactory? loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<BoundedWorkloadProvider>();
        return providers.Select(provider => (IWorkloadProvider)new BoundedWorkloadProvider(provider, timeouts, logger));
    }
}
