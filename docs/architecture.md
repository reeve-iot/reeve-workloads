# Architecture

A short overview for a developer deciding whether and how to host the engine, or getting oriented before a
contribution. How to wire a host is in [host setup](operations/host-setup.md), and every setting is in
[configuration](operations/configuration.md).

## What the library does

`Reeve.Workloads.*` is the workload engine of [Reeve](https://github.com/reeve-iot/reeve), shipped as NuGet packages so
that any .NET host can run the same reconciler, providers and deployment manifest. A plugin declares the sidecar
workloads it needs in a `deployment` manifest. The engine turns each declared workload into a running container or
Kubernetes object, keeps it matching its desired spec, moves it between releases through a reversible update
pipeline, and tears it down while keeping its data.

The library owns the mechanism and none of the host's vocabulary. Whether a workload may run, which plugin it belongs
to, how a workload proves it is alive and where credentials are stored are the host's answers, supplied through ports
(interfaces the host implements). The host's API, UI, plugin catalogue and consent decisions are not part of the
library.

```text
host
  └─ composes Reeve.Workloads.* through AddReeveWorkloads(...)
       ├─ Core engine ─── Reeve.Pipeline (update stages)
       ├─ providers ───── Docker daemon / Kubernetes API / an operator applying artifacts by hand
       └─ EF Core stores ─ PostgreSQL (advisory locks for leader election)
```

## Packages

| Package | Responsibility |
| --- | --- |
| `Reeve.Workloads.Abstractions` | The vocabulary: entities, the deployment manifest contract, wire contracts, the ports a host implements and the provider interface. |
| `Reeve.Workloads.DependencyInjection` | `AddReeveWorkloads`, the builder every package registers through, and the host-port audit. |
| `Reeve.Workloads.Domain` | Pure rules: desired-spec resolution, parameters, privilege requirements, deployment diffs, resource naming. |
| `Reeve.Workloads.Manifest` | The deployment-manifest parser and the path policy. |
| `Reeve.Workloads.Core` | The engine: reconciliation, health gating, the update pipeline, operator actions and the runner that elects a leader. |
| `Reeve.Workloads.Providers.Docker`, `.Kubernetes`, `.Manual` | One provider each. |
| `Reeve.Workloads.EntityFrameworkCore` | The `DbContext`, repositories and library-owned migrations. |
| `Reeve.Workloads.EntityFrameworkCore.PostgreSql` | PostgreSQL conventions and migrations, and the advisory-lock leader election. |
| `Reeve.Workloads.DeploymentFixtures`, `Reeve.Workloads.Testing` | Manifest builders, an update-pipeline conformance check and an in-memory provider for a host's tests. |

Dependencies point inward. Abstractions references only `Reeve.Pipeline` (the stage engine behind updates), because the
stage interface is on its public surface. Domain and Manifest build on Abstractions. Core references Abstractions,
Domain, Manifest and DependencyInjection. The three providers and the EF Core package reference Core. The PostgreSQL
package builds on the EF Core package. A host references only the providers it ships.

## The host and the library

A host composes the engine in a few calls and then starts it:

```csharp
services.AddDataProtection();

services.AddReeveWorkloads(configuration, ports => ports
        .Use<IWorkloadGroupManifestSource, MyManifestSource>(ServiceLifetime.Scoped)
        .Use<IWorkloadOrchestratorSettingsSource, MySettingsSource>(ServiceLifetime.Scoped))
    .AddEngine()
    .AddEntityFrameworkStores(o => o.UseNpgsql(connectionString))
    .AddPostgreSqlLeaderElection()
    .AddDockerProvider()
    .ValidateHostPorts();

await app.Services.RunReeveWorkloadsAsync();
```

The host must implement a small set of ports that have no default: the manifest source, the orchestrator settings
source, ASP.NET Core Data Protection and, for the Manual provider, a liveness port. `ValidateHostPorts` fails the boot
when one is missing. Everything else has a library default, and `FindHostPortsOnLibraryDefaults` shows which defaults
a host still stands on. Optional seams let a host report health and rollout evidence, issue credentials, add bootstrap
values to workload environments, record audit entries, add its own update stages and share a cluster bus between
replicas. See [host setup](operations/host-setup.md) for the list.

The library registers its own hosting. `RunReeveWorkloadsAsync` migrates the `workloads` schema (unless told not to)
and starts a runner. A host that composes the engine and never calls it is stopped by a start guard.

The library does not judge consent. It runs what the host installed, holds what the host withdrew, and refuses a write
whose privilege requirements changed since the host looked at them. The host reads the requirements, shows them to its
operator and passes back the fingerprint it read.

## The deployment manifest and the desired spec

A plugin's `deployment` manifest is a closed, versioned schema: workloads (image, ports, volumes, devices, health,
resources), parameters the operator can set, and the privileges the workload asks for. The parser rejects anything it
does not know and validates every string that ends up in a generated artifact. Product images can be named by a
`component` slug that the host maps to a concrete image through `Workloads:ProductImages`. Host-specific content goes
into namespaced `extensions`, which the library carries verbatim.

