using System;
using System.Collections.Generic;
using System.Linq;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Network;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Domain.Network;

namespace Reeve.Workloads.Core.Network;

/// <summary>The projector for reserved parameters, including provider-conditional names omitted when no provider is known.
/// The names and their types come from the one Domain producer the parser and the resolver use; this class adds only
/// how each is presented (hint, default shown, whether the wizard renders it) and the device index and group-id keys.</summary>
public static class ReservedParameterDescriptorProjector
{
    /// <summary>Reserved names whose value only some providers apply: the host ports, the user namespace, the
    /// AppArmor profile and the replica count, each a <see cref="WorkloadFeature"/> a provider declares.</summary>
    public static bool IsProviderConditional(string name) => WorkloadReservedParameters.FeatureOf(name) is not null;

    /// <summary>Projects every reserved parameter the workload synthesizes. A null provider is a DIFFERENT answer:
    /// conditional names are OMITTED, never projected false, which would be the Kubernetes answer respelled.</summary>
    public static IReadOnlyList<WorkloadReservedParameterDescriptor> Project(
        WorkloadManifest workload,
        WorkloadProviderDescriptor? provider)
    {
        ArgumentNullException.ThrowIfNull(workload);

        var descriptors = new List<WorkloadReservedParameterDescriptor>();

        foreach (var (name, type) in WorkloadReservedParameters.For(workload))
        {
            if (provider is null && IsProviderConditional(name))
            {
                continue;
            }

            descriptors.Add(Describe(workload, name, type, provider,
                provider is null || WorkloadReservedParameters.AppliesOn(name, provider)));
        }

        AddDeviceKeys(workload, descriptors);
        return descriptors;
    }

    private static WorkloadReservedParameterDescriptor Describe(
        WorkloadManifest workload,
        string name,
        WorkloadParameterType type,
        WorkloadProviderDescriptor? provider,
        bool applicable)
    {
        var descriptor = NonRenderable(name, type, WorkloadReservedParameters.SynthesizedDefault(workload, name))
            with { ProviderApplicable = applicable };

        if (string.Equals(name, WorkloadNetworkAttachmentGrammar.NetworkModeParameter, StringComparison.Ordinal))
        {
            return descriptor with
            {
                EnumValues =
                [
                    WorkloadNetworkAttachmentGrammar.ClusterMode,
                    WorkloadNetworkAttachmentGrammar.HostNetworkMode,
                    WorkloadNetworkAttachmentGrammar.OperatorNetworkMode,
                ],
                Hint = "Where this workload's network interface lives. Left unset, it is 'operatorNetwork' when a network is "
                    + "chosen for the workload and 'cluster' otherwise. 'cluster' keeps it on Reeve's own network; "
                    + "'hostNetwork' shares the host's network stack; 'operatorNetwork' attaches it directly to a "
                    + "network you supply, which makes it reachable on — and able to reach — that segment.",
                ApplicableModes = ApplicableModesFor(provider),
                Renderable = true,
            };
        }

        if (string.Equals(name, WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter, StringComparison.Ordinal))
        {
            return descriptor with
            {
                Hint = "The network(s) to attach, in order — the first is what the workload's routing prefers. "
                    + $"At most {WorkloadNetworkAttachmentGrammar.MaxAttachments}. Only used in 'operatorNetwork' "
                    + "mode; a value left here in any other mode is dropped rather than rejected. Networks chosen in the "
                    + "workload's own network parameters are attached as well, and with them the mode follows when it is unset.",
                Renderable = true,
            };
        }

        if (string.Equals(name, WorkloadParameterResolver.NodeSelectorParameterName, StringComparison.Ordinal))
        {
            return descriptor with
            {
                Hint = "Which nodes may run this workload, as `label=value` — several separated by commas, e.g. "
                    + "`intel.feature.node.kubernetes.io/gpu=true`. Leave it empty to let the scheduler choose. "
                    + "Pin it when the workload needs hardware that only some nodes have.",
                Renderable = true,
            };
        }

        if (string.Equals(name, WorkloadParameterResolver.UserNamespaceParameterName, StringComparison.Ordinal))
        {
            return descriptor with
            {
                Default = "false",
                Hint = "Run this workload in its own user namespace, so root inside the container is an unprivileged "
                    + "user on the node. Needs Kubernetes 1.33 or newer and nodes whose runtime, kernel and volumes "
                    + "support it; turn it off if the pod does not start. A workload on the host network runs without "
                    + "it, and the preflight says so.",
                Renderable = applicable,
            };
        }

        if (string.Equals(name, WorkloadParameterResolver.AppArmorProfileParameterName, StringComparison.Ordinal))
        {
            return descriptor with
            {
                Hint = "Run the container under this AppArmor profile instead of the runtime's default. Load the "
                    + "profile on every node that may run the workload first; leave it empty for the default.",
                Renderable = applicable,
            };
        }

        if (string.Equals(name, WorkloadParameterResolver.ReplicasParameterName, StringComparison.Ordinal))
        {
            return descriptor with
            {
                Default = "1",
                Hint = $"How many copies of this workload run side by side, from 1 to {WorkloadParameterResolver.MaxReplicas}. "
                    + "A workload with a persistent volume or a device runs one copy whatever this says, and so does "
                    + "every workload on a provider that runs one copy only.",
                Renderable = applicable,
            };
        }

        return DescribeExposure(name, descriptor, provider, applicable) ?? DescribeSecurity(name, descriptor) ?? descriptor;
    }

