using System.Collections.Frozen;
using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests.Manifest;

public sealed class DeploymentManifestErrorReportTests
{
    private const string Digest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static readonly IReadOnlyList<IWorkloadExtensionValidator> Validators =
    [
        new ReportingValidator("reeve-test", required: true, "mqttBrokerUrl"),
        new ReportingValidator("optional", required: false),
    ];

    [Fact]
    public void ImageFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "component": "Bad_Component",
                    "ref": "reg/img",
                    "digest": null,
                    "tag": "1.0",
                    "platforms": [ "linux/amd64", "nope", 3 ]
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} }
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": { "ref": "reg/img:1.0", "digest": "sha256:short", "tag": 5 },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} }
                },
                {
                  "id": "w3",
                  "displayName": "W3",
                  "image": { "ref": "-reg/img@sha256:x", "digest": "" },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} }
                }
              ]
            }
            """,
            ("deployment.workloads[0].image.platforms[2]", DeploymentValidationCodes.WrongType, "Each entry of 'platforms' must be a non-empty string but was Number."),
            ("deployment.workloads[0].image.platforms[1]", DeploymentValidationCodes.InvalidPlatformToken, "image.platforms[] entry 'nope' is not a valid os/arch token (e.g. linux/amd64)."),
            ("deployment.workloads[0].image.component", DeploymentValidationCodes.InvalidImageComponent, "image.component 'Bad_Component' must match ^[a-z0-9-]{1,40}$."),
            ("deployment.workloads[0].image.ref", DeploymentValidationCodes.ImageComponentConflict, "image.ref must not be combined with image.component — the product-image form is mutually exclusive with ref/digest/tag."),
            ("deployment.workloads[0].image.tag", DeploymentValidationCodes.ImageComponentConflict, "image.tag must not be combined with image.component — the product-image form is mutually exclusive with ref/digest/tag."),
            ("deployment.workloads[1].image.ref", DeploymentValidationCodes.ImageRefHasTag, "image.ref must be repository-only (no ':tag'); the digest pins the image. Move any tag into 'image.tag'."),
            ("deployment.workloads[1].image.digest", DeploymentValidationCodes.InvalidImageDigest, "image.digest must match ^sha256:[0-9a-f]{64}$ but was 'sha256:short'."),
            ("deployment.workloads[1].image.tag", DeploymentValidationCodes.WrongType, "Field 'tag' must be a string but was Number."),
            ("deployment.workloads[2].image.digest", DeploymentValidationCodes.MissingField, "Field 'digest' must not be empty."),
            ("deployment.workloads[2].image.ref", DeploymentValidationCodes.ImageRefHasTag, "image.ref must be repository-only (no '@digest'); pin the image via the separate 'image.digest' field."),
            ("deployment.workloads[2].image.ref", DeploymentValidationCodes.InvalidImageRef, "image.ref must match ^[A-Za-z0-9][A-Za-z0-9._:/-]{0,254}$ but was '-reg/img@sha256:x'."));
    }

    [Fact]
    public void NetworkFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "network": {
                    "hostNetwork": "yes",
                    "mdns": 1,
                    "ipv6Required": true,
                    "extra": 1,
                    "ports": [
                      7,
                      { "name": "api", "port": 0, "protocol": "sctp" },
                      { "name": "api", "port": 70000, "protocol": "TCP" },
                      { "name": "Bad--Name", "port": 80, "protocol": "udp", "x": 1 },
                      { "port": "80" }
                    ],
                    "attachments": [
                      "lan",
                      { "description": 5 },
                      { "parameter": "lan", "extra": true }
                    ]
                  }
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "network": { "ports": {}, "attachments": "x" }
                }
              ]
            }
            """,
            ("deployment.workloads[0].network.extra", DeploymentValidationCodes.UnknownKey, "Unknown key 'extra' — the deployment contract is closed."),
            ("deployment.workloads[0].network.ports[0]", DeploymentValidationCodes.NotAnObject, "Each port must be a JSON object but was Number."),
            ("deployment.workloads[0].network.ports[1].port", DeploymentValidationCodes.InvalidPort, "Port 0 is out of range (1–65535)."),
            ("deployment.workloads[0].network.ports[1].protocol", DeploymentValidationCodes.InvalidPortProtocol, "Port protocol 'sctp' must be tcp or udp."),
            ("deployment.workloads[0].network.ports[2].port", DeploymentValidationCodes.InvalidPort, "Port 70000 is out of range (1–65535)."),
            ("deployment.workloads[0].network.ports", DeploymentValidationCodes.DuplicatePortName, "Duplicate port name 'api'."),
            ("deployment.workloads[0].network.ports[3].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].network.ports[3].name", DeploymentValidationCodes.InvalidPortName, "Port name 'Bad--Name' must be an IANA_SVC_NAME: 1–15 characters of lowercase letters, digits and '-', at least one letter, no leading, trailing or consecutive '-'."),
            ("deployment.workloads[0].network.ports[4].name", DeploymentValidationCodes.MissingField, "Required field 'name' is missing."),
            ("deployment.workloads[0].network.ports[4].port", DeploymentValidationCodes.WrongType, "Field 'port' must be an integer but was String."),
            ("deployment.workloads[0].network.ports[4].protocol", DeploymentValidationCodes.MissingField, "Required field 'protocol' is missing."),
            ("deployment.workloads[0].network.attachments[0]", DeploymentValidationCodes.NotAnObject, "Each network attachment must be a JSON object but was String."),
            ("deployment.workloads[0].network.attachments[1].parameter", DeploymentValidationCodes.MissingField, "Required field 'parameter' is missing."),
            ("deployment.workloads[0].network.attachments[1].description", DeploymentValidationCodes.WrongType, "Field 'description' must be a string but was Number."),
            ("deployment.workloads[0].network.attachments[2].extra", DeploymentValidationCodes.UnknownKey, "Unknown key 'extra' — the deployment contract is closed."),
            ("deployment.workloads[0].network.hostNetwork", DeploymentValidationCodes.WrongType, "Field 'hostNetwork' must be a boolean but was String."),
            ("deployment.workloads[0].network.mdns", DeploymentValidationCodes.WrongType, "Field 'mdns' must be a boolean but was Number."),
            ("deployment.workloads[1].network.ports", DeploymentValidationCodes.WrongType, "Field 'ports' must be an array but was Object."),
            ("deployment.workloads[1].network.attachments", DeploymentValidationCodes.WrongType, "Field 'attachments' must be an array but was String."),
            ("deployment.workloads[0].network.attachments[1].parameter", DeploymentValidationCodes.NetworkAttachmentParameterMissing, "network attachment references undeclared parameter 'lan'."));
    }

    [Fact]
    public void PrivilegeFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "volumes": [ { "id": "data", "mountPath": "/data", "size": "1Gi", "criticality": "cache" } ],
                  "privileges": {
                    "extra": 1,
                    "capabilities": [ 1, "SETUID", "BOGUS", "SETUID", "SETGID", "NET_ADMIN" ],
                    "privileged": "no",
                    "fsGroup": 0,
                    "hostDbus": 1,
                    "tunDevice": null,
                    "callsBackendRest": true,
                    "devices": [
                      "x",
                      { "parameter": "dev", "maxCount": 9, "deviceKind": "floppy", "group": "all", "x": 1 },
                      { "parameter": "dev2", "maxCount": "2" },
                      { "maxCount": null }
                    ],
                    "hostPaths": [
                      1,
                      { "parameter": "hp", "mountPath": "rel" },
                      { "parameter": "hp2", "mountPath": "rel", "description": 4 },
                      { "mountPath": "/abs" }
                    ],
                    "nodeLocalState": { "subdir": "../escape", "criticality": "vital", "description": 1, "x": 2 }
                  }
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "privileges": {
                    "capabilities": "SETUID",
                    "devices": {},
                    "hostPaths": null,
                    "nodeLocalState": [],
                    "runAsRoot": "true",
                    "fsGroup": "1000"
                  }
                },
                {
                  "id": "w3",
                  "displayName": "W3",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "privileges": { "capabilities": [ "SETGID" ], "runAsRoot": true, "fsGroup": 70000 }
                }
              ]
            }
            """,
            ("deployment.workloads[0].privileges.extra", DeploymentValidationCodes.UnknownKey, "Unknown key 'extra' — the deployment contract is closed."),
            ("deployment.workloads[0].privileges.capabilities[0]", DeploymentValidationCodes.WrongType, "Each capability must be a string but was Number."),
            ("deployment.workloads[0].privileges.capabilities[2]", DeploymentValidationCodes.UnknownEnumValue, "Unknown capability 'BOGUS'. Allowed: NET_ADMIN, NET_RAW, SYS_ADMIN, NET_BIND_SERVICE, SETUID, SETGID."),
            ("deployment.workloads[0].privileges.capabilities", DeploymentValidationCodes.DuplicateCapability, "Duplicate capability 'SETUID'."),
            ("deployment.workloads[0].privileges.devices[0]", DeploymentValidationCodes.NotAnObject, "Each device must be a JSON object but was String."),
            ("deployment.workloads[0].privileges.devices[1].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].privileges.devices[1].maxCount", DeploymentValidationCodes.InvalidDeviceMaxCount, "Device maxCount 9 is out of range (1–8)."),
            ("deployment.workloads[0].privileges.devices[1].deviceKind", DeploymentValidationCodes.InvalidDeviceKind, "Device kind 'floppy' is not one of usb-serial, gpu-render, accelerator."),
            ("deployment.workloads[0].privileges.devices[1].group", DeploymentValidationCodes.InvalidDeviceGroup, "Device group 'all' must be 'none' or 'auto'."),
            ("deployment.workloads[0].privileges.devices[2].maxCount", DeploymentValidationCodes.WrongType, "Field 'maxCount' must be an integer but was String."),
            ("deployment.workloads[0].privileges.devices[3].parameter", DeploymentValidationCodes.MissingField, "Required field 'parameter' is missing."),
            ("deployment.workloads[0].privileges.hostPaths[0]", DeploymentValidationCodes.NotAnObject, "Each hostPath must be a JSON object but was Number."),
            ("deployment.workloads[0].privileges.hostPaths[1].mountPath", DeploymentValidationCodes.InvalidHostPathMountPath, "hostPaths mountPath 'rel' must be an absolute path."),
            ("deployment.workloads[0].privileges.hostPaths[2].mountPath", DeploymentValidationCodes.InvalidHostPathMountPath, "hostPaths mountPath 'rel' must be an absolute path."),
            ("deployment.workloads[0].privileges.hostPaths", DeploymentValidationCodes.DuplicateHostPathMountPath, "Duplicate hostPaths mountPath 'rel'."),
            ("deployment.workloads[0].privileges.hostPaths[2].description", DeploymentValidationCodes.WrongType, "Field 'description' must be a string but was Number."),
            ("deployment.workloads[0].privileges.hostPaths[3].parameter", DeploymentValidationCodes.MissingField, "Required field 'parameter' is missing."),
            ("deployment.workloads[0].privileges.nodeLocalState.x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].privileges.nodeLocalState.subdir", DeploymentValidationCodes.InvalidNodeLocalSubdir, "nodeLocalState.subdir '../escape' must be a safe relative path (no leading '/', no '..' segment)."),
            ("deployment.workloads[0].privileges.nodeLocalState.criticality", DeploymentValidationCodes.UnknownEnumValue, "Unknown value 'vital' for 'criticality'."),
            ("deployment.workloads[0].privileges.nodeLocalState.description", DeploymentValidationCodes.WrongType, "Field 'description' must be a string but was Number."),
            ("deployment.workloads[0].privileges.capabilities", DeploymentValidationCodes.CapabilityRequiresRunAsRoot, "Capability 'SETUID' is accepted only with privileges.runAsRoot: it is for a workload that starts as root and switches its other processes to an unprivileged user."),
            ("deployment.workloads[0].privileges.capabilities", DeploymentValidationCodes.CapabilityRequiresRunAsRoot, "Capability 'SETGID' is accepted only with privileges.runAsRoot: it is for a workload that starts as root and switches its other processes to an unprivileged user."),
            ("deployment.workloads[0].privileges.privileged", DeploymentValidationCodes.WrongType, "Field 'privileged' must be a boolean but was String."),
            ("deployment.workloads[0].privileges.fsGroup", DeploymentValidationCodes.InvalidFsGroup, "privileges.fsGroup 0 is out of range (1–65534); group 0 is root's."),
            ("deployment.workloads[0].privileges.hostDbus", DeploymentValidationCodes.WrongType, "Field 'hostDbus' must be a boolean but was Number."),
            ("deployment.workloads[1].privileges.capabilities", DeploymentValidationCodes.WrongType, "Field 'capabilities' must be an array but was String."),
            ("deployment.workloads[1].privileges.devices", DeploymentValidationCodes.WrongType, "Field 'devices' must be an array but was Object."),
            ("deployment.workloads[1].privileges.hostPaths", DeploymentValidationCodes.WrongType, "Field 'hostPaths' must be an array but was Null."),
            ("deployment.workloads[1].privileges.nodeLocalState", DeploymentValidationCodes.WrongType, "Field 'nodeLocalState' must be a JSON object but was Array."),
            ("deployment.workloads[1].privileges.runAsRoot", DeploymentValidationCodes.WrongType, "Field 'runAsRoot' must be a boolean but was String."),
            ("deployment.workloads[1].privileges.fsGroup", DeploymentValidationCodes.WrongType, "Field 'fsGroup' must be an integer but was String."),
            ("deployment.workloads[2].privileges.fsGroup", DeploymentValidationCodes.InvalidFsGroup, "privileges.fsGroup 70000 is out of range (1–65534); group 0 is root's."),
            ("deployment.workloads[0].privileges.devices[0].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "device references undeclared parameter 'dev'."),
            ("deployment.workloads[0].privileges.devices[1].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "device references undeclared parameter 'dev2'."),
            ("deployment.workloads[0].privileges.hostPaths[0].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "hostPaths references undeclared parameter 'hp'."),
            ("deployment.workloads[0].privileges.hostPaths[1].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "hostPaths references undeclared parameter 'hp2'."));
    }

    [Fact]
    public void StorageEnvironmentAndHostRequirementFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "resources": { "requests": { "cpu": "lots", "memory": 5 }, "limits": [], "extra": 1 },
                  "volumes": [
                    1,
                    { "id": "Bad_Id", "mountPath": "rel", "size": "big", "criticality": "vital", "accessMode": "rwx", "x": 1 },
                    { "id": "data", "mountPath": "/a", "size": "1Gi", "criticality": "cache" },
                    { "id": "data", "mountPath": "/b", "size": "1Gi", "criticality": "cache", "description": 3 }
                  ],
                  "configMapMount": [
                    "x",
                    { "mountPath": "rel", "parameter": "cm" },
                    { "mountPath": "/c", "parameter": "cm" },
                    { "mountPath": "/c" }
                  ],
                  "hostRequirements": [
                    1,
                    { "kind": "kernel-module" },
                    { "kind": "dbus-service", "name": " " },
                    { "kind": "teleport", "name": 3, "x": 1 }
                  ],
                  "observability": { "metrics": { "port": 0, "path": "metrics", "x": 1 }, "y": 2 },
                  "env": [
                    1,
                    { "name": "1BAD", "from": "literal:x" },
                    { "name": "OK" },
                    { "from": 4, "x": 1 }
                  ]
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "volumes": {},
                  "configMapMount": null,
                  "hostRequirements": "x",
                  "env": {},
                  "resources": "x",
                  "observability": { "metrics": [] }
                }
              ]
            }
            """,
            ("deployment.workloads[0].resources.extra", DeploymentValidationCodes.UnknownKey, "Unknown key 'extra' — the deployment contract is closed."),
            ("deployment.workloads[0].resources.requests.memory", DeploymentValidationCodes.WrongType, "Field 'memory' must be a string but was Number."),
            ("deployment.workloads[0].resources.requests.cpu", DeploymentValidationCodes.InvalidQuantity, "'lots' is not a valid Kubernetes CPU quantity (e.g. 100m, 0.5)."),
            ("deployment.workloads[0].resources.limits", DeploymentValidationCodes.WrongType, "Field 'limits' must be a JSON object but was Array."),
            ("deployment.workloads[0].volumes[0]", DeploymentValidationCodes.NotAnObject, "Each volume must be a JSON object but was Number."),
            ("deployment.workloads[0].volumes[1].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].volumes[1].id", DeploymentValidationCodes.InvalidVolumeId, "volume id 'Bad_Id' must match ^[a-z0-9-]{1,40}$."),
            ("deployment.workloads[0].volumes[1].mountPath", DeploymentValidationCodes.InvalidMountPath, "volume mountPath 'rel' must be an absolute path."),
            ("deployment.workloads[0].volumes[1].size", DeploymentValidationCodes.InvalidQuantity, "volume size 'big' is not a valid Kubernetes quantity (e.g. 64Mi, 1Gi)."),
            ("deployment.workloads[0].volumes[1].accessMode", DeploymentValidationCodes.InvalidAccessMode, "volume accessMode 'rwx' must be 'rwo' in schemaVersion 1."),
            ("deployment.workloads[0].volumes[1].criticality", DeploymentValidationCodes.UnknownEnumValue, "Unknown value 'vital' for 'criticality'."),
            ("deployment.workloads[0].volumes", DeploymentValidationCodes.DuplicateVolumeId, "Duplicate volume id 'data'."),
            ("deployment.workloads[0].volumes[3].description", DeploymentValidationCodes.WrongType, "Field 'description' must be a string but was Number."),
            ("deployment.workloads[0].configMapMount[0]", DeploymentValidationCodes.NotAnObject, "Each configMapMount must be a JSON object but was String."),
            ("deployment.workloads[0].configMapMount[1].mountPath", DeploymentValidationCodes.InvalidConfigMapMountPath, "configMapMount mountPath 'rel' must be an absolute path."),
            ("deployment.workloads[0].configMapMount[3].parameter", DeploymentValidationCodes.MissingField, "Required field 'parameter' is missing."),
            ("deployment.workloads[0].configMapMount", DeploymentValidationCodes.DuplicateConfigMapMountPath, "Duplicate configMapMount mountPath '/c'."),
            ("deployment.workloads[0].hostRequirements[0]", DeploymentValidationCodes.NotAnObject, "Each hostRequirement must be a JSON object but was Number."),
            ("deployment.workloads[0].hostRequirements[1]", DeploymentValidationCodes.MissingHostRequirementName, "hostRequirement kind 'kernel-module' must carry a 'name' (host requirements are mapped by name)."),
            ("deployment.workloads[0].hostRequirements[2]", DeploymentValidationCodes.MissingHostRequirementName, "hostRequirement kind 'dbus-service' must carry a 'name' (host requirements are mapped by name)."),
            ("deployment.workloads[0].hostRequirements[3].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].hostRequirements[3].kind", DeploymentValidationCodes.UnknownEnumValue, "Unknown value 'teleport' for 'kind'."),
            ("deployment.workloads[0].hostRequirements[3].name", DeploymentValidationCodes.WrongType, "Field 'name' must be a string but was Number."),
            ("deployment.workloads[0].observability.y", DeploymentValidationCodes.UnknownKey, "Unknown key 'y' — the deployment contract is closed."),
            ("deployment.workloads[0].observability.metrics.x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].observability.metrics.port", DeploymentValidationCodes.InvalidPort, "metrics.port 0 is out of range (1–65535)."),
            ("deployment.workloads[0].observability.metrics.path", DeploymentValidationCodes.InvalidMetricsPath, "metrics.path 'metrics' must start with '/'."),
            ("deployment.workloads[0].env[0]", DeploymentValidationCodes.NotAnObject, "Each env entry must be a JSON object but was Number."),
            ("deployment.workloads[0].env[1].name", DeploymentValidationCodes.InvalidEnvName, "env.name must match ^[A-Za-z_][A-Za-z0-9_]*$ but was '1BAD'."),
            ("deployment.workloads[0].env[2].from", DeploymentValidationCodes.MissingField, "Required field 'from' is missing."),
            ("deployment.workloads[0].env[3].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].env[3].name", DeploymentValidationCodes.MissingField, "Required field 'name' is missing."),
            ("deployment.workloads[0].env[3].from", DeploymentValidationCodes.WrongType, "Field 'from' must be a string but was Number."),
            ("deployment.workloads[1].resources", DeploymentValidationCodes.WrongType, "Field 'resources' must be a JSON object but was String."),
            ("deployment.workloads[1].volumes", DeploymentValidationCodes.WrongType, "Field 'volumes' must be an array but was Object."),
            ("deployment.workloads[1].configMapMount", DeploymentValidationCodes.WrongType, "Field 'configMapMount' must be an array but was Null."),
            ("deployment.workloads[1].hostRequirements", DeploymentValidationCodes.WrongType, "Field 'hostRequirements' must be an array but was String."),
            ("deployment.workloads[1].observability.metrics", DeploymentValidationCodes.WrongType, "Field 'metrics' must be a JSON object but was Array."),
            ("deployment.workloads[1].env", DeploymentValidationCodes.WrongType, "Field 'env' must be an array but was Object."),
            ("deployment.workloads[0].configMapMount[0].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "configMapMount references undeclared parameter 'cm'."),
            ("deployment.workloads[0].configMapMount[1].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "configMapMount references undeclared parameter 'cm'."));
    }

    [Fact]
    public void HealthFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w1",
                  "displayName": "W1",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": "http", "heartbeatSeconds": 10, "adapterType": "x", "x": 1 }
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": "container", "http": { "port": 70000, "livenessPath": 1 }, "heartbeatSeconds": "x" }
                },
                {
                  "id": "w3",
                  "displayName": "W3",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": "reeve-adapter", "heartbeatSeconds": -5, "http": { "port": 8080 } }
                },
                {
                  "id": "w4",
                  "displayName": "W4",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": "reeve-adapter" }
                },
                {
                  "id": "w5",
                  "displayName": "W5",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": "", "heartbeatSeconds": 0 }
                },
                {
                  "id": "w6",
                  "displayName": "W6",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": { "mode": 3, "http": "x" }
                },
                {
                  "id": "w7",
                  "displayName": "W7",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "extensions": { "reeve-test": {} },
                  "health": null
                }
              ]
            }
            """,
            ("deployment.workloads[0].health.x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].health.http", DeploymentValidationCodes.InvalidHealthShape, "health.mode 'http' requires an 'http' probe object."),
            ("deployment.workloads[0].health.heartbeatSeconds", DeploymentValidationCodes.InvalidHealthShape, "health.mode 'http' does not use 'heartbeatSeconds' (only a host health mode takes it)."),
            ("deployment.workloads[0].health.adapterType", DeploymentValidationCodes.EvictedManifestField, "'adapterType' is not a manifest field: nothing reads it. Re-publish the plugin against the current schema."),
            ("deployment.workloads[1].health.http.livenessPath", DeploymentValidationCodes.WrongType, "Field 'livenessPath' must be a string but was Number."),
            ("deployment.workloads[1].health.heartbeatSeconds", DeploymentValidationCodes.WrongType, "Field 'heartbeatSeconds' must be an integer but was String."),
            ("deployment.workloads[1].health.http", DeploymentValidationCodes.InvalidHealthShape, "health.mode 'container' uses no sub-fields ('http' belongs to http and to a host health mode)."),
            ("deployment.workloads[1].health.heartbeatSeconds", DeploymentValidationCodes.InvalidHealthShape, "health.mode 'container' does not use 'heartbeatSeconds' (only a host health mode takes it)."),
            ("deployment.workloads[1].health.http.port", DeploymentValidationCodes.InvalidPort, "health.http.port 70000 is out of range (1–65535)."),
            ("deployment.workloads[2].health.heartbeatSeconds", DeploymentValidationCodes.InvalidHeartbeat, "health.heartbeatSeconds must be > 0 but was -5."),
            ("deployment.workloads[4].health.mode", DeploymentValidationCodes.MissingField, "Field 'mode' must not be empty."),
            ("deployment.workloads[5].health.mode", DeploymentValidationCodes.WrongType, "Field 'mode' must be a string but was Number."),
            ("deployment.workloads[5].health.http", DeploymentValidationCodes.WrongType, "Field 'http' must be a JSON object but was String."),
            ("deployment.workloads[6].health", DeploymentValidationCodes.MissingField, "Required field 'health' must not be null."));
    }

    [Fact]
    public void ExtensionAndEvictedFieldFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w1",
                  "displayName": "W1",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "protocol": "mqtt",
                  "apiSchema": 1,
                  "extensions": { "other": 1, "optional": { "bad": 1 }, "reeve-test": { "bad": true }, "optional": {} }
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": []
                },
                {
                  "id": "w3",
                  "displayName": "W3",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": 1 }
                },
                {
                  "id": "w4",
                  "displayName": "W4",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" }
                }
              ]
            }
            """,
            ("deployment.workloads[0].protocol", DeploymentValidationCodes.EvictedManifestField, "'protocol' is not a manifest field: it belongs in a host extension (extensions.<namespace>). Re-publish the plugin against the current schema."),
            ("deployment.workloads[0].apiSchema", DeploymentValidationCodes.EvictedManifestField, "'apiSchema' is not a manifest field: it belongs in a host extension (extensions.<namespace>). Re-publish the plugin against the current schema."),
            ("deployment.workloads[0].extensions.other", DeploymentValidationCodes.InvalidExtensionShape, "Extension namespace 'other' must be a JSON object but was Number."),
            ("deployment.workloads[0].extensions.optional", DeploymentValidationCodes.InvalidExtensionShape, "Extension namespace 'optional' is declared more than once; only the first would be carried."),
            ("deployment.workloads[0].extensions.reeve-test.bad", "EXT_BAD", "The extension carries 'bad'."),
            ("deployment.workloads[0].extensions.optional.bad", "EXT_BAD", "The extension carries 'bad'."),
            ("deployment.workloads[1].extensions", DeploymentValidationCodes.InvalidExtensionShape, "'extensions' must be a JSON object of host namespaces but was Array."),
            ("deployment.workloads[2].extensions.reeve-test", DeploymentValidationCodes.InvalidExtensionShape, "Extension namespace 'reeve-test' must be a JSON object but was Number."),
            ("deployment.workloads[3].extensions.reeve-test", DeploymentValidationCodes.MissingExtensionNamespace, "Required extension namespace 'reeve-test' is missing. Every workload must declare it; a misspelled namespace reads as a foreign host's and would drop the contract silently."));
    }

    [Fact]
    public void ParameterFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "parameters": [
                    1,
                    { "name": "i", "type": "integer", "default": 1.5 },
                    { "name": "i2", "type": "integer", "default": "3" },
                    { "name": "b", "type": "boolean", "default": "yes" },
                    { "name": "b2", "type": "boolean", "default": 1 },
                    { "name": "e", "type": "enum", "enumValues": [ "a", "b" ], "default": "c" },
                    { "name": "e2", "type": "enum" },
                    { "name": "e3", "type": "enum", "enumValues": "a" },
                    { "name": "e4", "type": "enum", "enumValues": [] },
                    { "name": "d", "type": "devicePath", "default": "/etc/x" },
                    { "name": "h", "type": "hostPath", "default": "/etc" },
                    { "name": "s", "type": "storageSize", "default": "big" },
                    { "name": "pw", "type": "password", "default": "ref:x" },
                    { "name": "pw2", "type": "password", "default": "enc:v1:abc" },
                    { "name": "na", "type": "networkAttachment", "default": "lan" },
                    { "name": "t", "type": "text", "default": true },
                    { "name": "t2", "type": "text", "default": [], "x": 1 },
                    { "name": "t", "type": "text" },
                    { "name": "a[0]", "type": "text" },
                    { "name": "c:d", "type": "colour" },
                    { "type": "text", "required": "yes", "displayName": 1, "hint": 2, "section": 3, "description": 4 },
                    { "name": "sw", "type": "enum", "enumValues": [ "on", "off" ], "widget": "dial", "enumLabels": { "on": "On", "zz": "Z", "off": 1, "blank": " " }, "reveals": { "on": [ "s1", " ", 2 ], "zz": [ "s2" ], "off": "s3" } },
                    { "name": "nw", "type": "text", "widget": "select", "enumLabels": {}, "reveals": {} },
                    { "name": "nw2", "type": "integer", "widget": 3, "enumLabels": [], "reveals": [] }
                  ]
                }
              ]
            }
            """,
            ("deployment.workloads[0].parameters[0]", DeploymentValidationCodes.NotAnObject, "Each parameter must be a JSON object but was Number."),
            ("deployment.workloads[0].parameters[1].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'i' default '1.5' is not a valid default for a 'integer' parameter."),
            ("deployment.workloads[0].parameters[2].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'i2' default '3' is not a valid default for a 'integer' parameter."),
            ("deployment.workloads[0].parameters[3].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'b' boolean default 'yes' is not a valid boolean (true/false)."),
            ("deployment.workloads[0].parameters[4].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'b2' default '1' is not a valid default for a 'boolean' parameter."),
            ("deployment.workloads[0].parameters[5].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'e' default 'c' is not one of its enumValues."),
            ("deployment.workloads[0].parameters[6]", DeploymentValidationCodes.MissingEnumValues, "parameter 'e2' of type 'enum' must supply non-empty 'enumValues'."),
            ("deployment.workloads[0].parameters[7].enumValues", DeploymentValidationCodes.WrongType, "Field 'enumValues' must be an array but was String."),
            ("deployment.workloads[0].parameters[7]", DeploymentValidationCodes.MissingEnumValues, "parameter 'e3' of type 'enum' must supply non-empty 'enumValues'."),
            ("deployment.workloads[0].parameters[8]", DeploymentValidationCodes.MissingEnumValues, "parameter 'e4' of type 'enum' must supply non-empty 'enumValues'."),
            ("deployment.workloads[0].parameters[9].default", DeploymentValidationCodes.DisallowedPathPrefix, "parameter 'd' devicePath default '/etc/x' must be under /dev/**."),
            ("deployment.workloads[0].parameters[10].default", DeploymentValidationCodes.DisallowedPathPrefix, "parameter 'h' hostPath default '/etc' must be under /sys/**, /proc/**, /run/**, /var/run/**, /dev/serial, or /dev/dri, never a host-control socket or container-runtime state directory under /run or /var/run (docker, docker.sock, containerd, crio, podman, k3s, k0s, cri-dockerd.sock, dockershim.sock, balena-engine, balena-engine.sock, balena.sock, libvirt, snapd.socket, snapd-snap.socket, systemd/private, user) or a directory holding one, and never a per-process /proc/<pid>, /proc/self or /proc/thread-self tree."),
            ("deployment.workloads[0].parameters[11].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 's' storageSize default 'big' is not a valid Kubernetes quantity (e.g. 64Mi, 1Gi)."),
            ("deployment.workloads[0].parameters[12].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'pw' may not declare a password default starting with 'ref:' or 'enc:v1:': a secret reference or stored ciphertext is the operator's to enter, never the manifest's."),
            ("deployment.workloads[0].parameters[13].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'pw2' may not declare a password default starting with 'ref:' or 'enc:v1:': a secret reference or stored ciphertext is the operator's to enter, never the manifest's."),
            ("deployment.workloads[0].parameters[14].default", DeploymentValidationCodes.InvalidNetworkAttachmentValue, "parameter 'na' may not declare a networkAttachment default 'lan': the network a workload attaches to is the operator's to name."),
            ("deployment.workloads[0].parameters[15].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 't' default 'true' is not a valid default for a 'text' parameter."),
            ("deployment.workloads[0].parameters[16].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].parameters[16].default", DeploymentValidationCodes.WrongType, "parameter 'default' must be a string, integer, boolean, or null but was Array."),
            ("deployment.workloads[0].parameters", DeploymentValidationCodes.DuplicateParameterName, "Duplicate parameter name 't'."),
            ("deployment.workloads[0].parameters[18].name", DeploymentValidationCodes.InvalidParameterName, "Parameter name 'a[0]' may not contain '[', ']' or ':' — those are reserved for synthesized keys."),
            ("deployment.workloads[0].parameters[19].type", DeploymentValidationCodes.UnknownEnumValue, "Unknown value 'colour' for 'type'."),
            ("deployment.workloads[0].parameters[19].name", DeploymentValidationCodes.InvalidParameterName, "Parameter name 'c:d' may not contain '[', ']' or ':' — those are reserved for synthesized keys."),
            ("deployment.workloads[0].parameters[20].name", DeploymentValidationCodes.MissingField, "Required field 'name' is missing."),
            ("deployment.workloads[0].parameters[20].displayName", DeploymentValidationCodes.WrongType, "Field 'displayName' must be a string but was Number."),
            ("deployment.workloads[0].parameters[20].description", DeploymentValidationCodes.WrongType, "Field 'description' must be a string but was Number."),
            ("deployment.workloads[0].parameters[20].required", DeploymentValidationCodes.WrongType, "Field 'required' must be a boolean but was String."),
            ("deployment.workloads[0].parameters[20].hint", DeploymentValidationCodes.WrongType, "Field 'hint' must be a string but was Number."),
            ("deployment.workloads[0].parameters[20].section", DeploymentValidationCodes.WrongType, "Field 'section' must be a string but was Number."),
            ("deployment.workloads[0].parameters[21].widget", DeploymentValidationCodes.UnknownEnumValue, "Unknown value 'dial' for 'widget'; expected 'select' or 'radio'."),
            ("deployment.workloads[0].parameters[21].enumLabels.off", DeploymentValidationCodes.WrongType, "The label for 'off' must be a non-empty string but was Number."),
            ("deployment.workloads[0].parameters[21].enumLabels.blank", DeploymentValidationCodes.WrongType, "The label for 'blank' must be a non-blank string."),
            ("deployment.workloads[0].parameters[21].reveals.on[1]", DeploymentValidationCodes.WrongType, "Each section in reveals key 'on' must be a non-blank string but was String."),
            ("deployment.workloads[0].parameters[21].reveals.on[2]", DeploymentValidationCodes.WrongType, "Each section in reveals key 'on' must be a non-blank string but was Number."),
            ("deployment.workloads[0].parameters[21].reveals.off", DeploymentValidationCodes.WrongType, "Value for reveals key 'off' must be an array but was String."),
            ("deployment.workloads[0].parameters[21].enumLabels.zz", DeploymentValidationCodes.SwitchKeyNotAnEnumValue, "parameter 'sw' enumLabels key 'zz' is not one of its enumValues."),
            ("deployment.workloads[0].parameters[21].reveals.zz", DeploymentValidationCodes.SwitchKeyNotAnEnumValue, "parameter 'sw' reveals key 'zz' is not one of its enumValues."),
            ("deployment.workloads[0].parameters[22].widget", DeploymentValidationCodes.SwitchKeyOnNonEnumParameter, "parameter 'nw' of type 'text' may not declare 'widget'; it belongs to 'enum' parameters only."),
            ("deployment.workloads[0].parameters[22].enumLabels", DeploymentValidationCodes.SwitchKeyOnNonEnumParameter, "parameter 'nw' of type 'text' may not declare 'enumLabels'; it belongs to 'enum' parameters only."),
            ("deployment.workloads[0].parameters[22].reveals", DeploymentValidationCodes.SwitchKeyOnNonEnumParameter, "parameter 'nw' of type 'text' may not declare 'reveals'; it belongs to 'enum' parameters only."),
            ("deployment.workloads[0].parameters[23].widget", DeploymentValidationCodes.WrongType, "Field 'widget' must be a string but was Number."),
            ("deployment.workloads[0].parameters[23].enumLabels", DeploymentValidationCodes.WrongType, "Field 'enumLabels' must be a JSON object but was Array."),
            ("deployment.workloads[0].parameters[23].reveals", DeploymentValidationCodes.WrongType, "Field 'reveals' must be a JSON object but was Array."),
            ("deployment.workloads[0].parameters[20].reveals", DeploymentValidationCodes.RevealedSectionNotDeclared, "parameter 'sw' reveals section 's1', which no parameter of this workload declares."),
            ("deployment.workloads[0].parameters[20].reveals", DeploymentValidationCodes.RevealedSectionNotDeclared, "parameter 'sw' reveals section 's2', which no parameter of this workload declares."));
    }

    [Fact]
    public void PodPatchFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "unsupportedPodPatch": [
                    1,
                    { "op": "teleport", "path": "/spec/x" },
                    { "op": "add", "path": "no-slash" },
                    { "op": "replace", "path": 3 },
                    { "op": "test", "path": "/a/~2" },
                    { "op": "move", "path": "/a" },
                    { "op": "copy", "path": "/a", "from": "bad" },
                    { "op": "remove", "path": "/a", "from": 3, "x": 1 },
                    { "path": "/a", "value": 1 },
                    { "op": 1, "path": "/a", "from": null },
                    {}
                  ]
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "unsupportedPodPatch": { "op": "add" }
                },
                {
                  "id": "w3",
                  "displayName": "W3",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "unsupportedPodPatch": null
                }
              ]
            }
            """,
            ("deployment.workloads[0].unsupportedPodPatch[0]", DeploymentValidationCodes.InvalidJsonPatch, "Each RFC 6902 operation must be a JSON object but was Number."),
            ("deployment.workloads[0].unsupportedPodPatch[1].op", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op 'teleport' is not one of add/remove/replace/move/copy/test."),
            ("deployment.workloads[0].unsupportedPodPatch[2].path", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op requires a valid JSON Pointer 'path' (e.g. /spec/hostPID)."),
            ("deployment.workloads[0].unsupportedPodPatch[2]", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op 'add' requires a 'value'."),
            ("deployment.workloads[0].unsupportedPodPatch[3].path", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op requires a valid JSON Pointer 'path' (e.g. /spec/hostPID)."),
            ("deployment.workloads[0].unsupportedPodPatch[3]", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op 'replace' requires a 'value'."),
            ("deployment.workloads[0].unsupportedPodPatch[4].path", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op requires a valid JSON Pointer 'path' (e.g. /spec/hostPID)."),
            ("deployment.workloads[0].unsupportedPodPatch[4]", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op 'test' requires a 'value'."),
            ("deployment.workloads[0].unsupportedPodPatch[5]", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op 'move' requires a 'from' JSON Pointer."),
            ("deployment.workloads[0].unsupportedPodPatch[6].from", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 'from' must be a valid JSON Pointer (e.g. /spec/x)."),
            ("deployment.workloads[0].unsupportedPodPatch[7].x", DeploymentValidationCodes.UnknownKey, "Unknown key 'x' — the deployment contract is closed."),
            ("deployment.workloads[0].unsupportedPodPatch[7].from", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 'from' must be a valid JSON Pointer (e.g. /spec/x)."),
            ("deployment.workloads[0].unsupportedPodPatch[8].op", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op '' is not one of add/remove/replace/move/copy/test."),
            ("deployment.workloads[0].unsupportedPodPatch[9].op", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op '' is not one of add/remove/replace/move/copy/test."),
            ("deployment.workloads[0].unsupportedPodPatch[10].op", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op '' is not one of add/remove/replace/move/copy/test."),
            ("deployment.workloads[0].unsupportedPodPatch[10].path", DeploymentValidationCodes.InvalidJsonPatch, "RFC 6902 op requires a valid JSON Pointer 'path' (e.g. /spec/hostPID)."),
            ("deployment.workloads[1].unsupportedPodPatch", DeploymentValidationCodes.WrongType, "Field 'unsupportedPodPatch' must be a JSON array (RFC 6902) but was Object."));
    }

    [Fact]
    public void CrossSectionFaults_AreReportedAfterTheParseFaultsInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "per-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "volumes": [ { "id": "data", "mountPath": "/data", "size": "1Gi", "criticality": "cache" } ],
                  "network": {
                    "hostNetwork": true,
                    "ports": [ { "name": "api", "port": 80, "protocol": "tcp" } ],
                    "attachments": [
                      { "parameter": "lanText" },
                      { "parameter": "resources.limits.memory" },
                      { "parameter": "ghostNet" },
                      { "parameter": "lanText" },
                      { "parameter": "lan" }
                    ]
                  },
                  "privileges": {
                    "hostDbus": true,
                    "runAsRoot": true,
                    "devices": [
                      { "parameter": "lanText" },
                      { "parameter": "resources.requests.cpu" },
                      { "parameter": "ghostDev" },
                      { "parameter": "multi", "maxCount": 3 },
                      { "parameter": "multi", "maxCount": 2 },
                      { "parameter": "single" }
                    ],
                    "hostPaths": [
                      { "parameter": "single", "mountPath": "/a" },
                      { "parameter": "network.attachments", "mountPath": "/b" },
                      { "parameter": "ghostHp", "mountPath": "/c" },
                      { "parameter": "sys", "mountPath": "/d" }
                    ]
                  },
                  "configMapMount": [
                    { "mountPath": "/c1", "parameter": "count" },
                    { "mountPath": "/c2", "parameter": "cmWithDefault" },
                    { "mountPath": "/c3", "parameter": "network.mode" },
                    { "mountPath": "/c4", "parameter": "ghostCm" },
                    { "mountPath": "/c5", "parameter": "lanText" }
                  ],
                  "env": [
                    { "name": "A", "from": "parameter:multi" },
                    { "name": "B", "from": "parameter:ghost" },
                    { "name": "C", "from": "parameter:nodeSelector" },
                    { "name": "D", "from": "bootstrap:workloadHost:nobody" },
                    { "name": "E", "from": "bootstrap:workloadHost:w2" },
                    { "name": "F", "from": "bootstrap:unknownKey" },
                    { "name": "G", "from": "bootstrap:mqttBrokerUrl" },
                    { "name": "H", "from": "literal:" },
                    { "name": "I", "from": "secret:x" },
                    { "name": "J", "from": "parameter:single" }
                  ],
                  "parameters": [
                    { "name": "lanText", "type": "text" },
                    { "name": "lan", "type": "networkAttachment" },
                    { "name": "multi", "type": "devicePath" },
                    { "name": "single", "type": "devicePath" },
                    { "name": "sys", "type": "hostPath" },
                    { "name": "count", "type": "integer" },
                    { "name": "cmWithDefault", "type": "text", "default": "cfg" },
                    { "name": "dbusHostPath", "type": "text", "default": "/etc/dbus" },
                    { "name": "nodeSelector", "type": "text", "required": true },
                    { "name": "security.userNamespace", "type": "boolean", "default": "true", "widget": "radio" },
                    { "name": "security.appArmorProfile", "type": "text", "default": "unconfined" },
                    { "name": "port.api.hostPort", "type": "integer", "default": "8080" },
                    { "name": "existingClaim.data", "type": "text", "default": "pvc", "required": true },
                    { "name": "volumeSize.data", "type": "storageSize", "hint": "fine" }
                  ]
                },
                {
                  "id": "w2",
                  "displayName": "W2",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "privileges": { "fsGroup": 1000 }
                },
                {
                  "id": "Bad_Id",
                  "displayName": "W3",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} }
                },
                {
                  "id": "w2",
                  "displayName": "W4",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "service",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} }
                },
                7
              ]
            }
            """,
            ("deployment.workloads[0].parameters[9].widget", DeploymentValidationCodes.SwitchKeyOnNonEnumParameter, "parameter 'security.userNamespace' of type 'boolean' may not declare 'widget'; it belongs to 'enum' parameters only."),
            ("deployment.workloads[0].parameters[11].default", DeploymentValidationCodes.InvalidParameterDefault, "parameter 'port.api.hostPort' default '8080' is not a valid default for a 'integer' parameter."),
            ("deployment.workloads[4]", DeploymentValidationCodes.NotAnObject, "Each workload must be a JSON object but was Number."),
            ("deployment.workloads[2].id", DeploymentValidationCodes.InvalidWorkloadId, "workload id 'Bad_Id' must match ^[a-z0-9-]{1,40}$."),
            ("deployment.workloads[3].id", DeploymentValidationCodes.DuplicateWorkloadId, "Duplicate workload id 'w2' within the deployment."),
            ("deployment.workloads[0].volumes", DeploymentValidationCodes.PerNodeVolumesForbidden, "kind 'per-node' forbids volumes[] (a DaemonSet cannot share one RWO PVC across nodes; use privileges.nodeLocalState)."),
            ("deployment.workloads[0].parameters[7].default", DeploymentValidationCodes.DisallowedPathPrefix, "dbusHostPath default '/etc/dbus' must be under /run/** or /var/run/**, never a host-control socket or container-runtime state directory under /run or /var/run (docker, docker.sock, containerd, crio, podman, k3s, k0s, cri-dockerd.sock, dockershim.sock, balena-engine, balena-engine.sock, balena.sock, libvirt, snapd.socket, snapd-snap.socket, systemd/private, user) or a directory holding one, and never a per-process /proc/<pid>, /proc/self or /proc/thread-self tree (a manifest cannot widen the mount)."),
            ("deployment.workloads[0].parameters[8]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'nodeSelector' reuses a reserved synthesized name; only 'default'/'hint' may be overridden, and 'required' only on nodeSelector, security.fsGroup, security.runAsGroup, security.runAsUser (type and visibility, including 'widget', 'enumLabels' and 'reveals', are fixed)."),
            ("deployment.workloads[0].parameters[9]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'security.userNamespace' reuses a reserved synthesized name; only 'default'/'hint' may be overridden, and 'required' only on nodeSelector, security.fsGroup, security.runAsGroup, security.runAsUser (type and visibility, including 'widget', 'enumLabels' and 'reveals', are fixed)."),
            ("deployment.workloads[0].parameters[9]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'security.userNamespace' may not change its default: the default stays 'false'."),
            ("deployment.workloads[0].parameters[10]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'security.appArmorProfile' may not declare a default: which AppArmor profile a container runs under is the operator's choice."),
            ("deployment.workloads[0].parameters[11]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'port.api.hostPort' may not declare a default: publishing a port on the host's interfaces is the operator's choice."),
            ("deployment.workloads[0].parameters[12]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'existingClaim.data' reuses a reserved synthesized name; only 'default'/'hint' may be overridden, and 'required' only on nodeSelector, security.fsGroup, security.runAsGroup, security.runAsUser (type and visibility, including 'widget', 'enumLabels' and 'reveals', are fixed)."),
            ("deployment.workloads[0].parameters[12]", DeploymentValidationCodes.ReservedParameterOverride, "parameter 'existingClaim.data' may not declare a default: a restore binding names an existing volume and only the operator may choose it."),
            ("deployment.workloads[0].privileges.devices[0].parameter", DeploymentValidationCodes.DeviceParameterNotDevicePath, "device parameter 'lanText' must be a declared parameter of type 'devicePath' (its value is constrained to /dev/**); it is declared as 'text'."),
            ("deployment.workloads[0].privileges.devices[1].parameter", DeploymentValidationCodes.DeviceParameterNotDevicePath, "device parameter 'resources.requests.cpu' is a reserved synthesized name and cannot back a host device; declare a 'devicePath' parameter instead."),
            ("deployment.workloads[0].privileges.devices[2].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "device references undeclared parameter 'ghostDev'."),
            ("deployment.workloads[0].privileges.devices", DeploymentValidationCodes.DuplicateDeviceParameter, "Duplicate device parameter 'multi'."),
            ("deployment.workloads[0].privileges.hostPaths[0].parameter", DeploymentValidationCodes.HostPathParameterNotHostPath, "hostPaths parameter 'single' must be a declared parameter of type 'hostPath' (its value is constrained to /sys/**, /proc/**, /run/**, /var/run/**, /dev/serial, or /dev/dri); it is declared as 'devicePath'."),
            ("deployment.workloads[0].privileges.hostPaths[1].parameter", DeploymentValidationCodes.HostPathParameterNotHostPath, "hostPaths parameter 'network.attachments' is a reserved synthesized name and cannot back a host mount; declare a 'hostPath' parameter instead."),
            ("deployment.workloads[0].privileges.hostPaths[2].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "hostPaths references undeclared parameter 'ghostHp'."),
            ("deployment.workloads[0].network.attachments[0].parameter", DeploymentValidationCodes.NetworkAttachmentParameterType, "network attachment parameter 'lanText' must be a declared parameter of type 'networkAttachment'; it is declared as 'text'."),
            ("deployment.workloads[0].network.attachments[1].parameter", DeploymentValidationCodes.NetworkAttachmentParameterType, "network attachment parameter 'resources.limits.memory' is a reserved synthesized name and cannot back an attachment; declare a 'networkAttachment' parameter instead."),
            ("deployment.workloads[0].network.attachments[2].parameter", DeploymentValidationCodes.NetworkAttachmentParameterMissing, "network attachment references undeclared parameter 'ghostNet'."),
            ("deployment.workloads[0].network.attachments[3].parameter", DeploymentValidationCodes.NetworkAttachmentParameterType, "network attachment parameter 'lanText' must be a declared parameter of type 'networkAttachment'; it is declared as 'text'."),
            ("deployment.workloads[0].network.attachments", DeploymentValidationCodes.NetworkAttachmentDuplicateParameter, "Duplicate network attachment parameter 'lanText'."),
            ("deployment.workloads[0].configMapMount[0].parameter", DeploymentValidationCodes.ConfigMapParameterNotText, "configMapMount parameter 'count' must be a declared parameter of type 'text' (it carries the operator-created ConfigMap's name); it is declared as 'integer'."),
            ("deployment.workloads[0].parameters[6].default", DeploymentValidationCodes.ConfigMapParameterDefault, "configMapMount parameter 'cmWithDefault' may not declare a default: the ConfigMap is one the operator creates and names."),
            ("deployment.workloads[0].configMapMount[2].parameter", DeploymentValidationCodes.ConfigMapParameterNotText, "configMapMount parameter 'network.mode' is a reserved synthesized name with fixed semantics and cannot carry a ConfigMap name; declare a 'text' parameter instead."),
            ("deployment.workloads[0].configMapMount[3].parameter", DeploymentValidationCodes.UndeclaredParameterReference, "configMapMount references undeclared parameter 'ghostCm'."),
            ("deployment.workloads[0].env[0].from", DeploymentValidationCodes.EnvBoundToMultiDeviceSlot, "env cannot bind to 'parameter:multi': it backs a device slot with maxCount 2, so the declared key binds no device — the chosen paths live only in the synthesized 'multi[0]'…'multi[1]' keys, which the renderer reads instead, and this variable would be empty. Declare a separate parameter for the value the workload needs, or set maxCount to 1."),
            ("deployment.workloads[0].env[1].from", DeploymentValidationCodes.UndeclaredParameterReference, "env references undeclared parameter 'ghost'."),
            ("deployment.workloads[0].env[3].from", DeploymentValidationCodes.UnknownBootstrapKey, "bootstrap:workloadHost:nobody references a workload not declared in this deployment."),
            ("deployment.workloads[0].env[5].from", DeploymentValidationCodes.UnknownBootstrapKey, "bootstrap key 'unknownKey' is not one the library or a registered extension validator declares. Declared keys: instanceId, mqttBrokerUrl, specHash, workloadHost:<id>."),
            ("deployment.workloads[0].env[8].from", DeploymentValidationCodes.InvalidEnvSource, "env.from 'secret:x' must start with 'parameter:', 'bootstrap:' or 'literal:'."),
            ("deployment.workloads[1].privileges.fsGroup", DeploymentValidationCodes.FsGroupWithoutVolumes, "privileges.fsGroup owns the volumes[] declared by the workload, and there are none."));
    }

    [Fact]
    public void SwitchFaults_AreReportedInOrder()
    {
        ShouldReport(
            $$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "w",
                  "displayName": "W",
                  "image": {
                    "ref": "reg/img",
                    "digest": "{{Digest}}"
                  },
                  "kind": "single-node",
                  "health": { "mode": "container" },
                  "extensions": { "reeve-test": {} },
                  "parameters": [
                    { "name": "sw", "type": "enum", "enumValues": [ "on", "off" ], "section": "main", "reveals": { "on": [ "adv", "main", "ghost" ], "off": [ "adv" ] } },
                    { "name": "sw2", "type": "enum", "enumValues": [ "x" ], "section": "adv", "reveals": { "x": [ "adv2", "extra" ] } },
                    { "name": "sw3", "type": "enum", "enumValues": [ "y" ], "section": "solo", "reveals": { "y": [ "extra" ] } },
                    { "name": "advReq", "type": "text", "section": "adv", "required": true },
                    { "name": "adv2", "type": "text", "section": "adv2" },
                    { "name": "extraReq", "type": "text", "section": "extra", "required": true },
                    { "name": "plain", "type": "text", "section": "solo", "required": true },
                    { "name": "empty", "type": "enum", "enumValues": [ "z" ], "section": "adv2", "reveals": { "z": [] } }
                  ]
                }
              ]
            }
            """,
            ("deployment.workloads[0].parameters[0].reveals", DeploymentValidationCodes.SwitchRevealsOwnSection, "parameter 'sw' reveals its own section 'main', which would hide the switch itself."),
            ("deployment.workloads[0].parameters[0].reveals", DeploymentValidationCodes.RevealedSectionNotDeclared, "parameter 'sw' reveals section 'ghost', which no parameter of this workload declares."),
            ("deployment.workloads[0].parameters[2].reveals", DeploymentValidationCodes.SectionRevealedByTwoSwitches, "section 'extra' is revealed by both 'sw2' and 'sw3'; a section has one switch."),
            ("deployment.workloads[0].parameters[1].section", DeploymentValidationCodes.SwitchInGatedSection, "switch 'sw2' sits in section 'adv', which is revealed by parameter 'sw'; nested switches are not supported."),
            ("deployment.workloads[0].parameters[3].required", DeploymentValidationCodes.RequiredParameterInGatedSection, "parameter 'advReq' is required but sits in section 'adv', which switch 'sw' can hide."),
            ("deployment.workloads[0].parameters[5].required", DeploymentValidationCodes.RequiredParameterInGatedSection, "parameter 'extraReq' is required but sits in section 'extra', which switch 'sw2' can hide."));
    }

    private static void ShouldReport(string json, params (string Path, string Code, string Message)[] expected)
    {
        using var document = JsonDocument.Parse(json);
        DeploymentManifestParser.Parse(document.RootElement, Validators, out var errors);
        errors.Should().Equal(expected.Select(e => new DeploymentValidationError(e.Path, e.Message, e.Code)));
    }

    private sealed class ReportingValidator(string @namespace, bool required, params string[] keys)
        : IWorkloadExtensionValidator
    {
        public string Namespace => @namespace;

        public bool Required => required;

        public IReadOnlySet<string> BootstrapKeys { get; } = keys.ToFrozenSet(StringComparer.Ordinal);

        public void Validate(
            JsonElement workload, JsonElement extension, string path, ICollection<DeploymentValidationError> errors)
        {
            if (extension.TryGetProperty("bad", out _))
                errors.Add(new($"{path}.bad", "The extension carries 'bad'.", "EXT_BAD"));
        }
    }
}
