# Changelog

All notable changes to this project are documented in this file. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows
[Semantic Versioning](https://semver.org/).

## 1.19.0 - 2027-01-01

### Added

- `WorkloadUpdateInitiationRequest.IntentId` and `WorkloadUpdateCohortMember.IntentId`: a host may choose the id of each
  update intent, so it can store it before it starts the update. An empty id or one id on two cohort members throws
  `ArgumentException`; an id an existing intent has is refused with nothing written.

## 1.18.0 - 2026-12-30

### Added

- Settings `Workloads:UpdateHistory:RetentionDays` (90) and `SweepIntervalHours` (24).
- `IWorkloadUpdateIntentRepository.DeleteFinishedBeforeAsync`. A store that does not implement it deletes nothing.
- `WorkloadRef.RestoredVolumeNames`: the volumes a workload took over through a restore, set on a teardown that deletes
  the volumes. A provider whose volumes keep the labels of their first owner deletes them by these names.

### Changed

- Finished updates older than 90 days are deleted daily with their steps. The newest update of each instance,
  unfinished updates and cohorts with an unfinished member are kept. Update history and the lookup by intent id reach
  back only as far as the retention. The first sweep after the upgrade deletes the existing older rows.
- Docker: a volume that already belongs to its volume group (`security.fsGroup`) is no longer walked on every apply. It is
  walked again before a start when the container being replaced ran another image or as another user, or when there is none
  to replace. The first apply after the upgrade walks each such volume once more.

### Fixed

- Docker: the helper that hands volumes to the volume group sets the setgid bit. It ran outside that group, so the kernel
  dropped the bit without an error. New files got the primary group of the process instead of the volume group, and every
  hand-over walked the whole volume, which could reach the 200-second limit on a large one.
- Docker: an uninstall that deletes the data also deletes a volume the workload had restored. A Docker volume keeps the
  labels of the instance that created it, so it was not found, stayed on the disk and was no longer listed. A volume
  left behind this way by an earlier version stays until you delete it by hand.

## 1.17.1 - 2026-12-30

### Fixed

- Docker: a workload with a volume group (`security.fsGroup`) and a non-root user can write a new volume that is mounted
  over a directory its image already has. Creating the container gave the empty volume the owner and mode of that
  directory, so the workload failed with a permission error on its first start and restarted in a loop. The provider now
  hands the volumes to the group again between create and start, which also covers the files the image puts in an empty
  volume. A workload already caught in the loop recovers when it is restarted from the host.
- Docker: the helper that hands volumes to the group no longer fills an empty volume with its own image's files when both
  images have a directory at the mount path.
- A Compose artifact with a volume group names the order that works, in its header and its note: `docker compose create`,
  the hand-over, then `docker compose up`.

## 1.17.0 - 2026-12-29

### Added

- A PersistentVolumeClaim carries the label `reeve-iot.dev/volume` with the manifest volume id.
- `IRetainedVolumeService.RecordAdoptedAsync` records volumes of an instance the database never knew, and
  `AdoptionResult.RemovedObjectNames` names the Deployment, DaemonSet and Services an adoption removed. An implementer
  of `IRetainedVolumeService` provides the new method.
- `AdoptableResource` reports `StorageRequest` and `IsBeingDeleted`.

### Changed

- Adopting the workload of another installation on Kubernetes, which is what a replaced database leaves behind, makes
  its data restorable: the claims are recorded as retained volumes, and an install of the same plugin can restore them.
  The old Deployment, DaemonSet, Jobs, Services and Secrets are now removed instead of relabelled, because no instance
  could run them and they held the volume. An adoption is refused, with nothing changed, when a claim's labels do not
  say which volume it holds, when the claim is being deleted, or when the Kubernetes provider did not create it. Adopting
  a workload labelled `reeve-iot.dev/managed-by: operator` is unchanged.
- The spec hash of a workload with volumes carries a volume-label baseline, so each of them is applied once after the
  upgrade, which restarts it, and on Kubernetes its claims get the new label. Workloads without volumes are not touched.

## 1.16.0 - 2026-12-27

### Added

- `WorkloadStatus.FailureIsRetried` marks a failure the runtime keeps retrying: the reconciler reports the instance
  `Degraded` instead of `Failed`, and an update's health gate waits out its timeout instead of failing at once. A
  provider of your own needs no change.

### Fixed

- Kubernetes reports a Deployment whose pod the cluster refuses to create (Pod Security, an exceeded quota, a rejecting
  admission webhook) with the cluster's message: the provider reports `Failed`, and the instance is at once `Degraded`,
  instead of `Deploying` until the deploy stalls. It can be switched to manual, and recovers without a redeploy once the
  cluster accepts the pod. Its `.stuck` Repairs issue is raised after 15 minutes (`StuckWarningAfterSeconds`) instead of
  at the 10 minute stall. An update whose new pods stay refused fails its health gate at the gate's timeout, with that
  message. DaemonSet workloads are unchanged.
  **Operators:** to get the reason, grant the host's service account `list` on `replicasets` (`apps`) in the workload
  namespace. Without it such a workload stays `Pending`, and its message, which shows once the deploy stalls, names the
  permission.
- A health gate that fails on a workload the provider reports as `Failed` now includes the provider's message.

## 1.15.0 - 2026-12-24

### Added

- `WorkloadHostBootstrapRequest.HostNetwork` tells an `IWorkloadHostBootstrapSource` that the workload runs on the
  host's network, with the operator's `network.mode` applied. A host can use it to give such a workload an address that
  resolves outside a container network. An existing source needs no change.

## 1.14.1 - 2026-12-23

### Fixed

- Kubernetes no longer puts the "previous container instance" marker above the log of a container that never restarted
  when the previous container is asked for.
- With `previousContainer: true`, Docker and Kubernetes apply `tailLines` to each container's log separately, so a long
  current log no longer pushes the previous one out. The result can hold up to `tailLines` previous lines, the marker and
  `tailLines` current lines; a consumer that assumed at most `tailLines` lines has to allow for that. The log tail an
  update keeps as rollback evidence stays at 200 lines, shared between the two containers.

## 1.14.0 - 2026-12-22

### Added

- The log of one chosen replica can be read: `IWorkloadProvider.GetRecentLogsAsync` has an overload that takes the
  replica's name, on Kubernetes the pod name. `WorkloadLogs.Replica` and the `replica` property of
  `WorkloadLogsResponse` name the replica the lines come from. Kubernetes fills it, also when no replica is named.
  `InMemoryWorkloadProvider.SetReplicaLogs` sets the lines of a named replica in tests. A provider of your own needs no
  change. A decorator around a provider has to forward the new overload, or a named replica reads as empty.

## 1.13.0 - 2026-12-21

### Added

- `WorkloadFeature.DiskScratch` (wire name `storage.diskScratch`) is new: a scratch directory on the node's disk bounded
  by its size. Kubernetes and Manual declare it. A provider that does not gets a degradation of weight `None` and
  renders the directory without the bound. A provider of your own may declare it.
- The Docker provider runs a `scan-per-node` workload: an operator-triggered scan starts one run-once container, the
  Docker host being every node, and replaces the container of the previous run. A non-zero exit, a container that died
  and a run that outlives the five minutes a Kubernetes scan Job is given record the host as a node that contributed no
  results. A scan workload without a pending run removes the containers of the kind it replaced. Docker now declares
  `workload.scanPerNode`.
- `WorkloadApplyResult.Degradations` carries what a provider applied in place of what the spec asked, decided when it
  applies. The engine records it on the instance after a successful apply (scan runs and a sidecar's rollout or restore
  included), next to the degradations of the spec, and a later successful apply replaces it. The migration
  `WorkloadApplyDegradations` only updates the model snapshot: a stored degradations document gains an optional
  `AtApply` flag, and one without it reads as an entry of the spec. `WorkloadInstance.RecordApplyDegradations` is new,
  and `InMemoryWorkloadProvider.ApplyDegradations` simulates it in tests. A provider of your own may return degradations
  and needs no change otherwise. `PreflightCheck.ForDegradation` and `PreflightCheck.DegradationIdPrefix` are new: a
  provider of your own can surface the degradations it applies in its preflight with the same check the other
  degradations get.
- `WorkloadFeature.UnboundedResources` (wire name `resources.unbounded`, weight `Performance`) is new: running without
  CPU or memory requests or limits. Kubernetes declares it as `DependsOnInstallation`, Docker and Manual as
  `Supported`.
- `WorkloadDegradationReason` has three new members: `InstallationSetting`, `Escalation` and `ResourceQuota`. Code
  that switches over the reasons must handle them.

### Changed

- The Docker provider no longer refuses a disk scratch directory (`docker-rejects-disk-scratch`). It mounts an
  anonymous volume per container without a size bound, empty whatever the image has at that path, makes the directory
  writable by any user (mode 1777, as an `emptyDir` is) with a short-lived helper container before the workload starts,
  and the spec factory records a `storage.diskScratch` degradation naming the directories. Every disk scratch container
  needs the helper image; a daemon that does not have it and cannot pull it refuses the apply, naming the image. Every
  removal of a workload container now passes `v=true`, so a container's anonymous volumes go with it; named volumes
  are kept.
- The Docker provider's `fsGroup` helper image that the daemon lacks and cannot pull is now a refusal naming the image
  and saying to load it or allow pulling, where 1.12 reported the pull's own error as a helper that could not run. A
  connection to the Docker daemon that fails during the pull is reported as unreachable; a registry failure stays a
  refusal.
- The Docker deployment validator no longer refuses a `scan-per-node` spec (`docker-rejects-scan-per-node`). A
  provider that lacks `workload.scanPerNode` still gets the scan recorded as skipped.
- The weights of the feature catalog are decided one by one: `health.http` is now `None` and `workload.replicas`
  `Performance`, where both were `Functional`. A calm degradation is one with weight `None` or `Performance`.
  `WorkloadFeatures.WeightOf` throws `ArgumentOutOfRangeException` for a value that is not a member of the catalog,
  where it used to answer `Functional`.
- The Kubernetes provider no longer rejects a workload whose `unsupportedPodPatch` is not allowed
  (`allowUnsupportedOverrides` off) or would grant more than the spec resolved. It applies the pod without the patch
  and records an `escape.podPatch` degradation with the reason `installationSetting` or `escalation`. A patch that is
  not valid RFC 6902 is still rejected. A change of `allowUnsupportedOverrides` takes effect at the workload's next
  apply.
- The Kubernetes provider no longer fails the preflight when a namespace `ResourceQuota` needs CPU or memory values the
  workload lacks. It fills the uncovered ones with small defaults, honouring the namespace's `LimitRange` defaults, and
  records a `resources.unbounded` degradation; the preflight reports it as a passing `feature-degraded` check. The room
  a quota leaves counts the pods the instance already runs as free, so a re-apply decides what the first apply did, and
  it is shared between the replicas of a service and its surge pod, or the nodes of a scan; the preflight and the apply
  share it the same way. A quota that tracks only limits also gets the default request, so the cluster does not pin the
  request to the limit. Only a quota with too little room left for the pod rejects the workload, naming the quota and
  the room. The service account now needs list on `limitranges` in the workload namespace; without it a LimitRange is
  assumed absent.

## 1.12.0 - 2026-12-21

### Added

- A scratch directory may set `medium` to `disk`: on Kubernetes an `emptyDir` without a medium, bounded by the size and
  counted against the pod's ephemeral storage. `memory` stays the default, so a manifest without `medium` renders and
  hashes as before. `ScratchMedium` is new, and `WorkloadScratchMount` and `ResolvedScratchMount` have a `Medium`
  property. The Docker provider refuses a disk directory (`docker-rejects-disk-scratch`), and the Compose artifact mounts
  it as an anonymous volume without the bound and says so. A provider of your own must switch over the medium. The
  migration `WorkloadScratchMedium` only updates the model snapshot; stored update documents without a medium read as
  memory.
- `WorkloadReplicaSpread.Applies(spec)` is new and public: it says whether a spec carries the replica spread, so a
  provider of your own renders it for the same workloads.

### Changed

- A `service` workload with more than one replica on Kubernetes carries a soft topology spread over
  `kubernetes.io/hostname` (`maxSkew: 1`, `ScheduleAnyway`) selecting its own pods, in the Deployment and in the Helm
  values, and by `matchLabelKeys: [pod-template-hash]` so each revision spreads on its own. Nothing is pinned. The spec
  hash of such a workload carries a replica-spread baseline, so every multi-replica workload on Kubernetes or on the
  Manual provider gets a new spec hash. On Kubernetes it is applied and rolls once on upgrade (a rolling update with
  `maxSurge: 1` and `maxUnavailable: 0`); on Manual the rendered artifacts gain the spread. The hash of a
  single-replica, `per-node` or `scan-per-node` workload does not change.

## 1.11.0 - 2026-12-17

The network attachment checks count a manifest's attachment slots, and every workload carries stable identity labels.
Existing workloads keep their network unchanged. Every workload is applied once more after the upgrade to gain the
labels, so Docker containers are recreated once as well.

### Added

- Every object a workload creates on Kubernetes (pod template, Deployment, DaemonSet, scan Jobs, Services and
  PersistentVolumeClaims) carries `reeve-iot.dev/workload` (the manifest workload id) and `reeve-iot.dev/module` (the
  module id). Letters, digits, `.`, `_` and `-` of the id are kept, other characters become `-`, and only a value over
  63 characters is shortened, with a hash suffix. Unlike `reeve-iot.dev/workload-instance` they survive a redeploy, so
  a network policy can select on them. A workload id is unique only within its module, so select on both labels.
  `WorkloadLabelSubject` has the optional `WorkloadId` and `ModuleId`, which the default namer turns into the two
  labels, `WorkloadResourceLabels` has `WorkloadLabelKey` and `ModuleLabelKey`, and `WorkloadResourceNaming.LabelValue`
  builds the value. A namer of your own should stamp them as well.
- `WorkloadNetworkAttachments.Resolve(manifest, resolvedParameters)` returns the network names a deployment attaches,
  in order and without duplicates, so a host can pin exactly what the reconcile applies.
- A filled attachment slot under the `cluster` or `hostNetwork` mode is still not applied, and is now reported as a
  feature degradation that names the slot and the mode and says to set `network.mode` to `operatorNetwork`.

### Changed

- With `network.mode` set to `operatorNetwork`, the check that at least one attachment name exists, and the name and
  limit checks, count the filled slots (`network.attachments[].parameter`) as well as the reserved
  `network.attachments` parameter. A deploy with `operatorNetwork` and only a slot filled used to be refused, and a
  host that pinned only the reserved list parked it.
- The spec hash carries an identity-label baseline, so every workload is applied once after the upgrade and picks up the
  new labels. Labels themselves stay out of the hash.

## 1.10.0 - 2026-12-17

A product image is never refused for having no digest. Nothing changes for a host that already sets a digest.

### Changed

- A product-image component (a host's own bundled image) with a tag and no digest resolves to `ref:tag`, or to the
  bare `ref` when it has no tag, whatever the settings say. It was refused with `UnpinnedImageBlocked` unless
  `allowUnpinnedImages` was on. A component with a digest still resolves to `ref@digest`.

### Deprecated

- `WorkloadOrchestratorSettings.AllowUnpinnedImages` (`allowUnpinnedImages`) is ignored and is removed in 2.0.0.
  Stored settings that carry it still load. `WorkloadImageResolutionFailure.UnpinnedImageBlocked` is never produced
  and is removed in 2.0.0.

## 1.9.1 - 2026-12-16

### Fixed

- A workload's deployment parameter scope kept only its declared parameters and a few reserved ones, so the operator's
  `network.externalService`, `network.loadBalancerIP`, `network.externalTrafficPolicy`, `network.serviceAnnotations`,
  `nodeSelector`, `resources.requests.*`, `resources.limits.*`, `port.{name}.hostPort`, `replicas`,
  `volumeSize.{volumeId}` and the D-Bus host path were dropped before they were stored and never reached the spec. The
  scope now keeps every reserved name the workload synthesizes. An update still ignores a submitted
  `volumeSize.{volumeId}`, which only the resize operation changes.

## 1.9.0 - 2026-12-15

A workload can publish the ports it marks external outside its provider's network, as host ports on Docker or
through a NodePort or LoadBalancer Service on Kubernetes, and can ask Kubernetes for a device plugin's resource
without running privileged. A workload that uses neither keeps its spec hash, so nothing is applied again after the
upgrade; the new migration only refreshes the model snapshot.

### Added

- A port can be marked `"external": true`. A workload with such a port gets the reserved `network.externalService`
  parameter (`none`, `host`, `nodePort` or `loadBalancer`, `none` by default), which a manifest may not default.
  `host` publishes each external port on the same number on every host interface on Docker. `nodePort` and
  `loadBalancer` render a second Service, `{resourceName}-external`, with only the external ports on Kubernetes,
  shaped by `network.loadBalancerIP`, `network.externalTrafficPolicy` and `network.serviceAnnotations`. A choice the
  provider cannot render falls back and is reported as `network.hostPort` or the new `network.externalService`
  feature. `host` together with a `port.{name}.hostPort` on an external port is refused.
- `privileges.deviceResources` names text parameters in which the operator enters a device plugin's extended
  resource, such as `gpu.intel.com/i915`. Kubernetes gives the workload container a limit of one of each, without
  privileged mode; Docker and Manual fall back and report the new `privileges.deviceResources` feature. A name
  without a domain, containing `kubernetes.io/`, starting with `requests.` or whose quota name `requests.<name>` is not
  a valid key is refused, and a new resource is an escalation of the privilege
  requirements. An `unsupportedPodPatch` may keep exactly one of each on the workload container.
- `WorkloadFeature.ExternalService` and `WorkloadFeature.DeviceResource`. The Kubernetes provider declares the first
  supported and the second as depending on the installation.

### Fixed

- Kubernetes deletes the Services of an instance that the current render no longer names. Before, a workload that
  dropped its last port kept its Service until teardown.

## 1.8.0 - 2026-12-15

A provider declares which features it supports, and a workload that asks for one its provider lacks runs with a
fallback that is reported, instead of being refused or silently ignored. A `service` workload can run as up to 20
replicas. Kubernetes renders `http` health as kubelet probes and reports a workload ready only once the applied
revision has rolled out.

### Fixed

- Kubernetes renders `http` health. The workload container gets an `httpGet` liveness probe for `health.http.livenessPath`
  and a readiness probe for `health.http.readinessPath` on `health.http.port`. With a readiness path the instance is
  `Healthy` only once that path answers; the kubelet restarts the container when its liveness path stops answering. A
  liveness path also gets a startup probe on the same path (every 10 seconds, 30 failures), so a workload has five
  minutes to start answering before the liveness probe can restart it. Before, no probe was rendered and the workload
  counted as ready as soon as its container started. The Manual provider's Kubernetes manifest carries the same
  probes, and its Helm values carry them as `livenessProbe`, `readinessProbe` and `startupProbe`. A Manual install
  gets them only when the operator renders the artifact again and redeploys it.
- The Kubernetes patch revalidator accepts the probes the renderer puts on the workload container and refuses an
  `unsupportedPodPatch` that changes or removes them.
- Kubernetes reports a Deployment or DaemonSet ready only once its controller has observed the applied generation and
  every desired pod runs the current revision, with no pod of an older revision left. Before, the ready count of the
  previous revision could make a workload `Healthy`, pass the settle barrier and certify the update health gate right
  after an apply, before the new pod had started. While a rollout is in progress the status message reads `Rolling out
  the current revision: <updated>/<desired> updated, <ready>/<desired> ready.`
- A network attachment failure is read only from the events of a pod that is still `Pending`, so the stale event of a
  pod that has since started no longer fails a workload whose rollout is in progress.

### Breaking changes

- The spec hash of a workload under `http` health carries an HTTP-probe baseline, so every such workload is applied
  once more after the upgrade and picks up its probes. A workload whose declared paths do not answer is restarted by
  its liveness probe and never becomes ready: fix the paths in the manifest.
- `health.mode: http` needs a `livenessPath`, a `readinessPath` or both (`DEPLOYMENT_INVALID_HEALTH_SHAPE`), and a
  `livenessPath` or `readinessPath` under any mode must start with `/` (`DEPLOYMENT_INVALID_HEALTH_PATH`). A manifest
  that broke either rule was accepted and nothing was probed.
- A `scan-per-node` workload may not declare `health.mode: http` (`DEPLOYMENT_INVALID_HEALTH_SHAPE`): its scans run to
  completion, and a liveness probe would only fail them.
- The kubelet probes the pod's cluster address. A workload on an operator network that listens on its attachment only
  must also listen on the probe port of its cluster interface.
- `WorkloadProviderDescriptor.PublishesHostPorts`, `SupportsCpuRequests`, `SupportsUserNamespaces` and
  `SupportsAppArmorProfiles` are replaced by `Features`. A provider of your own declares
  `WorkloadFeature.HostPort`, `CpuRequest`, `UserNamespace` and `AppArmor` there, and every other feature it renders,
  such as `PerNode`, `HttpHealth`, `ConfigMapMounts` and `PodPatch`. A feature it leaves out falls back, so a workload
  that used it is applied again without it. The registry refuses at startup a provider that declares a feature or
  support value this build does not know.
- Docker no longer refuses a per-node workload, an operator ConfigMap mount, an `unsupportedPodPatch` or `http`
  health. A per-node workload runs as one instance, the mounts and the patch are skipped, and health follows the
  container's state; each such workload is applied once after the upgrade. A `scan-per-node` workload on Docker
  creates nothing, is `Healthy` with a message that the scan is skipped, and a scan run is refused with
  `ProviderCannotScan`.
- `WorkloadDesiredSpec.UserNamespaceSkippedForHostNetwork` and `UserNamespaceSkippedForDevicePassthrough` are
  replaced by `WorkloadDesiredSpec.Degradations` entries with the reasons `hostNetwork` and `devicePassthrough`. The
  Kubernetes `user-namespaces` preflight check runs only for a workload that gets a user namespace.
- `WorkloadParameterResolver.WithoutUnsupportedReservedParameters` is removed. A `security.userNamespace`,
  `security.appArmorProfile` or `port.{name}.hostPort` value is stored on every provider and validated like
  anywhere else, so a malformed one is refused on a provider that does not apply it too.
- An `unsupportedPodPatch` may not set a DaemonSet `updateStrategy.type` other than `RollingUpdate`. Under `OnDelete`
  the controller replaces no pod after a change, so the workload could never be reported ready on its new revision.
  A workload whose patch sets such a strategy is refused at its next apply, a rollback to a release that carried it
  included; remove the strategy from the patch.

### Added

- `DeploymentValidationCodes.InvalidHealthPath`.
- `WorkloadFeature`, `WorkloadFeatureSupport`, `WorkloadFeatureWeight` and `WorkloadFeatures`: the feature catalog,
  what a provider declares for each feature, and what a fallback costs. `WorkloadProviderDescriptor.SupportOf` and
  `Offers` read a descriptor's map, and `WorkloadProviderInfo.Features` reports it by wire name.
- `WorkloadDesiredSpec.Degradations` lists the features the spec falls back from, each a `WorkloadFeatureDegradation`
  with its feature, reason, weight and an operator-facing message. The spec hash does not cover it.
- The preflight of every provider carries a `feature-degraded:<feature>` check per degradation: a warning when the
  workload loses function or isolation, a passing note otherwise, never a blocking error. It replaces the Docker
  `docker-node-selector` check.
- `WorkloadInstance.SetDesiredSpec` records the desired spec's hash and degradations, `RecordDegradations` records
  only the degradations, `GetDegradations()` reads them, and `WorkloadInstanceSummary.Degradations` carries them to the
  operator surface. The engine records them on every pass, also for an instance whose spec is already applied.
- Update intents freeze the degradations with their target and previous specs. A document an earlier release froze
  reads its user-namespace skip flags as degradations.
- The migration `WorkloadFeatureDegradations` adds the `degradations_document` column to `workload_instances`.
- Compose artifacts of a workload under `http` health carry a note naming the probe, because compose gets no
  `healthcheck:`.
- The reserved `workload.replicas` parameter runs a `service` workload as 1 to 20 replicas, 1 by default, and
  `WorkloadDesiredSpec.Replicas` carries the count. The spec hash covers it only above 1, so no workload is applied
  again after the upgrade. Kubernetes renders the Deployment with that many replicas, with `RollingUpdate` above one
  and `Recreate` at one, and a resume scales back to the rendered count. Manual's Kubernetes manifest follows the
  renderer, Helm values carry `replicaCount`, and Compose runs one service with a note. Docker does not declare
  `WorkloadFeature.Replicas`, so a workload there runs one replica and says so. A workload that mounts a volume, binds
  a device, runs on the host network or carries an `unsupportedPodPatch` that touches the replica count, rollout
  strategy or replica-count annotation runs one replica on every provider, with the degradation reasons
  `persistentVolume`, `devicePassthrough`, `hostNetwork` and `podPatch`; `invalidValue` reports a stored count outside
  the range.
  Changing the count replaces every pod, because the count is part of the spec hash. A replica of the previous
  release ignores the count, so set it only once every replica runs this release.
- `WorkloadStatus.ReadyReplicas` and `DesiredReplicas`. Kubernetes reports a rolled-out Deployment with some, but not
  all, replicas ready as provider-ready with both set. The engine counts such an instance as not ready, with a message
  such as `2 of 3 replicas ready.`: it stays `Deploying` until the stall bound, is `Degraded` with the reason
  `HealthLost` once it has been healthy, and an update's health gate waits for every replica. A failing pod beside a
  ready replica of a rolled-out Deployment no longer fails such a workload; it fails when no replica is ready.
- `InMemoryWorkloadProvider.SimulatePartlyReady` drives that status in tests.
- Kubernetes scales a Deployment on suspend and resume under its own field manager, and a server-side apply that
  conflicts only with that manager's own update is retried with force, so a replica count changed after a suspend
  is applied instead of failing on `.spec.replicas`.
- The migration `WorkloadReplicas` records the replica count in the update intent documents. It changes no column.

## 1.7.0 - 2026-12-14

The user, group and read-only root of a container are the operator's choice. A manifest suggests them and may ask
for them, and no provider reads the image to decide.

### Breaking changes

- The security baseline in the spec hash is 3, so every workload is applied once more after the upgrade.
- No provider reads the image to decide the user a container runs as. A container with no `security.runAsUser` runs
  as the user its image names, which may be root. Docker no longer inspects the image, refuses a named `USER` or falls
  back to `65532:65532`, and Compose artifacts name a `user:` only when one is set. Kubernetes sets `runAsUser`,
  `runAsGroup` and `runAsNonRoot` only from the operator's values: `runAsNonRoot` is true for a non-zero user, false
  for user 0 and absent without a user.
- `ResolvedPrivileges.RunAsRoot` is computed from `RunAsUser` and can no longer be set.

### Added

- The reserved parameters `security.runAsUser`, `security.runAsGroup` and `security.fsGroup` exist on every workload
  and every provider. With them the operator sets the user, the primary group and the volume group a container runs
  with. A manifest may declare them with a default and `required: true`; a required one resolves only from the
  operator's value, and its default is what the host offers in its form. `nodeSelector` follows the same rule.
- `ResolvedPrivileges.RunAsUser` and `RunAsGroup` carry the resolved user and group, and the spec hash covers them.
  The stored update documents keep writing `runAsRoot` for a replica of the previous release.
- The reserved parameter `security.readOnlyRootFilesystem`, a boolean that is false by default, makes the root
  filesystem of a container read-only on Docker, Compose, Kubernetes and Helm values. A manifest may declare it with a
  `true` default; the operator's value wins. `WorkloadDesiredSpec.ReadOnlyRootFilesystem` carries it and the spec hash
  covers it.
- A workload may declare `scratch` directories: `[{ "mountPath": "/tmp", "size": "64Mi" }]`. Each is memory-backed
  and bounded by its size: a `tmpfs` on Docker and Compose, an `emptyDir` with `medium: Memory` and a `sizeLimit` on
  Kubernetes and in Helm values. A mount path must be absolute, without `..`, and unique among the workload's volumes
  and scratch directories (`DEPLOYMENT_DUPLICATE_MOUNT_PATH`); the size must be a positive quantity.
  `WorkloadDesiredSpec.ScratchMounts` and `ResolvedScratchMount` carry them, and the spec hash covers them.
- The wizard hints for `security.runAsUser`, `security.runAsGroup`, `security.fsGroup` and
  `security.readOnlyRootFilesystem` are renderable on every provider.
- The migration `WorkloadOperatorSecurityContext` adds the run-as identity, the read-only root and the scratch
  directories to the stored update documents. A document without scratch directories or a read-only root keeps the
  previous release's shape.
- `WorkloadProviderDescriptor.SetsGroupOnlyWithUser`. Docker and Manual set it, because `user: uid:gid` cannot name a
  group alone, so a `security.runAsGroup` without a `security.runAsUser` is refused at resolution with a message that
  names both.

### Changed

- `privileges.runAsRoot` and `privileges.fsGroup` are a manifest's suggestions for `security.runAsUser` (0) and
  `security.fsGroup`. They apply while the operator sets nothing and give way to the operator's value. A manifest that
  sets one of them and also declares the matching reserved parameter is refused. The privilege requirements read root
  and the volume group from the resolved values.
- The Kubernetes `psa-enforcement` preflight reports, under `restricted`, every workload without a non-root
  `security.runAsUser`, not only one that runs as root.
- The Kubernetes patch revalidator holds every container (init and ephemeral ones included) to the operator's
  choices. With a `security.runAsUser` set, the effective user (the container's or else the pod's) must be that user,
  and a non-zero one must keep `runAsNonRoot: true`; with a `security.runAsGroup` set, the effective group must be
  that group. Without them a patch may still not make the user or group 0. The workload's own scratch volumes must
  stay `emptyDir` volumes with `medium: Memory` and a `sizeLimit` no larger than declared, and a read-only root may
  not be made writable again.
- CodeRabbit flags code and documentation that bind the packages to the Reeve platform: a value that only makes
  sense for Reeve belongs to the host.
- SonarQube Cloud reports cognitive complexity (S3776) above 15 on pull requests, in C# and in the Python scripts. The
  spec-hash completeness script is split into smaller functions and reports the same results.
- Six Kubernetes provider classes (the Helm values renderer, the relocate, adoption and volume resize services, the
  workload watch source and the preflight checker) hand their long methods' steps to private methods. Behaviour, log
  lines and the public API are unchanged.
- The update walk's orchestrator, the cohort initiator, the sidecar stage, the abandon service and the group
  manifest planner each hand their steps to private methods of their own. The updates they advance, the order of their
  writes, the log lines and the outcomes are unchanged, and the public API is unchanged.
- The Kubernetes provider's apply, suspend and status mapping, the patch revalidator and the pod-patch applier are
  split into steps of at most a cognitive complexity of 15. Every apply issues the same requests in the same order and
  returns the same results, every violation is reported in the same order, and the public API is unchanged.
- In `Reeve.Workloads.Domain`, `WorkloadDesiredSpecFactory`, `SpecHasher`, `WorkloadParameterResolver`,
  `WorkloadPrivilegeRequirementsPolicy`, `WorkloadPathGlob`, `WorkloadReservedParameters` and
  `WorkloadDeploymentParameterScope` do each step of their work in a private method of its own. Every spec hash,
  resolved parameter, reserved name, parameter scope, requirement comparison and glob match is unchanged, and the
  public API is unchanged.
- Eight Core helpers (the password-reference resolution, the day-2 parameter edit, the deployable-parameter
  builder, the unpinned-reference rollout guard, the device group-id writer, the health-gate evaluator, the patch danger
  scan and the version order parse) now do their work in smaller internal steps. Their results, errors and the order of
  their effects are unchanged, and the public API is unchanged.
- The reconcile engine, the workload lifecycle service and the workload operations service split their longest methods
  (the apply gates, the status classification, restore claims, teardown and the scan trigger) into smaller private
  methods. The order of side effects, the outcomes, the log lines and the public API are unchanged.
- The Docker provider's apply, the Docker event watch, the volume-ownership helper, the privilege and compose renderers, the
  PostgreSQL leadership probe, the host-port audit, the update document mapper and the minimal-host sample hand each step
  to a method or internal class of its own, so no method exceeds a cognitive complexity of 15. Behaviour, log lines and the
  public API are unchanged.

### Fixed

- A group update no longer drops the operator's `security.runAsUser`, `security.runAsGroup`, `security.fsGroup` and
  `security.readOnlyRootFilesystem` values when it narrows the parameters to each workload.
- When the desired spec of an instance cannot be computed and its state has no move to `Failed` (or, for a
  configuration problem, to `PendingConfiguration`), the cause is now written to the instance's state message and the
  pass reports no transition. Before, the instance kept an empty message, so the operator saw no cause, and the pass
  reported a transition that did not happen. A provider binding conflict on such an instance is recorded the same way. A
  paused (`Suspended`) or switching instance keeps its own message.
- A parameter that was a password and now feeds a device or host-path slot no longer shows its stored value in the
  policy-violation message; the message names the parameter only.
- The host window's patch highlighting marks the deprecated `serviceAccount` alias for every operation, `copy` and `move`
  included, as it already did `serviceAccountName`.

### Host authors

- Offer `security.runAsUser`, `security.runAsGroup` and `security.fsGroup` in the install and edit forms of every
  workload, prefilled with the default the manifest declares. A required one keeps the workload in
  `PendingConfiguration` until the operator submits a value. The privilege requirements report root
  (`RunAsRoot`) from the resolved user, so an operator who sets user 0 makes the same escalation a manifest's
  `privileges.runAsRoot` did.
- Provision credentials and gateway values only to the workloads that reference them: the bootstrap request names
  them in `DeclaredKeys`. Docker puts a provisioned credential in the container's environment even when no env
  declares it.
- Offer `security.readOnlyRootFilesystem` as a switch in the same forms. A workload's scratch directories count
  against its memory; show them where the host shows the workload's volumes.

### Provider authors

- Render `ResolvedPrivileges.RunAsUser` and `RunAsGroup` when set, and leave the image's user alone when they are
  not. Set `SetsGroupOnlyWithUser` when the runtime cannot set a group without a user.
- Render `ReadOnlyRootFilesystem` and each `ScratchMounts` entry as a memory-backed directory bounded by `SizeBytes`.

### Plugin authors

- Do not assume a UID: user numbering differs between systems. To ask the operator for one, declare
  `security.runAsUser` (or `security.runAsGroup`, `security.fsGroup`) with a `default` and `required: true`; the
  default is what the form offers. `privileges.runAsRoot` and `privileges.fsGroup` still work as suggestions, but a
  manifest may not set one of them and also declare the matching parameter.
- To suggest a read-only root, declare `security.readOnlyRootFilesystem` with `"default": true`, and list in
  `scratch` every directory the program writes outside its volumes, such as `/tmp`, with a size it will not outgrow.

## 1.6.5 - 2026-12-11

### Changed

- The Kubernetes provider's object client hands each kind of work (apply, volume claims, status reads, teardown,
  patches, listings, the watch) to an internal class of its own. The requests sent to the API server, their order, the
  log lines and the outcomes are unchanged, and the public API is unchanged.

## 1.6.4 - 2026-12-10

### Changed

- `DeploymentManifestParser` checks each manifest section in an internal class of its own. Every manifest is accepted or
  refused as before, with the same errors in the same order, and the public API is unchanged.

## 1.6.3 - 2026-12-10

### Changed

- Clearing the SonarQube Cloud "Sonar way comprehensive" findings of the Python script and the remaining C# findings changes neither behaviour nor the public API.

## 1.6.2 - 2026-12-09

### Changed

- Clearing the remaining SonarQube Cloud "Sonar way comprehensive" findings changes neither behaviour nor the public API.

## 1.6.1 - 2026-12-09

### Changed

- `Reeve.Workloads.EntityFrameworkCore.PostgreSql` is built against `Reeve.EntityFrameworkCore.AdvisoryLocks` 1.1.1.
- Clearing the SonarQube Cloud "Sonar way comprehensive" findings changes neither behaviour nor the public API.

## 1.6.0 - 2026-12-09

Every runtime package is trimmable and AOT-compatible. A NativeAOT host can run the engine and the Docker and Manual
providers.

### Added

- `IsAotCompatible` on Core, DependencyInjection, EntityFrameworkCore, EntityFrameworkCore.PostgreSql and the Docker,
  Kubernetes and Manual providers. Trim and AOT analyzer warnings are build errors in those packages.
- `WorkloadsModelContract.EntityMembers`, the members the trimmer keeps on an entity type named in
  `WorkloadsJsonColumn` or `WorkloadsActiveRowIndex`.

### Changed

- The `Workloads:*` options bind through the configuration-binding source generator and are validated by generated
  `[OptionsValidator]` validators instead of `ValidateDataAnnotations`. Configuration keys, defaults and ranges are
  unchanged. `Reeve.Workloads.Core` no longer depends on `Microsoft.Extensions.Options.DataAnnotations`.
- The properties of `WorkloadReconcilerOptions`, `WorkloadWatchOptions`, `WorkloadProviderTimeoutOptions`,
  `WorkloadUpdateWalkOptions`, `WorkloadRetainedScanOptions`, `WorkloadRepairsOptions` and
  `WorkloadUpdateOrchestratorOptions` have `set` accessors instead of `init`, because the generator does not bind
  `init` properties. Source that sets them in an object initializer still compiles; an assembly compiled against an
  earlier version must be rebuilt.
- `FindMissingHostPorts`, `FindSuppliedPortsTheEngineDoesNotAskFor` and `ValidateHostPorts` carry
  `RequiresUnreferencedCode` and `RequiresDynamicCode`, and throw `PlatformNotSupportedException` in a NativeAOT
  process, where no method bodies remain to read. `FindHostPortsOnLibraryDefaults` reads only the registrations and
  no longer carries `RequiresUnreferencedCode`.
- `AddEntityFrameworkStores` and the `WorkloadsDbContext` constructor carry `RequiresUnreferencedCode` and
  `RequiresDynamicCode`. The store builds its EF Core model and queries at run time and ships no compiled model, so
  it does not run under NativeAOT.
- The JSON document columns, the provider settings, the Multus network annotation and the rollout-guard state
  serialize through source-generated contexts. The stored and wire JSON is unchanged.
- The registration methods of `ReeveWorkloadsBuilder` and `ReeveWorkloadsHostPorts` require the implementation type's
  public constructors (`DynamicallyAccessedMembers`).

### Host authors

- Rebuild against this version: the options `init` to `set` change is a binary break.
- A host that calls `ValidateDataAnnotations` itself references `Microsoft.Extensions.Options.DataAnnotations`
  directly; Core no longer brings it in.
- A NativeAOT host runs `ValidateHostPorts` in a test that builds the same composition instead of at boot, applies
  migrations from a script with `runMigrations: false`, and does not use the EF Core store or the Kubernetes
  provider. See [NativeAOT](docs/operations/host-setup.md#nativeaot).

## 1.5.0 - 2026-12-04

An operator can run a workload under an AppArmor profile of their own.

### Added

- The reserved parameter `security.appArmorProfile`, empty by default, names a node AppArmor profile the container
  runs under instead of the runtime's default (`WorkloadParameterResolver.AppArmorProfileParameterName`). Docker
  passes it as `apparmor=<name>` in `SecurityOpt`, Compose as a `security_opt` entry, and Kubernetes and Helm as the
  container's `securityContext.appArmorProfile` of type `Localhost` (Kubernetes 1.30 or newer). Reeve neither
  writes nor reads the profile; the operator loads it on every node that may run the workload. The name is a plain
  AppArmor profile name, `unconfined` is refused, and a manifest may not declare a default for it.
- `WorkloadDesiredSpec.AppArmorProfile` carries the name, hashed only when set, and the migration
  `WorkloadAppArmorProfile` adds it to the stored update documents.
- `WorkloadProviderDescriptor.SupportsAppArmorProfiles`, true for Docker and Kubernetes. The parameter is offered
  only where it is set.
- `WorkloadPrivilegeRequirements.AppArmorProfile`. A new or different profile is an escalation, dropping it a
  narrowing; it enters the fingerprint only when set, so existing fingerprints do not move.
- Kubernetes preflight check `apparmor-profile`: it names the profile, and warns when the API server is older than
  1.30 and drops the field.

### Changed

- `WorkloadParameterResolver.WithoutUnsupportedUserNamespace` is now `WithoutUnsupportedReservedParameters` and also
  drops a submitted `security.appArmorProfile` on a provider without `SupportsAppArmorProfiles`, so a value stored
  under Docker or Kubernetes does not block an update after the instance moves to such a provider.

### Security

- Kubernetes: a pod patch that sets `appArmorProfile` of type `Localhost` to any profile other than the one the
  operator pinned, or without a profile name, is refused. Before, any node profile passed.

### Host authors

- Show `AppArmorProfile` in the consent screen when it is set: the operator grants the workload whatever that node
  profile allows, which Reeve cannot see. Call `WithoutUnsupportedReservedParameters` where you called
  `WithoutUnsupportedUserNamespace`.

### Provider authors

- Set `SupportsAppArmorProfiles` only when the provider renders `WorkloadDesiredSpec.AppArmorProfile`.

### Plugin authors

- A workload that needs more than the runtime's default AppArmor profile allows, for example D-Bus calls on a host
  whose bus mediates them, ships the profile and the instructions to load it in its own documentation. The operator
  loads it and names it in `security.appArmorProfile`. A manifest may redeclare the parameter to give it a hint, but
  not a default.

## 1.4.0 - 2026-12-01

A workload that starts as root can switch its other processes to an unprivileged user.

### Added

- Manifests: `privileges.capabilities` accepts `SETUID` and `SETGID`, spelled as Docker and Kubernetes spell them
  (`WorkloadCapability.SetUid` and `WorkloadCapability.SetGid`). They let a workload that starts as root, for example
  to run `bluetoothd` with `NET_ADMIN` and `NET_RAW`, run its other processes as an unprivileged UID and GID with
  `setpriv`. Docker, Compose and Kubernetes drop every capability and add back the consented ones, as for the other
  capabilities, and `no-new-privileges` (Kubernetes: `allowPrivilegeEscalation: false` unless the container runs
  privileged) stays on.
- Manifests: a workload that names `SETUID` or `SETGID` without `privileges.runAsRoot` is refused with
  `DeploymentValidationCodes.CapabilityRequiresRunAsRoot` (`DEPLOYMENT_CAPABILITY_REQUIRES_RUN_AS_ROOT`). Both are
  accepted only for a workload that starts as root and switches user.

### Host authors

- The privilege requirements report the new capabilities as `SETUID` and `SETGID` in `Capabilities`. An update that
  adds either is an escalation and needs the operator's consent, like any added capability. Give both a label and
  an explanation in the consent screen that states what the operator grants: the workload's root process can take
  any user or group ID. On Docker, and on Kubernetes without a user namespace, those are the node's IDs, so toward the
  host paths and sockets the workload is given it can act as any user on the node.
- Kubernetes: Pod Security Admission allows `SETUID` and `SETGID` at `baseline` but not at `restricted`; the
  `psa-enforcement` preflight check fails on a `restricted` namespace and names them.

### Plugin authors

- Declare `SETUID` and `SETGID` together with `privileges.runAsRoot`, and switch to the unprivileged user before
  starting anything that does not need root, for example `setpriv --reuid 65532 --regid 65532 --groups <gids>`. Keep
  the supplementary groups the runtime gave the container (`privileges.fsGroup` and the device groups) in `--groups`:
  `--clear-groups` drops them, and the process loses access to its volumes and devices. `--keep-groups` also keeps
  root's groups from the image. A process that switches user and still needs a capability, such as `bluetoothd` with
  `NET_ADMIN`, keeps it only as an ambient capability (`setpriv --inh-caps +net_admin --ambient-caps +net_admin`).

## 1.3.0 - 2026-11-30

Security fixes from an audit of 1.2.0. The consent model is unchanged: a plugin publisher is untrusted with respect to
container privileges, and every update and parameter edit is compared with the profile the operator consented to.

### Breaking changes

- Every workload is re-applied once after the upgrade. The spec hash now carries a security-baseline version (2), so
  the hardening below reaches workloads that are already running instead of waiting for their next change: Docker
  containers are recreated, Kubernetes pods roll, and Manual workloads show an update to redeploy.
- Node-local state: only `{NodeStateRoot}/{pluginTypeId}/{workloadId}` is bind-mounted (read-write, at the same path in
  the container). `nodeLocalState.subdir` is no longer part of the host path: a subdir that walked through a symlink the
  container had planted mounted an arbitrary host directory, the host root included, without a consent change. The
  state stays at `{HostPath}/{subdir}` inside the container, but the workload now creates the subdir itself (Docker and
  Kubernetes no longer create it on the node). A spec stored before this release (an update's rollback target) is cut
  back to the per-workload directory when it is read.
- Docker: a container without `privileges.runAsRoot` never runs as root. The image's user is kept only when it is a
  numeric non-zero UID; an image that runs as root (no `USER`, `0` or `root`) is started as `65532:65532`; an image
  with a named user is refused, because it cannot be verified as non-root (the same rule Kubernetes `runAsNonRoot`
  applies). Plugin authors: declare a numeric `USER`, or declare `privileges.runAsRoot` and have the operator consent.
- Docker and Compose: every container runs with `no-new-privileges`, so a setuid binary in the image no longer gains
  privileges. Compose artifacts always set `user:`, `65532:65532` unless `runAsRoot` is consented.
- Docker: the `fsGroup` volume-ownership helper runs busybox 1.37.0 pinned by digest
  (`docker.io/library/busybox@sha256:a7dbc319b1438115a207e11930dc4bb3e643dcb3ec0bdd694bb36cd8fad289ec`) instead of the
  workload's image, and pulls it when the daemon lacks it. An air-gapped host must load that image.
- Manifests: a `type: password` parameter may not declare a default starting with `ref:` or `enc:v1:`
  (`InvalidParameterDefault`). A `ref:` password reference is resolved only when the operator entered it; one that
  comes from a manifest default, including a stored manifest parsed before this release, holds the workload with a
  `Forbidden` reference failure.
- Kubernetes: pods are rendered with `automountServiceAccountToken: false` and `enableServiceLinks: false`, and an
  `unsupportedPodPatch` that removes or flips either is rejected.
- An `operatorNetwork` workload with no attachment pin is no longer applied; it parks as `AttachmentConfigDrifted`
  until its network is accepted.

### Added

- `IWorkloadParameterReferenceContextResolver` and `WorkloadParameterReferenceContext`: a reference resolver that also
  implements this interface is called with the workload, parameter, group, group instance and instance the reference is
  resolved for, so it can authorize the reference. Implementations of `IWorkloadParameterReferenceResolver` alone keep
  working unchanged. The context carries `ActorUserId`; the library's own flows (reconcile, updates, rollout approval)
  leave it null for now.
- `WorkloadParameterReferenceResolutionHelper.ResolveAsync` overload that takes a `WorkloadParameterReferenceContext`.

### Fixed

- `unsupportedPodPatch` revalidation compares capabilities case-insensitively and without a `CAP_` prefix, so
  `sys_admin` or `CAP_SYS_ADMIN` no longer slips past a declared set.

### Known issues

- A retained volume is offered for restore by plugin type id alone (`RetainedVolume.GroupId`), not by the manifest
  source it came from. Restoring is an explicit operator choice, so this is not fixed here; binding a retained volume
  to its source key needs a schema migration and is tracked separately.

### Build

- Every GitHub Action is pinned to a full commit SHA, and Renovate keeps the pins current
  (`helpers:pinGitHubActionDigests`).
- The release workflow builds, tests and packs in one job and publishes from a separate `publish` job in the `nuget`
  environment that runs no repository code; only that job can mint the OIDC token for NuGet. The API key reaches the
  push step through `env:`. The `nuget` environment must exist in the repository settings.

## 1.2.0 - 2026-11-26

### Breaking changes

- Kubernetes labels and annotations use the `reeve-iot.dev/` prefix instead of `reeve.io/`: `workload-instance`,
  `criticality`, `installation`, `managed-by`, `spec-hash`, `scan-node`, `scan-run`, `suspended-{inst8}`,
  `restart-generation` and `credential-digest`.
- Docker labels use the `dev.reeve-iot.` prefix instead of `io.reeve.`: `workload-instance`, `workload-id`,
  `installation`, `managed-by`, `spec-hash`, `restart-nonce`, `unhashed-env-digest`, `credential-digest`,
  `plugin-type-id`, `device-discovery`, `volume-ownership`, `volume-ownership.instance` and the `metrics.*` labels.
- The keys are public constants, so a host or plugin picks up the new keys only when it is rebuilt against 1.2.0.
- Upgrading an existing installation: before starting the upgraded host, delete the workload Deployments,
  DaemonSets, Jobs and Docker containers; the host creates them again with the new keys. Persistent volume claims
  and Docker volumes are kept and reused by name, and claims get the new labels on the next apply. A Docker volume
  created before 1.2.0 keeps the old labels, so deleting its instance does not remove it; remove it by hand.

## 1.1.0 - 2026-11-26

### Breaking changes

- Removed `IWorkloadParameterEncryptionGate` and `AlwaysOpenWorkloadParameterEncryptionGate`. Password parameters
  are always encrypted at rest with the host's Data Protection keys. A stored password value that is neither
  `enc:v1:` ciphertext nor a `ref:` reference is undecryptable, so its instance waits in `PendingConfiguration` until
  the value is entered again.
- Removed `WorkloadParameterSecretCodec.ProtectStored`, the `Protect` overload that takes `encryptionEnabled`, and the
  `encryptionEnabled` parameter of `ProtectAgainstStored` and `ProtectNamedParameters`.
- Removed `ReeveWorkloadsBuilder.AddAdapter`, `ReeveWorkloadsBuilder.AdapterPorts` and
  `ReeveWorkloadsHostPortAudit.FindHostPortsOnLibraryAdapters`. `IWorkloadDeploymentContextSource`,
  `IWorkloadReconcileInputsProvider` and `IWorkloadUpdatePlanner` are ordinary library registrations of
  `AddEngine()`, which a host's own registration replaces.
- Removed the `WorkloadIntentResumer` and `WorkloadUpdateAbandonService` constructors without the group and instance
  repositories, and the `GroupManifestReconcileInputsProvider` constructor without the instance repository.
- Removed `WorkloadStateReasonNames` and `WorkloadStateReasonConverter`. `WorkloadStateReason.RunningVersionBehind`
  is stored and sent as `RunningVersionBehind`.
- Removed `WorkloadUpdateIntent.LastSwapAttemptAtUtc` and its `last_swap_attempt_at_utc` column.
- `IWorkloadReferenceRolloutService.GetPendingAsync` has no default implementation; an implementer provides it.
- The migrations are squashed into one, `20260918041436_InitialWorkloadsSchema`. A database created by 1.0.x already
  records that migration, so the migrator applies nothing to it and does not detect the older schema. Update such a
  database by hand before upgrading, with every 1.0.x replica stopped:
  1. Make sure every stored password parameter is ciphertext or a `ref:` reference: 1.0.x encrypts them once its
     encryption gate is open.
  2. In `workloads.workload_instances`, set `state_reason` to `RunningVersionBehind` where it is
     `ProtocolIncompatible`.
  3. Drop the column `workloads.workload_update_intents.last_swap_attempt_at_utc`.
  4. Delete every row of `workloads.__WorkloadsMigrationsHistory` except `20260918041436_InitialWorkloadsSchema`.

### Added

- Every release is also published as a GitHub Release, with its changelog section as the notes.
- `ReeveWorkloadsBuilder.TryAdd` with a factory, for a library service whose construction needs a factory.

### Changed

- The packages depend on `Reeve.Pipeline` 1.0.1 and `Reeve.EntityFrameworkCore.AdvisoryLocks` 1.0.1.
- Documentation fixes: the architecture overview states that the host-path policy allows the whole `/dev/serial` and
  `/dev/dri` trees, as the code always did, and the provider guide describes
  `WorkloadProviderDescriptor.SupportsUserNamespaces`.

## 1.0.1 - 2026-11-25

### Changed

- An update intent with no stage journal, or with one that does not account for its phase, is handled like an
  intent whose journal cannot be read: the walk leaves it as it is and logs why, abandoning it ends it, and a
  rollback of it ends as failed. The library writes a journal for every intent it stages, so only rows created
  outside the library are affected. A host that creates `WorkloadUpdateIntent` rows itself, for example in tests,
  records a journal with `RecordStageJournal(PipelineJournal.New())` before saving the row.
- `WorkloadUpdateIntent.LastSwapAttemptAtUtc` is not read or written by the engine. The column stays in the schema.

## 1.0.0 - 2026-11-25

First public release: twelve packages, `Reeve.Workloads.*`, versioned together and published on nuget.org. All
target `net11.0`. Persistence uses EF Core 11 and Npgsql 11. PostgreSQL 11 or newer is supported, and the tests run
against PostgreSQL 18. The packages depend on `Reeve.Pipeline` and `Reeve.EntityFrameworkCore.AdvisoryLocks`, both
1.0.0 on nuget.org.

### Added

- `Reeve.Workloads.Core`: the engine. It reconciles every workload instance toward its desired spec, using the applied
  spec hash as the drift signal. A failed apply leaves the hash unchanged, and a per-instance queue with backoff
  deduplicates nudges from the host.
- Operator actions: install, edit and restore binding validation, day-2 commands and parameter edits, host hold,
  ownership switch to the Manual provider and back, uninstall with retained volumes, and adoption of workloads that
  already run.
- Fail-closed reads: an unreadable document, network list, node list or certifier is never treated as "nothing
  there".
- A Repairs scanner raises issues for workloads that need an operator, and a retained-volume scan reports data left
  behind after an uninstall.
- A health barrier after every apply. An instance is `Healthy` only when the provider and the host's presence evidence
  agree, and a stalled deploy reads as `Degraded`.
- A reversible update pipeline built on `Reeve.Pipeline`, with the stages params, sidecar, operator redeploy, health
  gate, version commit and params commit, plus any stage the host adds. A journal decides how far a rollback may go,
  and an update can be abandoned until it enters an irreversible stage. A walk that meets a stage its build does not
  register ends where it stands and reports the stage.
- `Reeve.Workloads.Providers.Docker`: containers with journaled recreate, named networks and macvlan attachments,
  volume group ownership, adoption of running containers, and a preflight probe set.
- `Reeve.Workloads.Providers.Kubernetes`: Deployments, DaemonSets, Jobs, Services, Secrets and PVCs, in-cluster
  ServiceAccount or remote kubeconfig, Multus network attachments, and per-workload user namespaces on Kubernetes 1.33
  or newer.
- `Reeve.Workloads.Providers.Manual`: renders a deployable artifact for an operator to apply by hand.
- A provider SPI. A provider is an ordinary package that registers `IWorkloadProvider`, and every SPI call goes through
  a registry wrapper with a deadline and a metric, so third-party providers are covered too.
- `Reeve.Workloads.EntityFrameworkCore` and `Reeve.Workloads.EntityFrameworkCore.PostgreSql`: the `DbContext`,
  repositories and migrations of the `workloads` schema, with `jsonb` conventions and partial unique indexes on
  PostgreSQL. `RunReeveWorkloadsAsync` applies the migrations, or skips them with `runMigrations: false` when the host
  migrates in a step of its own. A schema guard refuses a host that re-registers the context over the library's.
- Optimistic concurrency tokens and unique constraints serialise replicas. Password parameters are encrypted at rest
  behind a host-owned gate.
- Leader election: one replica runs the engine units. With `AddPostgreSqlLeaderElection()` leadership is a
  session-scoped PostgreSQL advisory lock from `Reeve.EntityFrameworkCore.AdvisoryLocks`, probed every `LeadershipProbeInterval` (5 s by default).
  Units start in registration order and stop in reverse when leadership is lost or the host shuts down.
- `Reeve.Workloads.Manifest` and `Reeve.Workloads.Domain`: the parser for the `deployment` manifest a plugin ships,
  with a path policy, and its resolution into a desired spec with parameters, resource quantities, privilege
  requirements, network-attachment policy and deterministic resource names.
- `Reeve.Workloads.Abstractions` and `Reeve.Workloads.DependencyInjection`: `AddReeveWorkloads(...)` composes the
  engine through one builder. The host answers three required ports (manifest source, orchestrator settings source and
  parameter encryption gate), registers ASP.NET Core Data Protection, and every other port has a default.
- `ValidateHostPorts()` fails the boot and names any port nothing answers. `FindHostPortsOnLibraryDefaults()` lists
  the ports a host leaves on defaults. A start guard stops a host that never calls `RunReeveWorkloadsAsync`.
- Committed contracts: `contracts/wire-shape.json` for the JSON wire shape and `contracts/api-surface.txt` for the
  public .NET surface.
- `Reeve.Workloads.Testing`: test doubles, including an in-memory provider that drives the reconciler with no cluster
  and no daemon.
- `Reeve.Workloads.DeploymentFixtures`: manifest builders and update-pipeline conformance fixtures for a host's own
  tests.
- Telemetry: one meter and one activity source, both named `Reeve.Workloads`. They cover reconcile duration and errors,
  pass duration, provider call duration, queue depth, settling and barrier timeouts, with `workload.reconcile` and
  `workload.provider.<operation>` spans.
- `samples/minimal-host`, a console host of the library with no server and no daemon.