    private static WorkloadReservedParameterDescriptor? DescribeExposure(
        string name, WorkloadReservedParameterDescriptor descriptor, WorkloadProviderDescriptor? provider, bool applicable)
        => name switch
        {
            WorkloadParameterResolver.ExternalServiceParameterName => descriptor with
            {
                Default = WorkloadParameterResolver.ExternalServiceNone,
                EnumValues = ExternalServiceChoices(provider),
                Hint = "How the ports this workload marks external are reached from outside. 'host' publishes each "
                    + "on the same port of every host interface (Docker); 'nodePort' and 'loadBalancer' publish them "
                    + "through a Service of that type (Kubernetes); 'none' keeps them inside.",
                Renderable = true,
            },
            WorkloadParameterResolver.LoadBalancerIpParameterName => descriptor with
            {
                Hint = "The address the load balancer should give the external Service. Leave it empty to let the "
                    + "cluster choose. Only used with 'loadBalancer'.",
                Renderable = applicable,
            },
            WorkloadParameterResolver.ExternalTrafficPolicyParameterName => descriptor with
            {
                EnumValues = [.. WorkloadParameterResolver.ExternalTrafficPolicies],
                Hint = "'Local' keeps the client's address and sends traffic only to nodes that run the workload; "
                    + "'Cluster' reaches it from every node. Leave it empty for the cluster's default.",
                Renderable = applicable,
            },
            WorkloadParameterResolver.ServiceAnnotationsParameterName => descriptor with
            {
                Hint = "Annotations for the external Service, as `key=value` separated by commas, e.g. the address "
                    + "pool your load balancer reads.",
                Renderable = applicable,
            },
            _ => null,
        };

    private static List<string> ExternalServiceChoices(WorkloadProviderDescriptor? provider)
    {
        var choices = new List<string> { WorkloadParameterResolver.ExternalServiceNone };
        if (provider is null || provider.Offers(WorkloadFeature.HostPort))
            choices.Add(WorkloadParameterResolver.ExternalServiceHost);
        if (provider is null || provider.Offers(WorkloadFeature.ExternalService))
        {
            choices.Add(WorkloadParameterResolver.ExternalServiceNodePort);
            choices.Add(WorkloadParameterResolver.ExternalServiceLoadBalancer);
        }

        return choices;
    }

    private static WorkloadReservedParameterDescriptor? DescribeSecurity(
        string name, WorkloadReservedParameterDescriptor descriptor)
    {
        var hint = name switch
        {
            WorkloadParameterResolver.RunAsUserParameterName =>
                "The numeric user ID the container runs as on this host. Leave it empty to run as the user the image "
                + "names, which may be root; 0 runs it as root.",
            WorkloadParameterResolver.RunAsGroupParameterName =>
                "The numeric primary group ID the container runs as. Leave it empty for the image's group.",
            WorkloadParameterResolver.FsGroupParameterName =>
                "The numeric group ID that owns the workload's volumes and that the container joins, so it can write "
                + "them whatever its user. Leave it empty to leave ownership alone.",
            WorkloadParameterResolver.ReadOnlyRootFilesystemParameterName =>
                "Mount the container's root filesystem read-only. The workload can still write its volumes and its "
                + "scratch directories; turn it off if it fails writing anywhere else.",
            _ => null,
        };

        if (hint is null)
        {
            return null;
        }

        return string.Equals(name, WorkloadParameterResolver.ReadOnlyRootFilesystemParameterName, StringComparison.Ordinal)
            ? descriptor with { Hint = hint, Renderable = true, Default = descriptor.Default ?? "false" }
            : descriptor with { Hint = hint, Renderable = true };
    }

    private static void AddDeviceKeys(WorkloadManifest workload, List<WorkloadReservedParameterDescriptor> descriptors)
    {
        foreach (var device in workload.Privileges?.Devices ?? [])
        {
            if (string.IsNullOrEmpty(device.Parameter))
            {
                continue;
            }

            IReadOnlyList<string> deviceKeys = device.MaxCount > 1
                ?
                [
                    .. Enumerable.Range(0, device.MaxCount)
                        .Select(i => WorkloadParameterResolver.DeviceIndexKey(device.Parameter, i)),
                ]
                : [device.Parameter];

            if (device.MaxCount > 1)
            {
                foreach (var key in deviceKeys)
                {
                    descriptors.Add(NonRenderable(key, WorkloadParameterType.DevicePath, defaultValue: null));
                }
            }

            if (device.Group != WorkloadDeviceGroup.Auto)
            {
                continue;
            }

            foreach (var key in deviceKeys)
            {
                descriptors.Add(NonRenderable(
                    WorkloadParameterResolver.DeviceGroupIdKey(key),
                    WorkloadParameterType.Text,
                    defaultValue: null));
            }
        }
    }

    private static IReadOnlyList<string>? ApplicableModesFor(WorkloadProviderDescriptor? provider)
        => provider is null
            ? null
            :
            [
                WorkloadNetworkAttachmentGrammar.ClusterMode,
                WorkloadNetworkAttachmentGrammar.HostNetworkMode,
                WorkloadNetworkAttachmentGrammar.OperatorNetworkMode,
            ];

    private static WorkloadReservedParameterDescriptor NonRenderable(
        string name, WorkloadParameterType type, string? defaultValue) => new()
        {
            Name = name,
            Type = type,
            Default = defaultValue,
            ProviderApplicable = true,
            Renderable = false,
        };
}