The engine never deploys a manifest directly. It first resolves a provider-neutral desired spec from the manifest
version the module recorded, the operator's parameter values and the bootstrap values the host supplies. Resolution
decides the network mode, device mounts, volume sizes, environment and secrets, and refuses a spec that cannot work
(a missing image configuration, a bad quantity, an unresolved secret reference).

The spec hash is a SHA-256 over the parts of the spec that change what runs. It is the drift signal: the hash of the
last successful apply is stored on the row, and a different desired hash means the workload must be applied again. A
failed apply leaves the stored hash alone. Labels, the storage-class default, the restart nonce, the deploying app
version and environment entries a host marks as unhashed are left out, so ordinary operations do not look like drift.
What the hash covers is a compatibility contract: changing it would re-apply every workload in the fleet. The hash
also carries a security-baseline version; it is raised, on purpose, when the hardening the providers render around a
spec changes, so that no workload keeps running under the weaker baseline. A workload under `http` health also carries
an HTTP-probe baseline, raised when the way the providers render its probes changes, and an identity-label baseline,
raised when the stable labels below change. Labels are not hashed, so the baseline is what re-applies every workload
once, and only once, after an upgrade that adds a label. A workload with volumes also carries a volume-label baseline,
raised when the labels that only a volume claim carries change. A workload rendered as a Deployment with more than one
replica also carries a replica-spread baseline, raised when the host spread below changes.

### Network mode and attachments

A manifest declares attachment slots as `networkAttachment` parameters listed under `network.attachments`. The mode
and the attachments resolve in one place:

- `network.mode` is what the stored or submitted parameter says. Left out, it is `hostNetwork` for a manifest that
  declares `hostNetwork` and `cluster` for any other.
- Only `operatorNetwork` attaches networks: the names of the reserved `network.attachments` parameter followed by the
  filled slots, without duplicates, at most 8. `operatorNetwork` with no name in the reserved parameter and no filled
  slot is refused. The slot values are checked against the name grammar (and the RFC 1123 form where a provider asks
  for it) only where they are applied.
- Under `cluster` or `hostNetwork` nothing is attached. A filled slot under either is not an error, because instances
  store the mode their form submitted: the deployment carries a feature degradation that names the slot and the mode
  and tells the operator to set `network.mode` to `operatorNetwork` to attach it. A value in the reserved
  `network.attachments` parameter under another mode is dropped.

`WorkloadNetworkAttachments.Resolve(manifest, resolvedParameters)` returns the names that will be applied, in order,
and an empty list under any other mode. A host that pins the attachments it accepted pins that list, because the
reconcile compares the pin with the names the deployment applies, slots included. The requirements a host judges for
consent carry the same mode.

### Stable labels and network policy

Every object the Kubernetes provider creates for a workload (the pod template, the Deployment, DaemonSet or scan
Jobs, the Services and the PersistentVolumeClaims) carries:

| Label | Value |
| --- | --- |
| `reeve-iot.dev/workload` | the manifest workload id, for example `media-plane` |
| `reeve-iot.dev/module` | the id of the module the workload belongs to, for example `com.reeve.media` |

Letters, digits, `.`, `_` and `-` of an id are kept as they are, every other character becomes `-`, and the value
starts and ends with a letter or digit, so `com.reeve.gateway` and `matter_adapter` stay readable. Only a value over
63 characters is shortened, with a hash of the whole id as suffix. A value is always a legal label value and is the
same on every redeploy.

A PersistentVolumeClaim also carries `reeve-iot.dev/volume` (the manifest volume id) and `reeve-iot.dev/criticality`.
Together with the two labels above they say which data a claim holds when the database that created it is gone.

A workload id is unique only within its module, so `reeve-iot.dev/workload` identifies a workload only together with
`reeve-iot.dev/module`; a selector that names the workload alone also matches a workload of the same id in another
module. `reeve-iot.dev/workload-instance` still changes with each deployment and stays the key of adoption, drift and
teardown; the selectors of Deployments and Services use it alone. Select by both stable labels in network policies:

```yaml
apiVersion: cilium.io/v2
kind: CiliumNetworkPolicy
metadata:
  name: media-plane-egress
spec:
  endpointSelector:
    matchLabels:
      reeve-iot.dev/module: com.reeve.media
      reeve-iot.dev/workload: media-plane
  egress:
    - toEntities: [world]
```

```yaml
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: media-plane-ingress
spec:
  podSelector:
    matchLabels:
      reeve-iot.dev/module: com.reeve.media
      reeve-iot.dev/workload: media-plane
  ingress:
    - from:
        - podSelector:
            matchLabels:
              reeve-iot.dev/module: com.reeve.gateway
              reeve-iot.dev/workload: gateway
```

The labels name what the library created; they are not a security boundary of their own. Anyone who can create or
relabel pods in the namespace can carry the same labels, so a network policy built on them is only as strong as the
Kubernetes access control that decides who may do that.

