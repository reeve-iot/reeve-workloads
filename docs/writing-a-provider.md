# Writing a provider

A provider is an ordinary NuGet package and needs no change to this library. From this library it needs only
`Reeve.Workloads.Abstractions` and `Reeve.Workloads.DependencyInjection`.

`tests/Acme.Workloads.Nomad` is a worked example that follows this page.
`tests/Reeve.Workloads.ThirdPartyProvider.Tests` composes it into an engine, where it is registered, configured,
selected and named like a shipped provider. How the shipped providers behave is summarised in [the architecture
overview](architecture.md#providers).

## Identity and traits

A provider is identified by `WorkloadProviderId`, a validated string rather than a closed enum, and describes what
it does through a descriptor. The engine asks the descriptor instead of comparing names:

```csharp
public static class NomadProvider
{
    public static WorkloadProviderId Id { get; } = WorkloadProviderId.Parse("nomad");

    public static WorkloadProviderDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Nomad",
        LocationNoun = "Nomad cluster",
        SchedulesAcrossNodes = true,             // node eligibility is a real axis
        RequiresRfc1123AttachmentNames = false,
        Features = new Dictionary<WorkloadFeature, WorkloadFeatureSupport>
        {
            [WorkloadFeature.HostPort] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.CpuRequest] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.HttpHealth] = WorkloadFeatureSupport.Supported,
            // …every feature the provider renders
        },
    };
}
```

The other traits default to what most runtimes do:

- `Materializes` is true unless the provider deploys nothing itself, as the Manual provider does.
- `NodeStateRoot` is the directory node-local state is built under.
- `ReadsStatusInBatches` is covered [below](#batched-status-reads).
- `DevicePassthroughRequiresPrivileged` is false. Set it when the runtime can hand a container a host device only by
  running it privileged.
- `SetsGroupOnlyWithUser` is false. Set it when the runtime can set a container's primary group only together with
  its user, as Docker's `user: uid:gid` does. The resolver then refuses a `security.runAsGroup` that comes without a
  `security.runAsUser`.

- Every provider renders `WorkloadDesiredSpec.ReadOnlyRootFilesystem` and `ScratchMounts`; there is no flag to opt
  out. A scratch mount is bounded by `SizeBytes` and backed by `ResolvedScratchMount.Medium`: memory, or the node's disk. Switch
  exhaustively over the medium. A workload may not rely on it being empty after a restart: on Kubernetes it keeps its
  contents until the pod is replaced. A runtime that cannot bound a medium renders the closest unbounded equivalent
  and leaves `storage.diskScratch` undeclared: the factory then records a degradation that names the directories, as
  the Docker provider does for disk, which mounts an anonymous volume per container and makes it writable by any user.

With `DevicePassthroughRequiresPrivileged`, a workload that binds a device requires privileged mode. Its desired spec
carries `ResolvedPrivileges.DevicePassthroughPrivileged` next to the declared `Privileged`. A renderer that needs the
privilege reads `EffectivePrivileged`. One whose runtime grants the device itself, such as a Compose `devices:` entry,
reads `Privileged`. The factory also skips a requested user namespace for such a workload and reports it.

## Features

`Features` declares, for each `WorkloadFeature`, whether the provider renders it. A feature the map leaves out is
`Unsupported`. The catalog is closed: the registry refuses at startup a provider that declares a value this build does
not know, and logs every provider's resolved map.

| Support | Meaning |
| --- | --- |
| `Unsupported` | The provider cannot do it. A workload that asks for it gets the feature's fallback. |
| `Supported` | The provider does it on every installation. |
| `DependsOnInstallation` | The provider can do it where the installation has what it needs. It is rendered as requested. |

An unsupported feature never stops a deployment, with one exception: operator networks have no fallback, and an
instance whose operator networks cannot be attached or verified is parked. For every other feature the spec factory
applies the feature's fallback to the desired spec
and records a `WorkloadFeatureDegradation` in `WorkloadDesiredSpec.Degradations`. The operator's stored value stays as
it is, and the fallback is reported in the preflight and on the instance
([architecture](architecture.md#provider-features)). What the provider receives depends on the feature:

- The factory takes the field out: host ports are not published, the user namespace and AppArmor profile are unset,
  ConfigMap mounts and `UnsupportedPodPatch` are empty, health is `container`, a per-node workload is a `service`, and
  `Replicas` is 1.
- The field stays and the provider ignores it: `Resources.RequestsCpu`, `NodeSelector` and a volume's `Size`.
- `network.externalService` and `privileges.deviceResources` are taken out too: `ResolvedNetwork.External` is null
  and `ResolvedPrivileges.DeviceResources` is empty. A provider that declares the first publishes the ports whose
  `ResolvedPort.External` is set through the Service `ResolvedNetwork.External` describes, each on its own number. One
  that declares the second grants one of each named resource to the workload container, without privileged mode. The
  `host` choice needs no feature of its own: it arrives as `ResolvedPort.HostPort` equal to the port, under
  `network.hostPort`.
- A `scan-per-node` workload keeps its kind. A provider that declares `workload.scanPerNode` runs the scan for the
  run id in `PendingScanRunId`, on the nodes in `ScanReadyNodeNames` that its preflight reported as
  `ReadyNodeNames`, and reports `ScanRunTerminal` and `ScanFailedNodeNames` once every run has finished. One that
  does not gets a `workload.scanPerNode` degradation: it creates nothing, removes what an earlier spec of the
  instance left running, and the engine reports the instance `Healthy` with the skip as its message.
- A disk scratch directory keeps `Medium = Disk` and its size. A provider that does not declare `storage.diskScratch`
  gets a degradation and renders the directory without the bound.

A provider can also fall back when it applies, for reasons only it can see: its own settings or what the cluster or host
requires. It returns the fallbacks in `WorkloadApplyResult.Degradations`, each a `WorkloadFeatureDegradation` with a
feature, a reason and a message the operator reads. The engine records them on the instance after a successful apply,
replaces them on the next successful apply, and leaves them alone when an apply fails. Return one only when the
workload runs without the thing; refuse it when it cannot run without it. To show one in advance, add
`PreflightCheck.ForDegradation(degradation)` to the preflight: it is a warning for a `Functional` or `Security` weight
and a passing note otherwise, with the id `PreflightCheck.DegradationIdPrefix` followed by the feature's wire name.

How much a fallback costs is the feature's weight, `WorkloadFeatures.WeightOf`, and no provider changes it. `None` and
`Performance` are calm: everything the workload declared runs, on a provider that bounds less or has less capacity.
`Functional` means part of the workload does not happen, and `Security` that it runs less isolated than the operator
asked. The preflight passes a calm degradation and warns on the others. `WeightOf` throws for a value that is not a
member of the catalog.

A provider that declares `workload.replicas` runs `WorkloadDesiredSpec.Replicas` copies of a `service` workload. While
only some of them are ready it reports `ProviderReady` with `WorkloadStatus.ReadyReplicas` and `DesiredReplicas`
set. The engine counts the instance as not ready until every replica is: it stays `Deploying` or becomes `Degraded`,
and an update's health gate does not pass. A provider with a scheduler should spread the replicas over hosts without
pinning them, as the Kubernetes provider does with a `ScheduleAnyway` topology spread.

A provider that reports `Failed` for a failure its runtime keeps retrying on its own sets
`WorkloadStatus.FailureIsRetried`: the engine then reports the instance `Degraded`, and an update's health gate waits out
its timeout instead of failing at once.

Declare every feature the provider renders. A feature left out falls back. Where the fallback takes a field out, the
spec hash changes and the workload is applied again without it. Where the field stays, the hash does not change,
nothing is applied, and only the report appears. A descriptor copied from a shipped preset
(`KubernetesProvider.Descriptor with { Id = … }`) inherits its map.

## Registration

A package contributes an extension on `ReeveWorkloadsBuilder`, exactly as the shipped providers do:

```csharp
public static ReeveWorkloadsBuilder AddNomadProvider(this ReeveWorkloadsBuilder builder)
{
    builder.AddSelf<NomadWorkloadProvider>(ServiceLifetime.Singleton);
    builder.AddEnumerable<IWorkloadProviderSettingsCodec, NomadProviderSettingsCodec>(ServiceLifetime.Singleton);
    builder.AddEnumerable<IWorkloadProviderAutoDetect, NomadAutoDetect>(ServiceLifetime.Singleton);
    builder.AddEnumerable<IWorkloadResourceNamer, NomadResourceNamer>(ServiceLifetime.Singleton);
    return builder.Forward<IWorkloadProvider, NomadWorkloadProvider>(ServiceLifetime.Singleton);
}

services.AddReeveWorkloads(configuration, ports => ports /* the host's ports */)
    .AddEngine()
    .AddNomadProvider();
```

A provider adds no host port of its own: `FindMissingHostPorts()` reports the same set with or without it. The
Nomad package declares its extension in the `Reeve.Workloads.DependencyInjection` namespace, as the shipped
providers do, so a host composes with one import. Its own types live in `Acme.Workloads.Nomad` (see
[the architecture overview](architecture.md#contracts)).

The engine relies on four behaviours from every provider:

- An unreachable runtime is an answer, not an exception. Status reads report it. A read that cannot decide whether
  the workload exists answers `Unknown`, which holds the row, rather than `NotFound`.
- `GetAttachmentExistenceAsync` answers which of the requested operator-network attachments exist. It works by name
  from one listing and never reads what an attachment contains. It returns `Read` with the missing names (empty when
  all exist), `Unreadable` when the listing faults or is refused, or `NotApplicable` when the runtime cannot be asked.
  Never report a fault as missing: the engine parks a missing attachment as drifted but retries an unreadable one.
- A teardown with `retainVolumes: false` deletes every volume the provider created for the workload or restored to
  it. When the runtime cannot relabel a volume, a restored one still carries the labels of the instance that created
  it, so delete it by its name in `WorkloadRef.RestoredVolumeNames`.
- Calls honour the cancellation token they are given. The engine bounds them with the `Workloads:ProviderTimeouts`
  deadlines.

`InMemoryWorkloadProvider` in `Reeve.Workloads.Testing` shows these behaviours and is the provider the engine's own
parity tests run against.

## Configuration: `IWorkloadProviderSettingsCodec`

Configuration goes in the `providers` map of `WorkloadOrchestratorSettings`, keyed by the provider's id. The library
cannot know the shape of an entry, so it holds each one as a `JsonElement`, and the provider's codec says what the
entry means:

- `Validate` rejects a document's entry with a message that names the field. A `***` still in the entry is invalid.
- `SecretFields` names the secret strings as JSON pointers into the entry, for the host to protect at rest.
- `Mask` replaces them with `***` on the way out. Every provider uses that sentinel.
- `ResolveMasked` replaces a `***` in a submission with the stored secret. It throws
  `WorkloadOrchestratorSettingsValidationException` naming the field when nothing is stored.
- `Placement` names the fields that say where the runtime is. The settings judge refuses to change one while the
  entry is in use.

A token of a third-party provider is therefore named to the host for protection and masked on read, like the registry
credentials the Docker provider holds. A provider with no secrets and nothing to reject needs no codec, and its entry
is stored verbatim. Keys of the entry that your typed record does not own belong to the host. The shipped codecs keep
them with the `ProviderSettingsPassThrough` helper, and yours should too.

## Selection: `IWorkloadProviderAutoDetect`

This answers whether the host could deploy through the provider right now. When the operator has selected none, the
library asks the registered providers in ascending `Priority`. The constants on the interface place a provider:

- `InClusterPriority` for a host already running inside the runtime it targets;
- `LocalRuntimePriority` for a daemon reachable from the machine;
- `FallbackPriority` for a provider that is always available and therefore terminal.

Ties break on the provider id, never on registration order.

## Naming: `IWorkloadResourceNamer`

A namer decides what the provider's objects, secrets and volumes are called and which labels they carry. Its label set
should include the stable `reeve-iot.dev/workload` and `reeve-iot.dev/module` labels that the `WorkloadLabelSubject`
carries (see [stable labels](architecture.md#stable-labels-and-network-policy)); the default namer stamps them. It also
names the `RetainedVolumeSchemeId` its retained volumes are recorded under. A retained row outlives the code that
wrote it, so a restore years later finds the volume by that name and scheme. Namespace the scheme to the vendor
(`acme.nomad`) so it cannot collide with another package's. The namer is optional: without one the engine runs the
provider under the default `reeve-wl-*` names.

## Optional seams

Each is registered with `AddEnumerable`, keyed by the provider id where it has one. An absent seam reports
`notSupported` and does not fail.

| Seam | What it contributes |
| --- | --- |
| `INetworkAttachmentSource` | Lists the attachments by name (`ListAsync`) and words the missing case (`DescribeMissing`). An attachment is judged by its name and whether it is listed, so a source reads nothing from the network object. |
| `IWorkloadProviderProbe` | Answers the settings page's test: can the runtime be reached with these settings. |
| `IWorkloadHostAddressContributor` | Answers the `host:port` a workload of this provider dials to reach a host service named by a `HostEndpoint`, or null when this runtime cannot say. The host composes its own URL around the address. The last one registered per provider wins. |
| `IWorkloadArtifactRenderer` | Renders a spec into a file under a `WorkloadArtifactFormatId` the renderer declares. `IsSelfContained` says an operator can run the workload from that file alone; the managed-to-manual takeover hands over exactly the self-contained formats. |

## Logs of one replica

`GetRecentLogsAsync` has an overload that names a replica, by the name the replica has as its own host name. A
provider that runs one replica implements nothing: the default reads as the other overload when no replica is named,
and returns no lines when one is. A provider with named replicas overrides it, fills `WorkloadLogs.Replica` with the
name of the replica it read, also when that replica has printed nothing, and returns `WorkloadLogs.Empty()` for a name
that is none of the workload's replicas. A decorator around a provider forwards both overloads; one that leaves out
the new one answers from the default instead of the provider it wraps.

## Batched status reads

A reconcile pass reads status for the whole fleet in one go when the provider says it can. Set
`ReadsStatusInBatches = true` and override `GetStatusesAsync(IReadOnlyList<WorkloadRef>, CancellationToken)`, a default
interface method. If both are left alone, the SPI loops the single read. The Kubernetes and Docker providers both read
the fleet in batches.

The answers live in a single-use cache bounded by `Workloads:Reconciler:FleetStatusFreshnessSeconds` (default 15), so
the read a drive makes after applying a spec still reaches the runtime.

## Testing a provider

Reference `Reeve.Workloads.Testing` and `Reeve.Workloads.DeploymentFixtures` from your test project: the first
gives the in-memory provider to compare behaviour against, the second gives manifest builders and
`UpdatePipelineConformance`, which checks the update pipeline a composition produces. Compose your provider the way
`tests/Reeve.Workloads.ThirdPartyProvider.Tests` composes the Nomad one, and assert on `FindMissingHostPorts()` and
the provider registry rather than on internal types.
