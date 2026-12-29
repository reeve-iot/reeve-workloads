using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>The canonical <c>SpecHash</c>: SHA-256 over a deterministic serialization of only what changes what
/// materializes. Lowercase hex, no <c>sha256:</c> prefix, so it is a legal k8s label value.</summary>
public static class SpecHasher
{
    /// <summary>The canonical key the owning plugin type is hashed under. Its literal value is an input to every
    /// persisted spec hash and to every container label stamped from one, so it is declared, never derived.</summary>
    public const string GroupIdCanonicalKey = "pluginTypeId";

    /// <summary>The version of the runtime hardening the providers render around a spec (the run-as user,
    /// <c>no-new-privileges</c>, no ServiceAccount token, the node-local state mount). It is hashed so that raising it
    /// re-applies every workload once: the engine applies only on a hash change, and a workload left running under an
    /// older baseline would keep the privileges the newer one takes away. 2 is the 1.2.0 audit baseline; 3 runs a
    /// container as the user the operator sets, or as its image's, instead of a fixed non-root fallback.</summary>
    internal const int SecurityBaseline = 3;

    internal const int HttpProbeBaseline = 1;

    internal const int ReplicaSpreadBaseline = 1;

    /// <summary>The version of the stable identity labels (workload and module) rendered onto every object. Labels are
    /// not hashed, so raising this is what re-applies every workload once and puts a new label on the objects already
    /// running.</summary>
    internal const int IdentityLabelBaseline = 1;

    /// <summary>The version of the labels rendered onto a volume claim only. Hashed for a workload with volumes, so that
    /// raising it re-applies those workloads once and labels the claims they already have.</summary>
    internal const int VolumeLabelBaseline = 1;

    /// <summary>A <see cref="ResolvedEnvKind.SpecHash"/> env is hashed by name only, so this may be called BEFORE
    /// the spec's own SpecHash is filled in. Returns lowercase hex, no prefix.</summary>
    public static string Compute(WorkloadDesiredSpec spec)
        => Compute(spec, null);