Docker containers carry the same ids under `dev.reeve-iot.workload-id` and `dev.reeve-iot.plugin-type-id`, which are
the raw, unsanitised ids.

## Reconciliation

Each workload instance is a database row with a lifecycle state (for example `Deploying`, `Healthy`, `Degraded`,
`Failed`, `PendingConfiguration`, `ExternallyManaged`, `Terminating`). The reconciler converges a row to its desired
spec. A pass runs on a periodic schedule (`StatusResyncSeconds`), when the provider's watch reports a change and when
a write nudges the leader. A queue deduplicates triggers, backs off failing instances with jitter, and by default lets
one instance settle after an apply at a time, so a fleet-wide change rolls instead of restarting everything.

A pass resolves the desired spec, applies it when it differs from the last applied hash, reads the runtime status and
then waits for the instance to become healthy within a bound. An instance can wait in `PendingConfiguration` for
required parameters, hold while the provider is unreachable, and is reported `Degraded` when a deploy is not ready after
`DeployStalledAfterSeconds`. A multi-replica workload whose rollout is current but has only some replicas ready counts
as not ready yet: it stays `Deploying` until the stall bound, and once it has been healthy it is `Degraded` with the
reason `HealthLost`; the message says how many replicas are ready. An update's health gate likewise passes only when
every replica is ready, for the new version and for a rollback alike.

When Kubernetes refuses to create the pod of a Deployment (Pod Security, a quota, an admission webhook) and no pod
exists, the instance is at once `Degraded` with the reason `HealthLost` and the cluster's message. Kubernetes keeps
retrying, so an update's health gate waits for the pod until its ordinary timeout and only then fails, with that message.
Nothing is deleted or applied again because of a refusal, and once a pod exists the instance returns to `Deploying` or
`Healthy` by itself. After the stall time, or if it had been healthy before, it stays `Degraded` until the pod is ready. The pauses between retries
grow to many minutes; a restart does not have to wait, because it changes the pod template, while a redeploy of an
unchanged spec does not. The message is read from the ReplicaSet of the current pod template, so a refusal left by an
earlier version does not count, and it stays the first one while creation keeps failing, even if the cause changes.
Without the permission to list ReplicaSets the instance stays not ready, and the message that names the permission shows
once the deploy stalls, or at once for a workload that had been healthy. A DaemonSet has no ReplicaSet and no condition
that reports a refusal, so its instance stays not ready and the refusal is in its recent events. Reads that fail never count as "nothing there": the engine holds, refuses or reports, and
never applies or tears down on missing evidence.

Health is the provider's readiness, optionally combined with evidence from the host (a health contributor) and, during
an update, a rollout certifier. Under `container` health the provider's readiness is that the container runs. Under
`http` health it is what the workload's own HTTP endpoints answer: the manifest names a port and a `livenessPath`, a
`readinessPath` or both, and the provider has the runtime probe them. Kubernetes renders them as kubelet probes. A
provider that cannot probe, such as Docker, gets the mode replaced by `container` health, and the factory records a
`health.http` degradation. The HTTP probe a host health mode carries is the host's to observe, and no provider renders
it. The Repairs scanner turns stuck, crash-looping and parked workloads into issues for the
host to show.

## Updates

An update moves all workloads of one plugin instance from one release to another as a pipeline of reversible stages,
persisted as an update intent so that any replica can continue it after a failover. The stages are: parameters
(verify and snapshot the current values), sidecar (apply each new spec beside the running one), operator redeploy
(Manual provider only; waits until the operator has deployed the new artifacts), health gate, commit version and
commit parameters. A host can add its own stages after commit version and before commit parameters, for example to
reload a plugin.

The health gate certifies the hash the provider actually applied. It waits `HealthGateTimeout` for the new workloads to
become healthy (image pulls and spans where the provider or host evidence is unavailable do not count) and gives up at
`HealthGateMaximumWait`. If a stage fails or the gate times out, the stages unwind in reverse: the workloads the update
added are removed, the previous specs are re-applied and the old version must come back healthy within
`RollbackTimeout`. A rollback that cannot complete is left for a human as `RollbackFailed`.

Commit parameters cannot be undone. Once it is entered the walk only goes forward, an abandon is refused, and the
workloads the new release drops are torn down with their data kept. Before that point an operator can abandon an
update, including one parked on a Manual workload.

