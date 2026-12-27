using System;
using System.Net;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes;

internal static partial class KubernetesObjectClientLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "SSA of {Kind} {Name} in {Namespace} conflicts only with this manager's own update (a suspend or resume scale); taking the fields back.")]
    internal static partial void ApplyTakesBackOwnFields(this ILogger logger, KubernetesObjectKind kind, string name, string @namespace);

    [LoggerMessage(Level = LogLevel.Information, Message = "PVC {Pvc} in {Namespace} needs a larger size but the API server rejected the resize ({Status}); the StorageClass likely does not allow expansion — leaving as-is.")]
    internal static partial void PvcResizeRejected(this ILogger logger, string pvc, string @namespace, HttpStatusCode? status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading workload object by label {Selector} in {Namespace} failed; reporting unreachable.")]
    internal static partial void WorkloadObjectReadFailed(this ILogger logger, Exception exception, string selector, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing scan Jobs by label {Selector} in {Namespace} blipped; returning workload status with no Jobs.")]
    internal static partial void ScanJobListFailed(this ILogger logger, Exception exception, string selector, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading pods for workload {Selector} in {Namespace} blipped; returning workload status best-effort.")]
    internal static partial void WorkloadPodReadFailed(this ILogger logger, Exception exception, string selector, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading events for {Involved} in {Namespace} blipped; returning workload status without that slice.")]
    internal static partial void WorkloadEventReadFailed(this ILogger logger, Exception exception, string involved, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fleet read of workload objects in {Namespace} failed; reporting unreachable.")]
    internal static partial void FleetObjectReadFailed(this ILogger logger, Exception exception, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fleet Job list in {Namespace} blipped; returning statuses with no Jobs.")]
    internal static partial void FleetJobListFailed(this ILogger logger, Exception exception, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fleet pod list in {Namespace} blipped; returning statuses best-effort.")]
    internal static partial void FleetPodListFailed(this ILogger logger, Exception exception, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fleet event list in {Namespace} blipped; returning statuses without events.")]
    internal static partial void FleetEventListFailed(this ILogger logger, Exception exception, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing adoptable resources in {Namespace} failed; reporting none.")]
    internal static partial void AdoptableResourceListFailed(this ILogger logger, Exception exception, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "NetworkAttachmentDefinition CRD not found; reporting {Reason}.")]
    internal static partial void NetworkAttachmentCrdNotFound(this ILogger logger, Exception exception, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "NetworkAttachmentDefinition read in {Namespace} was rejected; reporting {Reason}.")]
    internal static partial void NetworkAttachmentReadRejected(this ILogger logger, Exception exception, string @namespace, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "NetworkAttachmentDefinition read in {Namespace} failed; reporting {Reason}.")]
    internal static partial void NetworkAttachmentReadFailed(this ILogger logger, Exception exception, string @namespace, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "NetworkAttachmentDefinition listing in {Namespace} had no readable items; reporting {Reason}.")]
    internal static partial void NetworkAttachmentListingUnreadable(this ILogger logger, string @namespace, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading {Kind} {Name} in {Namespace} for ownership handover failed; reporting no body.")]
    internal static partial void OwnershipHandoverReadFailed(this ILogger logger, Exception exception, KubernetesObjectKind kind, string name, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing ReplicaSets of {Selector} in {Namespace} failed; reporting no refusal reason this pass.")]
    internal static partial void ReplicaSetListFailed(this ILogger logger, Exception exception, string selector, string @namespace);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Listing claims in {Namespace} failed; reporting no missing volumes this pass.")]
    internal static partial void ClaimListFailed(this ILogger logger, Exception exception, string @namespace);
}