    /// <summary>Computes the hash and includes opaque parameter references while excluding their resolved values.</summary>
    public static string Compute(WorkloadDesiredSpec spec, IReadOnlyDictionary<string, string?>? parameterReferencesForHash)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var canonical = Canonicalize(spec, parameterReferencesForHash);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(bytes);
    }

    private static string Canonicalize(WorkloadDesiredSpec spec, IReadOnlyDictionary<string, string?>? parameterReferencesForHash)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            w.WriteStartObject();

            WriteParameterReferences(w, parameterReferencesForHash);

            w.WriteNumber("securityBaseline", SecurityBaseline);
            w.WriteNumber("identityLabelBaseline", IdentityLabelBaseline);
            w.WriteString(GroupIdCanonicalKey, spec.GroupId);
            w.WriteString("workloadId", spec.WorkloadId);
            w.WriteString("inst8", spec.Inst8);
            w.WriteString("provider", spec.Provider.Value);

            w.WriteString("image", spec.Image);
            WriteSortedStringArray(w, "platforms", spec.Platforms);

            w.WriteString("kind", KindWire(spec.Kind));

            if (spec.Replicas != 1)
                w.WriteNumber("replicas", spec.Replicas);

            if (WorkloadReplicaSpread.Applies(spec))
                w.WriteNumber("replicaSpreadBaseline", ReplicaSpreadBaseline);

            WriteNodeSelector(w, spec);

            if (spec.Resources is { } resources)
                WriteResources(w, resources);

            if (spec.Network is { } network)
                WriteNetwork(w, network);

            if (spec.Privileges is { } privileges)
                WritePrivileges(w, privileges);

            if (spec.UserNamespace)
                w.WriteBoolean("userNamespace", true);

            if (spec.AppArmorProfile is { } appArmorProfile)
                w.WriteString("appArmorProfile", appArmorProfile);

            WriteVolumes(w, spec);
            WriteConfigMapMounts(w, spec);

            if (spec.ReadOnlyRootFilesystem)
                w.WriteBoolean("readOnlyRootFilesystem", true);

            WriteScratchMounts(w, spec);
            WriteHealth(w, spec.Health);

            if (spec.Observability?.Metrics is { } metrics)
                WriteObservability(w, metrics);

            WriteEnv(w, spec);

            if (spec.UnsupportedPodPatch is { } patch)
            {
                using var doc = JsonDocument.Parse(patch.PatchJson);
                w.WriteString("unsupportedPodPatch", WorkloadPatchDigest.Normalize(doc.RootElement));
            }

            // spec-hash-excluded: WorkloadDesiredSpec.GroupInstanceId -- the owning plugin instance is what the spec is looked up BY; nothing materialized takes its shape from it.
            // spec-hash-excluded: WorkloadDesiredSpec.InstanceId -- Inst8 is its first 8 hex chars and is hashed above; folding in both would only restate one identity twice.
            // spec-hash-excluded: WorkloadDesiredSpec.ResourceName -- the object's name, derived from identity that is already hashed. A rename is a migration, not drift.
            // spec-hash-excluded: WorkloadDesiredSpec.SecretName -- the per-instance Secret's name, derived from the same identity as ResourceName and never a rendering input of its own.
            // spec-hash-excluded: WorkloadDesiredSpec.Labels -- the label plane is rewritten on every apply from values that are themselves hashed; a label edit must not roll the pod.
            // spec-hash-excluded: WorkloadDesiredSpec.HostRequirements -- declarative and never machine-verified, so nothing materializes from it and a change to it cannot drift.
            // spec-hash-excluded: WorkloadDesiredSpec.RestartNonce -- an operator RESTART is not config drift; the k8s renderer stamps it separately, which is what makes a Restart actually roll.
            // spec-hash-excluded: WorkloadDesiredSpec.SecretMaterial -- secret VALUES. Hashing them would turn a token rotation into a rollout and put a digest of the material into every label.
            // spec-hash-excluded: WorkloadDesiredSpec.PendingScanRunId -- a SEPARATE gating axis the engine reads directly: Jobs are created iff it is non-null, which drift must not second-guess.
            // spec-hash-excluded: WorkloadDesiredSpec.ScanReadyNodeNames -- a live node set is a runtime input; a node rebooting would otherwise read as a configuration change.
            // spec-hash-excluded: WorkloadDesiredSpec.ScanIneligibleNodeNames -- a REPORT only. The fan-out renders ScanReadyNodeNames, and a node in neither list is simply not Ready.
            // spec-hash-excluded: WorkloadDesiredSpec.Degradations -- report only; the effective values are the spec's other fields, and a reworded message must not roll the pod.
            // spec-hash-excluded: WorkloadDesiredSpec.SpecHash -- self-referential; the hash cannot contain itself.
            // spec-hash-excluded: WorkloadDesiredSpec.ProvisionedCredentials -- provisioned outside spec.Env at apply.

            // spec-hash-excluded: ResolvedEnvVar.CredentialId -- which credential backs a SecretRef; the ref name is hashed, and rotating or renaming the id must not move the hash

            // spec-hash-excluded: ResolvedNetwork.Mode -- determined by the two fields that ARE hashed: the factory sets HostNetwork iff the mode is hostNetwork and fills Attachments only in operatorNetwork, and both renderers refuse every other pairing. A key here would move every hash in the fleet for no new fact.

            // spec-hash-excluded: ResolvedPrivileges.CallsBackendRest -- security-bearing but not a rendering input; it is read only as a privilege requirement.
            // spec-hash-excluded: ResolvedPrivileges.EffectivePrivileged -- derived from Privileged and DevicePassthroughPrivileged, both hashed above.
            // spec-hash-excluded: ResolvedPrivileges.RunAsRoot -- derived from RunAsUser, which is hashed above.
            // spec-hash-excluded: ResolvedPrivileges.JoinsDeviceGroups -- the requirement FACT that a slot bound a device. The GIDs it produces are the rendering input, and those are hashed above.

            // spec-hash-excluded: ResolvedScratchMount.SizeBytes -- derived from Size, which is hashed.

            // spec-hash-excluded: ResolvedVolume.ResourceName -- on a restore this is the RETAINED physical claim name; a rebind of the name must not roll the pod.
            // spec-hash-excluded: ResolvedVolume.ExistingClaim -- informational: whether the claim was adopted or created changes nothing in the rendered pod.
            // spec-hash-excluded: ResolvedVolume.StorageClassName -- carried for CREATE only, so a default-class change must never poison drift.

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteScratchMounts(Utf8JsonWriter w, WorkloadDesiredSpec spec)
    {
        if (spec.ScratchMounts.Count == 0)
            return;

        w.WriteStartArray("scratchMounts");
        foreach (var mount in spec.ScratchMounts.OrderBy(m => m.MountPath, StringComparer.Ordinal))
        {
            w.WriteStartObject();
            w.WriteString("mountPath", mount.MountPath);
            w.WriteString("size", mount.Size);
            if (MediumWire(mount.Medium) is { } medium)
                w.WriteString("medium", medium);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static string? MediumWire(ScratchMedium medium) => medium switch
    {
        ScratchMedium.Memory => null,
        ScratchMedium.Disk => "disk",
        _ => throw new ArgumentOutOfRangeException(nameof(medium), medium, null),
    };

    private static void WriteParameterReferences(Utf8JsonWriter w, IReadOnlyDictionary<string, string?>? parameterReferencesForHash)
    {
        if (parameterReferencesForHash is not { Count: > 0 })
            return;

        w.WritePropertyName("parameterReferences");
        w.WriteStartObject();
        foreach (var reference in parameterReferencesForHash.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            w.WriteString(reference.Key, reference.Value);
        }
        w.WriteEndObject();
    }

    private static void WriteNodeSelector(Utf8JsonWriter w, WorkloadDesiredSpec spec)
    {
        w.WriteStartObject("nodeSelector");
        foreach (var kv in spec.NodeSelector.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            w.WriteString(kv.Key, kv.Value);
        w.WriteEndObject();
    }

    private static void WriteResources(Utf8JsonWriter w, ResolvedResources resources)
    {
        w.WriteStartObject("resources");
        WriteNullableString(w, "requestsCpu", resources.RequestsCpu);
        WriteNullableString(w, "requestsMemory", resources.RequestsMemory);
        WriteNullableString(w, "limitsCpu", resources.LimitsCpu);
        WriteNullableString(w, "limitsMemory", resources.LimitsMemory);
        w.WriteEndObject();
    }

    private static void WriteNetwork(Utf8JsonWriter w, ResolvedNetwork net)
    {
        w.WriteStartObject("network");
        w.WriteBoolean("hostNetwork", net.HostNetwork);
        w.WriteBoolean("mdns", net.Mdns);
        w.WriteBoolean("ipv6Required", net.Ipv6Required);

        if (net.Attachments.Count > 0)
        {
            w.WriteStartArray("attachments");
            foreach (var attachment in net.Attachments)
                w.WriteStringValue(attachment);
            w.WriteEndArray();
        }

        w.WriteStartArray("ports");
        foreach (var port in net.Ports.OrderBy(port => port.Name, StringComparer.Ordinal))
            WritePort(w, port, net.External is not null);
        w.WriteEndArray();

        if (net.External is { } external)
            WriteExternalService(w, external);

        w.WriteEndObject();
    }

    private static void WriteExternalService(Utf8JsonWriter w, ResolvedExternalService external)
    {
        w.WriteStartObject("external");
        w.WriteString("type", external.Type);
        WriteNullableString(w, "loadBalancerIP", external.LoadBalancerIp);
        WriteNullableString(w, "externalTrafficPolicy", external.ExternalTrafficPolicy);
        if (external.Annotations.Count > 0)
        {
            w.WriteStartObject("annotations");
            foreach (var (key, value) in external.Annotations.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                w.WriteString(key, value);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void WritePort(Utf8JsonWriter w, ResolvedPort port, bool publishedByService)
    {
        w.WriteStartObject();
        w.WriteString("name", port.Name);
        w.WriteNumber("port", port.Port);
        w.WriteString("protocol", port.Protocol);
        if (port.HostPort is { } hostPort)
            w.WriteNumber("hostPort", hostPort);
        if (port.External && publishedByService)
            w.WriteBoolean("external", true);
        w.WriteEndObject();
    }

    private static void WritePrivileges(Utf8JsonWriter w, ResolvedPrivileges priv)
    {
        w.WriteStartObject("privileges");
        WriteSortedStringArray(w, "capabilities", priv.Capabilities);
        w.WriteBoolean("privileged", priv.Privileged);
        if (priv.DevicePassthroughPrivileged)
            w.WriteBoolean("devicePassthroughPrivileged", true);
        if (priv.RunAsUser is { } runAsUser)
            w.WriteNumber("runAsUser", runAsUser);
        if (priv.RunAsGroup is { } runAsGroup)
            w.WriteNumber("runAsGroup", runAsGroup);
        if (priv.FsGroup is { } fsGroup)
            w.WriteNumber("fsGroup", fsGroup);
        w.WriteBoolean("tunDevice", priv.TunDevice);
        WriteNullableString(w, "dbusHostPath", priv.DbusHostPath);
        WriteSortedStringArray(w, "devicePaths", priv.DevicePaths);
        if (priv.DeviceGroupIds.Count > 0)
        {
            w.WriteStartArray("deviceGroupIds");
            foreach (var gid in priv.DeviceGroupIds.OrderBy(g => g))
                w.WriteNumberValue(gid);
            w.WriteEndArray();
        }
        if (priv.DeviceResources.Count > 0)
            WriteSortedStringArray(w, "deviceResources", priv.DeviceResources);
        if (priv.HostPaths.Count > 0)
            WriteHostPaths(w, priv);
        if (priv.NodeLocalState is { } nls)
        {
            w.WriteStartObject("nodeLocalState");
            w.WriteString("hostPath", nls.HostPath);
            w.WriteString("criticality", CriticalityWire(nls.Criticality));
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void WriteHostPaths(Utf8JsonWriter w, ResolvedPrivileges priv)
    {
        w.WriteStartArray("hostPaths");
        foreach (var hp in priv.HostPaths.OrderBy(h => h.MountPath, StringComparer.Ordinal).ThenBy(h => h.HostPath, StringComparer.Ordinal))
        {
            w.WriteStartObject();
            w.WriteString("hostPath", hp.HostPath);
            w.WriteString("mountPath", hp.MountPath);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteVolumes(Utf8JsonWriter w, WorkloadDesiredSpec spec)
    {
        if (spec.Volumes.Count > 0)
            w.WriteNumber("volumeLabelBaseline", VolumeLabelBaseline);

        w.WriteStartArray("volumes");
        foreach (var v in spec.Volumes.OrderBy(v => v.Id, StringComparer.Ordinal))
        {
            w.WriteStartObject();
            w.WriteString("id", v.Id);
            w.WriteString("mountPath", v.MountPath);
            w.WriteString("size", v.Size);
            w.WriteString("criticality", CriticalityWire(v.Criticality));
            w.WriteString("accessMode", v.AccessMode);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteConfigMapMounts(Utf8JsonWriter w, WorkloadDesiredSpec spec)
    {
        w.WriteStartArray("configMapMounts");
        foreach (var cm in spec.ConfigMapMounts.OrderBy(c => c.MountPath, StringComparer.Ordinal))
        {
            w.WriteStartObject();
            w.WriteString("mountPath", cm.MountPath);
            w.WriteString("configMapName", cm.ConfigMapName);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteHealth(Utf8JsonWriter w, WorkloadHealth health)
    {
        w.WriteStartObject("health");
        w.WriteString("mode", health.Mode.Value);
        if (health.Mode == WorkloadHealthMode.Http)
            w.WriteNumber("httpProbeBaseline", HttpProbeBaseline);
        w.WriteNumber("heartbeatSeconds", health.HeartbeatSeconds);
        if (health.Http is { } http)
        {
            w.WriteStartObject("http");
            w.WriteNumber("port", http.Port);
            WriteNullableString(w, "livenessPath", http.LivenessPath);
            WriteNullableString(w, "readinessPath", http.ReadinessPath);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void WriteObservability(Utf8JsonWriter w, WorkloadMetrics metrics)
    {
        w.WriteStartObject("observability");
        w.WriteStartObject("metrics");
        w.WriteNumber("port", metrics.Port);
        w.WriteString("path", metrics.Path);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void WriteEnv(Utf8JsonWriter w, WorkloadDesiredSpec spec)
    {
        w.WriteStartArray("env");
        foreach (var e in spec.Env.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            if (string.Equals(e.Name, WorkloadDesiredSpecFactory.AppVersionEnv, StringComparison.Ordinal))
                continue;

            if (e.ExcludedFromSpecHash)
                continue;

            WriteEnvVar(w, e);
        }
        w.WriteEndArray();
    }

    private static void WriteEnvVar(Utf8JsonWriter w, ResolvedEnvVar e)
    {
        w.WriteStartObject();
        w.WriteString("name", e.Name);
        switch (e.Kind)
        {
            case ResolvedEnvKind.Literal:
                w.WriteString("kind", "literal");
                WriteNullableString(w, "value", e.Value);
                break;
            case ResolvedEnvKind.SecretRef:
                w.WriteString("kind", "secretRef");
                WriteNullableString(w, "secretRef", e.SecretRef);
                break;
            case ResolvedEnvKind.SpecHash:
                w.WriteString("kind", "specHash");
                break;
        }
        w.WriteEndObject();
    }

    private static void WriteSortedStringArray(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values.OrderBy(x => x, StringComparer.Ordinal))
            w.WriteStringValue(v);
        w.WriteEndArray();
    }

    private static void WriteNullableString(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null)
            w.WriteNull(name);
        else
            w.WriteString(name, value);
    }

    private static string KindWire(WorkloadKind kind) => kind switch
    {
        WorkloadKind.Service => "service",
        WorkloadKind.SingleNode => "single-node",
        WorkloadKind.PerNode => "per-node",
        WorkloadKind.ScanPerNode => "scan-per-node",
        _ => kind.ToString(),
    };

    private static string CriticalityWire(VolumeCriticality c) => c switch
    {
        VolumeCriticality.Cache => "cache",
        VolumeCriticality.Recoverable => "recoverable",
        VolumeCriticality.Critical => "critical",
        _ => c.ToString(),
    };
}