Finished updates older than `Workloads:UpdateHistory:RetentionDays` are deleted with their steps. The newest update of
each instance is kept, as is every member of a cohort that still has an unfinished member. Because older updates are
deleted, an instance's update history and the lookup by intent id reach back only as far as the retention
([settings](operations/configuration.md#workloadsupdatehistory)).

## Operator actions

The host calls the engine's services for the operator's commands. Install records the module and creates one row per
workload; a new row waits in `PendingConfiguration` until its required values resolve. Parameter edits, resource
limits and volume resizes change the desired spec, and restart and redeploy re-apply it, all through the reconciler.
Restoring an install can reattach a retained volume of the same plugin.

On Kubernetes, adoption takes over objects that no managed workload of this database owns. A workload labelled
`reeve-iot.dev/managed-by: operator` keeps running and becomes managed. Any other workload of another installation,
which is what an earlier database leaves behind, cannot be run by any instance here: its objects are removed, its claims
are kept, relabelled and recorded as retained volumes, and an install of the same plugin can then restore them.

An adoption is refused before anything is touched when a claim's labels do not name its module, workload, volume and
criticality, when one of those labels was shortened, when the claim is being deleted, and when its name is not one the
Kubernetes provider gives, as with a manifest of the Manual provider. A claim gets its volume label at the first apply by a build that knows the label. Adopt
only when the other installation is gone: a live one recreates its workload.

Uninstall marks each row `Terminating` and the leader finishes it: credentials are revoked, the runtime is torn
down, retained volumes are recorded and only then is the row deleted. A failing step keeps the row `Terminating` and is
retried. An uninstall that deletes the data deletes the workload's volumes, including one it restored; on the
Manual provider the operator deletes them. A volume retained at uninstall is kept until an operator purges it; the
engine never deletes one on its own, and only raises an informational alert for old ones. If a teardown can never
complete, an operator can forget the row, which deletes it without calling the provider and reports what was left
behind.

A workload can be handed to the operator and back (a switch to manual and back), and the host can hold a workload,
which revokes its credential and stops its runtime.

## Persistence

The engine keeps its state in its own PostgreSQL schema, `workloads`, with its own migration history table. The
library owns the migrations: `RunReeveWorkloadsAsync` applies them, or a host generates an idempotent script and
applies it itself. Typed documents (parameters, specs, update intents) are stored as `jsonb`. Races between replicas
are decided by a version token on the instance rows and by unique indexes, for example one active update intent per
instance, not by application checks. Schema changes are expand/contract, so two adjacent releases can run side by side
during a rolling restart. See [database and upgrades](operations/database-and-upgrades.md).

Workload parameters are stored in the instance row. Password parameters are encrypted with ASP.NET Core Data
Protection (stored with an `enc:v1:` prefix), or are opaque `ref:` references that the host resolves. Only
desired-spec construction decrypts or resolves values.

## Leader election and replicas

The engine's background units run on one replica at a time: the reconciler, the provider watch, the update walk, the
retained-volume scan, the Repairs scanner and the update-history sweep. A runner contends for leadership, starts the
units in order while it leads and stops them in reverse order when leadership is lost or the host shuts down. Only then
does it resign.

The default election always wins, which is correct for one replica only. `AddPostgreSqlLeaderElection` uses a
PostgreSQL session advisory lock, so a replica that dies releases it with its session. The connection must be pinned to
one database session, and failover after a lost node depends on the server's TCP keepalive settings; see
[configuration](operations/configuration.md#running-more-than-one-replica).

Every replica serves reads and accepts operator commands. A write nudges the leader through the host's cluster bus and
directly in the local process. The reconcile queue deduplicates the nudges. Every provider call has a deadline and a
metric.

## Providers

A provider turns a desired spec into a runtime and reports its status. Providers are ordinary packages that register
`IWorkloadProvider`, so a third party can ship one ([writing a provider](writing-a-provider.md)). A workload is bound to
one provider, and the settings choose where new installs land.

- **Docker** runs workloads as containers on one daemon, so it belongs to a single host replica. It attaches
  workloads to one network, mounts persistent storage as named volumes, hands volumes to the volume group with a
  short-lived helper container, and attaches operator networks in declared order. A scan-per-node workload runs once,
  because the one host is every node: an operator-triggered scan starts one run-once container (restart policy `no`),
  labelled with the run id, and replaces the container of the previous run. The container's exit code decides the run:
  a non-zero exit, a container that died, or a run that is still going after five minutes (the deadline of a Kubernetes
  scan Job, enforced when the status is read or the run is applied again) records the host, named as the daemon names
  itself, as a node that contributed no results. A scan workload without a pending run removes the containers of the
  kind it replaced and keeps the last run's container for its status. The container is removed with the instance. Per-node workloads, operator ConfigMap mounts, `unsupportedPodPatch`, HTTP
  health checks, external Services and device-plugin resources fall back as [provider features](#provider-features)
  describe. Registry credentials are never sent to a
  loopback registry.
- **Kubernetes** applies Secrets, a Deployment, DaemonSet or scan Jobs and a Service with server-side apply, creates
  PersistentVolumeClaims once and only grows them, and watches them by label. Every container gets a hardened security
  context. Under `http` health the workload container gets an `httpGet` liveness probe for the `livenessPath` and a
  readiness probe for the `readinessPath`, with the kubelet's default timings. A pod with a `readinessPath` counts as
  ready only once that path answers; one with only a `livenessPath` is ready when its container starts. A
  `livenessPath` also gets a startup probe on the same path that gives the workload five minutes to answer before
  the liveness probe may restart it. The kubelet probes the pod's cluster address, so a workload on an operator network
  must listen on the probe port there too, not only on its attachment. An `unsupportedPodPatch` may not change or
  remove these probes. A `scan-per-node` workload runs to completion and may not declare `http` health.
  A Deployment or DaemonSet counts as ready only once its controller has observed the applied generation and every
  desired pod runs the current revision with none of an older one left, so the readiness of the pods an apply
  replaces never stands in for the new ones. A `service` workload runs as many replicas as the reserved
  `workload.replicas` parameter asks, from 1 to 20 and 1 by default. One replica rolls with `Recreate`, so two pods
  never hold its device or volume at once; more roll with `RollingUpdate` (`maxSurge: 1`, `maxUnavailable: 0`), so
  the workload keeps serving during an update. The count is part of the spec hash the pods carry, so changing it
  replaces every pod: in a rolling update above one replica, and with a short stop when the count goes down to one.
  Once the rollout is current, a pod that fails beside a ready replica does not fail the workload: it serves, and
  the instance waits or is `Degraded` until every replica is ready. It fails when no replica is ready and a pod fails,
  and during a rollout a failing new pod fails it even while old pods still serve. A suspend scales the Deployment to zero and a resume back to the
  count it was rendered with. The scale is a merge patch under the provider's field manager; a later apply that
  conflicts only with that manager's own update takes the fields back with force. An `unsupportedPodPatch` may not
  change or remove the replica count, the strategy and its rolling limits, or the replica-count annotation a resume
  reads. It connects in-cluster or through a self-contained remote kubeconfig, and it can adopt existing objects
  after disaster recovery (see [operator actions](#operator-actions)).
  A log read takes the newest pod of the workload, or the pod the caller names, and says which pod it read. A name
  that is no pod of the workload reads nothing. The pod name is also the pod's host name, except on the host network,
  where the host name is the node's.
  Volumes can grow but never shrink, and a workload that binds a device runs privileged. A device-plugin resource
  is granted as a container limit of one instead, without privileged mode.
- **Manual** creates nothing. The operator deploys from rendered artifacts (Compose, Kubernetes manifests, Helm values),
  and the host's liveness port says whether anything is running. Under `http` health the Kubernetes manifest carries
  the same probes as the Kubernetes provider, Helm values carry them as `livenessProbe`, `readinessProbe` and
  `startupProbe` with a note that the chart must wire them, and Compose emits no `healthcheck:` (it would run inside the container, with a
  client Reeve cannot know the image ships) and names the probe in a note instead. Nothing live reads as `Pending`, never as failed or
  absent, and an update parks until the operator redeploys.

### Provider features

Not every provider can do everything a manifest asks. Each provider declares its support for a closed catalog of
features in `WorkloadProviderDescriptor.Features`: `unsupported`, `supported` or `dependsOnInstallation`. The last means
the provider can do it where the installation has what it needs, such as Multus for operator networks on Kubernetes;
such a feature is rendered as requested. `WorkloadProviderInfo.Features` in the settings response reports every
provider's map by wire name.

A feature the provider does not support never stops a deployment. The spec factory applies the fallback below to the
desired spec and records why in `WorkloadDesiredSpec.Degradations`. The operator's value stays stored, so the workload
gets the feature back on a provider that has it. A provider refuses a workload only when it cannot run without the
thing.

Each feature has a fixed weight that says what the fallback costs. `none` and `performance` are calm: everything the
workload declared runs, only with less capacity or a looser bound, and the preflight passes. `functional` means part of
the workload does not run, and `security` that it runs less isolated than asked; the preflight warns on both.

| Feature | Fallback | Weight | Not supported by |
| --- | --- | --- | --- |
| `workload.perNode` | One instance on the single host | none | Docker |
| `workload.scanPerNode` | The scan is skipped; the instance is `Healthy` and says so, and a scan run is refused | functional | a provider of your own that lacks it |
| `workload.replicas` | One replica | performance | Docker |
| `resources.cpuRequest` | Only the CPU limit applies | performance | Docker |
| `placement.nodeSelector` | The selector is ignored | none | Docker |
| `network.hostPort` | The port is not published on the host | functional | Kubernetes, Manual |
| `network.operatorNetworks` | The instance is parked | functional | a provider of your own that lacks it |
| `network.externalService` | No Service publishes the external ports | functional | Docker, Manual |
| `security.userNamespace` | The workload runs without a user namespace | security | Docker, Manual |
| `security.appArmor` | The runtime's default profile | security | Manual |
| `storage.sizedVolumes` | The volume has no size limit | none | Docker |
| `storage.storageClass` | The provider's default storage | none | Docker |
| `storage.diskScratch` | The scratch directory has no size bound | none | Docker |
| `config.configMapMounts` | The mount is skipped | functional | Docker |
| `health.http` | Health follows the container's state | none | Docker |
| `escape.podPatch` | The patch is skipped | functional | Docker |
| `privileges.deviceResources` | No device-plugin resource is requested | functional | Docker, Manual |
| `resources.unbounded` | The provider fills small defaults where the namespace requires them | performance | recorded by Kubernetes only |

A `service` workload with more than one replica on Kubernetes carries one soft spread over hosts: `maxSkew: 1`,
`topologyKey: kubernetes.io/hostname`, `whenUnsatisfiable: ScheduleAnyway`, selecting its own pods by the
`reeve-iot.dev/workload-instance` label the Deployment selects on and by `matchLabelKeys: [pod-template-hash]`, so
during a rollout each revision spreads on its own. `matchLabelKeys` needs Kubernetes 1.27 or newer; an older API
server drops the field, and the spread then counts pods across revisions. It never pins: the scheduler still places every
replica when the nodes cannot take an even spread, and it adds no node selector or affinity. One replica carries no
spread, nor does a `per-node` or `scan-per-node` workload. The Helm values carry the same constraint as
`topologySpreadConstraints`. The rendered spread comes from the replica count. A publisher's `unsupportedPodPatch` may
add or replace spread constraints, and a hard (`DoNotSchedule`) constraint on a node label only narrows where the
workload's own pods can run.

A workload also runs one replica, whatever `workload.replicas` asks and whatever the provider, when it mounts a volume
(a claim is `ReadWriteOnce`, so a second pod could not mount it), binds a device or runs on the host network (a second
pod on the node would need the same ports), and when its `unsupportedPodPatch` touches the replica count, the
rollout strategy or the replica-count annotation, which a multi-replica Deployment must keep as rendered. The factory
records that as a `workload.replicas` degradation with the reason `persistentVolume`, `devicePassthrough`,
`hostNetwork` or `podPatch`. A stored value outside 1 to
20, which only data written around the resolver can hold, also runs one replica and is reported with the reason
`invalidValue`.

`network.operatorNetworks` and `storage.storageClass` are in the catalog without a fallback the factory applies. An
operator network is an isolation boundary, so an instance whose networks cannot be attached is parked rather than
moved to another network.

On the shipped providers a fallback changes the spec hash only where the provider used to refuse the workload. Where
the provider ignored the value, the spec is unchanged and only the report is added. The engine records the
degradations of an instance whose hash did not change on its next pass. A degradation is reported in three places: the
preflight carries one `feature-degraded:<feature>` check per degradation, a warning when the workload loses function
or isolation and a passing note otherwise, and never a blocking error; `WorkloadInstance.GetDegradations()` returns
those of the instance's last desired spec, which the host projects as `WorkloadInstanceSummary.Degradations`; and an
update intent freezes them with its specs.

Three degradations are decided by the provider when it applies, because they depend on the installation's settings and
on the cluster rather than on the spec. `WorkloadApplyResult.Degradations` carries them, and the engine records them on
the instance next to the spec's own (`WorkloadInstance.RecordApplyDegradations`, kept apart from the spec's entries by a
flag in the stored document, `AtApply`). A later successful apply replaces them and a failed apply leaves them as they
were. They reach the instance after the apply, the preflight shows the first and the third in advance, and the update
orchestrator records those of a sidecar's apply too.

- The Kubernetes provider's `allowUnsupportedOverrides` is off and the workload declares an `unsupportedPodPatch`: the
  pod is rendered without the patch, and `escape.podPatch` is recorded with the reason `installationSetting`. A change
  of the setting takes effect when the workload is next applied, not at once.
- The patch is allowed but would grant more than the spec resolved (it fails the re-validation against the security
  baseline): the unpatched pod is applied and `escape.podPatch` is recorded with the reason `escalation`, naming the
  violations. A patch that is not valid RFC 6902, or cannot be applied to the pod, still rejects the workload.
- The namespace has a `ResourceQuota` that tracks CPU or memory (`requests.cpu`, `requests.memory`, `limits.cpu`,
  `limits.memory`, or the short `cpu` and `memory`, which count as requests) and the workload declares no value for a
  tracked resource. A tracked resource is covered when the workload declares it (a declared limit covers the request the
  cluster derives from it) or a `LimitRange` of type `Container` in the namespace has a `default` (limits) or a
  `defaultRequest` (requests) for it. The provider fills only the uncovered ones, in every container and init
  container of the pod: requests `10m` CPU and `32Mi` memory, limits `1` CPU and `1Gi` memory. A limit is capped at the
  room the tightest quota has left, and is never below the pod's request. The room is the quota's hard value minus what
  is used, plus what the instance's own pods already use (they are counted in `used`, so a re-apply must not see them
  as taken), divided by the pods that share it: the replicas plus the surge pod for a service, the ready nodes for a scan
  (the preflight counts the same ready nodes the apply will), and one for any other workload. The room of a `per-node` workload is not shared
  between its nodes: a quota that is tight for the number of nodes can still reject the pods of the later nodes. A
  quota that tracks only limits also gets the default request for the resource the workload declares no request for,
  and a `LimitRange` `default` without a `defaultRequest` covers the request too. The apply records `resources.unbounded` with the reason `resourceQuota`, naming the
  quotas and the values. When the room left is below what the pod needs (the request, or any amount for a limit), the
  pod would not be admitted: the apply is rejected, and the preflight fails with an error that names the quota, the
  resource and the room left, so the operator can raise the quota or set the workload's resources. Quotas with scopes
  are treated as applying. The values are fixed when the workload is applied; the provider reads the quota again only at
  the next apply and does not change them in between. When the quotas cannot be read, the workload is applied as declared. The preflight reports the fill
  as a passing `feature-degraded:resources.unbounded` check.

### Publishing ports outside

A manifest marks the ports that are meant to be reached from outside with `"external": true`; the others stay on the
provider's own network. A workload with at least one such port gets the reserved `network.externalService`
parameter, which the operator sets and a manifest may not default:

| Value | Docker | Kubernetes | Manual |
| --- | --- | --- | --- |
| `none` (default) | Nothing is published | Nothing is published | Nothing is published |
| `host` | Each external port is published on the same number on every host interface | Falls back as `network.hostPort` | Falls back as `network.hostPort` |
| `nodePort`, `loadBalancer` | Falls back as `network.externalService` | A second Service, `{resourceName}-external`, of that type | Falls back as `network.externalService` |

The second Service holds only the external ports, each on its own number (`port` equals `targetPort`), because a
workload that announces its address to clients names the port it listens on. The ClusterIP Service keeps every port.
`network.loadBalancerIP` (with `loadBalancer` only, an IP address in its plain form, without brackets or a port),
`network.externalTrafficPolicy` (`Cluster` or `Local`) and `network.serviceAnnotations` (`key=value` pairs separated
by commas, so a value cannot hold a comma) shape that Service. A choice that does not use one leaves it out and does
not check it, so switching back to `none` needs no cleanup. `host` together with a `port.{name}.hostPort` on an
external port is refused: one names the host port, the other derives it. A port marked external moves the spec hash
only once a Service publishes it; changing the choice or any of these values then applies the workload again, which
replaces its pods. A `scan-per-node` workload and an unnamed port may not be external.
On every apply Kubernetes deletes the Services that carry the instance's and this installation's labels and that
the render no longer names, so switching back to `none` removes the external one.

### Device-plugin resources

`privileges.deviceResources` lists slots, each naming a text parameter in which the operator enters the extended
resource of a device plugin, such as `gpu.intel.com/i915`. A manifest may not default it. The name must carry a
domain, may not contain `kubernetes.io/`, may not start with `requests.`, and `requests.<name>` must also be a valid
key (Kubernetes' quota name for it), so `cpu`, `memory` and `hugepages-*` are refused. Kubernetes puts a limit
of one on the workload container for each, without privileged mode, and the scheduler places the pod on a node whose
device plugin advertises it. An `unsupportedPodPatch` may keep exactly one of each on that container and may ask for
no other extended resource. Docker and Manual request nothing and report it.

## Security model

- Privileges are declared in the manifest, resolved for the chosen provider, and compared with what the operator
  accepted. A change that widens them (a new device or device-plugin resource, host network, a patch body, more
  privileged mode) escalates and needs a new decision. Consent itself belongs to the host; the library only refuses a write whose requirements moved.
- The manifest parser is a closed grammar. Host paths must stay under `/sys`, `/proc`, `/run` or `/var/run`, or at or
  under `/dev/serial` or `/dev/dri`. Device paths must be under `/dev`. Neither may name a container-runtime socket or
  escape with `..`. Image references must be pinned by digest unless the settings allow otherwise.
- Password parameters are encrypted at rest, secrets reach workloads as Secrets or per-instance material and never as
  literals in the spec or its hash, and credentials are never logged. A host that issues workload credentials has
  them revoked before teardown, on hold and on uninstall.
- The user a container runs as is the operator's decision. The reserved `security.runAsUser` and
  `security.runAsGroup` parameters set it on every provider, and `security.fsGroup` names the group that owns the
  workload's volumes. A manifest only suggests: `privileges.runAsRoot` suggests user 0 and `privileges.fsGroup` a
  group, and both apply until the operator sets another value. A manifest can instead declare one of these parameters
  with a default and `required: true`. The host then offers the default in its form, and the workload waits in
  `PendingConfiguration` until the operator enters a value. With no user set, a container runs as the user its image
  names, which may be root; no provider reads the image to decide. Kubernetes sets `runAsNonRoot` only together with
  a non-zero user. Docker and Compose set a group only together with a user, so a group alone is refused at
  resolution. Docker containers and Compose services always run with `no-new-privileges`. The `fsGroup` helper runs a
  pinned busybox image, never the workload's image. It runs before the Docker provider creates the container, so a failure
  leaves the running version alone, and again between create and start: creating a container gives an empty volume the
  owner, the mode and the files of the image's directory at the mount path, and the second run hands those to the group
  too. The setgid bit on a volume's root marks it as handed over, and a run skips a marked volume. The second run skips it
  only when the container being replaced ran the same image as the same user: files that another user wrote, up to the
  moment its container stopped, may not be writable by the group, and another image can give the same user name another
  uid. A run clears the mark before it walks a volume and sets it at the end, so the next run repeats an interrupted walk.
  The helper runs as root with the volume group as its primary group, because the kernel clears the setgid bit when a
  process outside the group sets it without `CAP_FSETID`.
- The reserved `security.readOnlyRootFilesystem` parameter, off by default, makes a container's root filesystem
  read-only on every provider. A manifest may suggest it with a `true` default; the operator's value decides. A workload
  that needs somewhere to write besides its volumes declares `scratch` directories: each has a mount path, a size and an
  optional `medium`, `memory` (the default) or `disk`. A memory directory is backed by memory: Docker and Compose mount
  a `tmpfs` bounded by the size, which starts empty with every new container, and Kubernetes mounts an `emptyDir` with
  `medium: Memory` and that size as its `sizeLimit`; it starts empty with every new pod and keeps its contents when the
  container restarts inside the same pod. It counts against the container's memory. A `disk` directory is an `emptyDir`
  without a medium on the node's disk, with the size as its `sizeLimit`, and counts against the pod's ephemeral storage.
  Docker has no bounded directory on disk, so the Docker provider mounts a `disk` directory as an anonymous volume per
  container without the bound, removed together with the container (every removal of a workload container passes
  `v=true`; named volumes stay), empty whatever the image has at that path, and made writable by any user, as an
  `emptyDir` is, by a short-lived helper container that mounts only those volumes and sets mode 1777 before the workload
  starts, for every container, root or not; a daemon that does not have the helper image and cannot pull it refuses the
  apply, naming the image. The factory records a `storage.diskScratch` degradation of weight none that names the
  directories. The Compose artifact mounts it the same way and says so in its notes: Compose keeps an anonymous volume
  across `up` recreation unless `-V` is passed, and `down -v` removes it. Changing the medium changes the spec hash, so
  it redeploys; a directory that does not name a medium hashes as before.
- Added capabilities come from a closed list: `NET_ADMIN`, `NET_RAW`, `SYS_ADMIN`, `NET_BIND_SERVICE`, `SETUID` and
  `SETGID`. Docker containers, Compose services and Kubernetes containers drop all capabilities and add back only the
  consented ones. `SETUID` and `SETGID` are for a workload that starts as root and runs its other processes as an
  unprivileged user, so the parser refuses them without `privileges.runAsRoot`. A root process that holds them can
  take any user or group ID, and without a user namespace those IDs are the node's: toward a host path or socket it
  is given, it can act as any user on the node. `no-new-privileges` (Kubernetes: `allowPrivilegeEscalation: false`
  unless the container runs privileged) stays on, so a process that gave up root cannot regain it through a setuid
  binary or file capabilities. Kubernetes Pod Security Admission allows both at `baseline`, not at `restricted`, and
  the preflight says so.
- A container runs under the container runtime's default AppArmor profile, or under the node profile the operator
  names in the reserved `security.appArmorProfile` parameter on Docker and Kubernetes. On Manual the value stays
  stored and the runtime's default applies, which is reported as a degradation. Reeve neither writes nor reads
  the profile: loading it on the node, and what it allows, is the operator's. Because Reeve cannot see what a profile
  allows, a new or different profile is an escalation in the privilege requirements, and dropping it a narrowing. A
  manifest cannot give the parameter a default, `unconfined` is refused, and a Kubernetes patch may name no node
  profile other than the operator's.
- Node-local state bind-mounts only the fixed directory `{NodeStateRoot}/{pluginTypeId}/{workloadId}`, at the same
  path in the container. The manifest's `subdir` is resolved inside the container, so a symlink planted in the state
  directory cannot move the mount on the node.
- A `ref:` password reference is resolved only when the operator entered it. A manifest default that starts with
  `ref:` or `enc:v1:` is refused by the parser, and one that reaches the resolver anyway fails closed.
- An `operatorNetwork` workload applies only against an accepted attachment pin; a missing pin parks it.
- Kubernetes workloads get a hardened baseline, and a raw pod patch is allowed only when the settings enable it, then
  re-validated against that baseline. Pods mount no ServiceAccount token and get no service links, and a patch must
  keep both off. Patched capabilities are compared case-insensitively and without a `CAP_` prefix. A remote kubeconfig that skips TLS verification, relies on files or runs an
  external credential process is refused.
- Where evidence is missing the engine fails closed: an unreadable document or cluster is never read as "nothing
  there".

## Contracts

`contracts/wire-shape.json` records the JSON shape of every wire contract and `contracts/api-surface.txt` the public
.NET surface of every package. Both are generated and checked locally before a change that touches them; see
[CONTRIBUTING](../CONTRIBUTING.md#local-checks). Namespaces name the package that ships them, except
`Reeve.Workloads.DependencyInjection`, which every package contributes its registration method to.
