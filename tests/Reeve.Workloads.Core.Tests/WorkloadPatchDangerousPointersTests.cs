using AwesomeAssertions;
using Reeve.Workloads.Core.Preview;
using Xunit;

namespace Reeve.Workloads.Core.Tests;

public sealed class WorkloadPatchDangerousPointersTests
{
    private static System.Collections.Generic.IReadOnlyList<string> ExplanationsAt(string patch, string pointer)
        => WorkloadPatchDangerousPointers.Annotate(patch)
            .Where(a => a.JsonPointer == pointer)
            .Select(a => a.Explanation)
            .ToList();

    [Fact]
    public void ValueScan_flags_deprecated_serviceAccount_alias()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "serviceAccount": "admin" } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().Contain(e => e.Contains("cluster identity"),
                "the deprecated serviceAccount alias runs as a cluster identity, same as serviceAccountName");
    }

    [Fact]
    public void ValueScan_ignores_empty_serviceAccount_alias()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "serviceAccount": "" } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().BeEmpty("an empty serviceAccount alias grants no cluster identity");
    }

    [Fact]
    public void ValueScan_flags_automountServiceAccountToken_true()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "automountServiceAccountToken": true } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().Contain(e => e.Contains("service-account token") || e.Contains("cluster identity"),
                "mounting the service-account token is un-consented");
    }

    [Fact]
    public void ValueScan_ignores_automountServiceAccountToken_false()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "automountServiceAccountToken": false } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().BeEmpty("an explicit false is benign (respect boolean quieting)");
    }

    [Fact]
    public void ValueScan_flags_shareProcessNamespace_true()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "shareProcessNamespace": true } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().Contain(e => e.Contains("process namespace"),
                "a co-container could read the app container's token env");
    }

    [Fact]
    public void ValueScan_ignores_shareProcessNamespace_false()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec", "value": { "shareProcessNamespace": false } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec")
            .Should().BeEmpty("an explicit false is benign (respect boolean quieting)");
    }

    [Fact]
    public void ValueScan_flags_container_hostPort()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/containers/-",
                "value": { "name": "sneaky", "ports": [ { "containerPort": 8080, "hostPort": 9000 } ] } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/-")
            .Should().Contain(e => e.Contains("host port"),
                "a hostPort binding is an un-consented host surface");
    }

    [Fact]
    public void ValueScan_ignores_container_hostPort_zero()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/containers/-",
                "value": { "name": "quiet", "ports": [ { "containerPort": 8080, "hostPort": 0 } ] } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/-")
            .Should().BeEmpty("hostPort=0 is not a real host-port binding (respect zero quieting)");
    }

    [Fact]
    public void Remove_of_capabilities_drop_is_flagged()
    {
        const string patch = """
            [
              { "op": "remove", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop")
            .Should().NotBeEmpty("removing the drop-ALL baseline reverts to the default capability set");
    }

    [Fact]
    public void Remove_of_container_securityContext_is_flagged()
    {
        const string patch = """
            [
              { "op": "remove", "path": "/spec/template/spec/containers/0/securityContext" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext")
            .Should().NotBeEmpty("removing the whole container securityContext reverts to the insecure default");
    }

    [Fact]
    public void Remove_of_benign_path_is_not_flagged()
    {
        const string patch = """
            [
              { "op": "remove", "path": "/spec/template/spec/containers/0/resources/limits/cpu" }
            ]
            """;

        WorkloadPatchDangerousPointers.Annotate(patch)
            .Should().BeEmpty("a remove of a non-baseline path is benign");
    }

    [Fact]
    public void PathClassifier_flags_direct_shareProcessNamespace_true()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/shareProcessNamespace", "value": true }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/shareProcessNamespace")
            .Should().Contain(e => e.Contains("process namespace"),
                "a direct-pointer op targeting shareProcessNamespace must be highlighted, not only a whole-spec inject");
    }

    [Fact]
    public void PathClassifier_flags_direct_shareProcessNamespace_true_on_bare_pod()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/shareProcessNamespace", "value": true }
            ]
            """;

        ExplanationsAt(patch, "/spec/shareProcessNamespace")
            .Should().Contain(e => e.Contains("process namespace"));
    }

    [Fact]
    public void PathClassifier_ignores_direct_shareProcessNamespace_false()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/shareProcessNamespace", "value": false }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/shareProcessNamespace")
            .Should().BeEmpty("an explicit false is benign (respect boolean quieting)");
    }

    [Fact]
    public void PathClassifier_flags_direct_automountServiceAccountToken_true()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/automountServiceAccountToken", "value": true }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/automountServiceAccountToken")
            .Should().Contain(e => e.Contains("service-account token") || e.Contains("cluster identity"),
                "a direct-pointer op targeting automountServiceAccountToken must be highlighted");
    }

    [Fact]
    public void PathClassifier_ignores_direct_automountServiceAccountToken_false()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/automountServiceAccountToken", "value": false }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/automountServiceAccountToken")
            .Should().BeEmpty("an explicit false is benign (respect boolean quieting)");
    }

    [Fact]
    public void PathClassifier_flags_direct_serviceAccount_alias()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/serviceAccount", "value": "admin" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/serviceAccount")
            .Should().Contain(e => e.Contains("cluster identity"),
                "the deprecated serviceAccount alias runs as a cluster identity, same as serviceAccountName");
    }

    [Theory]
    [InlineData("serviceAccountName")]
    [InlineData("serviceAccount")]
    [InlineData("serviceAccountName", "")]
    [InlineData("serviceAccount", "")]
    public void PathClassifier_marks_both_service_account_fields_alike_whatever_the_value(string field, string value = "7")
    {
        var patch = $$"""
            [
              { "op": "add", "path": "/spec/template/spec/{{field}}", "value": {{System.Text.Json.JsonSerializer.Serialize(value)}} },
              { "op": "remove", "path": "/spec/template/spec/{{field}}" }
            ]
            """;

        ExplanationsAt(patch, $"/spec/template/spec/{field}")
            .Should().ContainSingle(e => e.Contains("cluster identity"));
    }

    [Theory]
    [InlineData("copy", "serviceAccountName")]
    [InlineData("copy", "serviceAccount")]
    [InlineData("move", "serviceAccountName")]
    [InlineData("move", "serviceAccount")]
    public void PathClassifier_marks_a_service_account_field_that_a_copy_or_move_writes(string op, string field)
    {
        var patch = $$"""
            [
              { "op": "{{op}}", "from": "/metadata/annotations/owner", "path": "/spec/template/spec/{{field}}" }
            ]
            """;

        ExplanationsAt(patch, $"/spec/template/spec/{field}")
            .Should().Contain(e => e.Contains("cluster identity"));
    }

    [Fact]
    public void PathClassifier_flags_direct_container_hostPort_nonzero()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/ports/0/hostPort", "value": 9000 }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/ports/0/hostPort")
            .Should().Contain(e => e.Contains("host port"),
                "a direct-pointer op setting a non-zero hostPort must be highlighted");
    }

    [Fact]
    public void PathClassifier_ignores_direct_container_hostPort_zero()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/ports/0/hostPort", "value": 0 }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/ports/0/hostPort")
            .Should().BeEmpty("hostPort=0 is not a real host-port binding");
    }

    [Fact]
    public void ValueScan_flags_runAsNonRoot_false_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext",
                "value": { "runAsNonRoot": false } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext")
            .Should().Contain(e => e.Contains("root"),
                "setting runAsNonRoot:false stops enforcing non-root — as dangerous as removing it");
    }

    [Fact]
    public void PathClassifier_flags_direct_runAsNonRoot_false_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/runAsNonRoot",
                "value": false }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/runAsNonRoot")
            .Should().Contain(e => e.Contains("root"),
                "setting runAsNonRoot:false directly stops enforcing non-root");
    }

    [Fact]
    public void PathClassifier_ignores_direct_runAsNonRoot_true_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/runAsNonRoot",
                "value": true }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/runAsNonRoot")
            .Should().BeEmpty("runAsNonRoot:true is the hardened baseline value, not a danger");
    }

    [Fact]
    public void ValueScan_flags_seccompProfile_unconfined_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext",
                "value": { "seccompProfile": { "type": "Unconfined" } } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext")
            .Should().Contain(e => e.Contains("syscall") || e.Contains("Unconfined") || e.Contains("seccomp"),
                "setting seccompProfile.type Unconfined restores the full syscall surface");
    }

    [Fact]
    public void ValueScan_ignores_seccompProfile_runtimedefault_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext",
                "value": { "seccompProfile": { "type": "RuntimeDefault" } } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext")
            .Should().BeEmpty("RuntimeDefault is the confining baseline type, not a danger");
    }

    [Fact]
    public void ValueScan_ignores_seccompProfile_localhost_set()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext",
                "value": { "seccompProfile": { "type": "Localhost", "localhostProfile": "p.json" } } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext")
            .Should().BeEmpty("Localhost is a confining baseline type, not a danger");
    }

    [Fact]
    public void ValueScan_flags_capabilities_drop_weakened_to_empty()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop",
                "value": [] }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop")
            .Should().NotBeEmpty("emptying capabilities.drop loses the drop-ALL baseline (restores the default caps)");
    }

    [Fact]
    public void ValueScan_flags_capabilities_drop_weakened_dropping_first_element()
    {
        const string patch = """
            [
              { "op": "remove", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop/0" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop/0")
            .Should().NotBeEmpty("removing an element of capabilities.drop can drop the ALL baseline");
    }

    [Fact]
    public void ValueScan_flags_capabilities_drop_weakened_to_non_all()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop",
                "value": [ "NET_RAW" ] }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop")
            .Should().NotBeEmpty("a drop set that no longer drops ALL loses the baseline");
    }

    [Fact]
    public void ValueScan_flags_capabilities_drop_index_replaced_with_non_all_scalar()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop/0",
                "value": "NET_RAW" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop/0")
            .Should().NotBeEmpty("replacing the ALL drop element with a narrower capability loses the drop-ALL baseline");
    }

    [Fact]
    public void ValueScan_ignores_capabilities_drop_index_set_to_all()
    {
        const string patch = """
            [
              { "op": "replace", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop/0",
                "value": "ALL" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop/0")
            .Should().BeEmpty("a drop element set to ALL still drops ALL — not a danger");
    }

    [Fact]
    public void ValueScan_ignores_capabilities_drop_index_added_with_non_all_scalar()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/containers/0/securityContext/capabilities/drop/-",
                "value": "NET_RAW" }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/containers/0/securityContext/capabilities/drop/-")
            .Should().BeEmpty("an add inserts an element and preserves the ALL baseline — not a danger");
    }

    [Fact]
    public void ValueScan_flags_projected_serviceAccountToken_volume()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/volumes/-",
                "value": { "name": "kube-api", "projected": { "sources": [ { "serviceAccountToken": { "path": "token" } } ] } } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/volumes/-")
            .Should().Contain(e => e.Contains("service-account token") || e.Contains("cluster identity"),
                "a projected serviceAccountToken source injects a cluster identity (bypasses the automount gate)");
    }

    [Fact]
    public void ValueScan_ignores_benign_projected_configmap_volume()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/volumes/-",
                "value": { "name": "cfg", "projected": { "sources": [ { "configMap": { "name": "app-config" } } ] } } }
            ]
            """;

        ExplanationsAt(patch, "/spec/template/spec/volumes/-")
            .Should().BeEmpty("a benign projected configMap source is not a token surface");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("{ \"op\": \"add\", \"path\": \"/spec/hostPID\", \"value\": true }")]
    [InlineData("\"/spec/hostPID\"")]
    public void A_body_that_is_not_an_op_array_yields_no_annotation(string? body)
        => WorkloadPatchDangerousPointers.Annotate(body).Should().BeEmpty();

    [Fact]
    public void An_op_without_a_usable_path_is_skipped_and_the_rest_are_still_scanned()
    {
        const string patch = """
            [
              "not an object",
              { "op": "add", "value": { "hostPID": true } },
              { "op": "add", "path": 7, "value": { "hostPID": true } },
              { "op": "add", "path": "", "value": { "hostPID": true } },
              { "op": "add", "path": "/spec/hostPID", "value": true }
            ]
            """;

        var annotations = WorkloadPatchDangerousPointers.Annotate(patch);

        annotations.Should().ContainSingle().Which.JsonPointer.Should().Be("/spec/hostPID");
    }

    [Theory]
    [InlineData("/spec/hostPID", "host process namespace")]
    [InlineData("/spec/template/spec/hostIPC", "host IPC namespace")]
    [InlineData("/spec/hostNetwork", "host network stack")]
    [InlineData("/spec/template/spec/serviceAccountName", "cluster identity")]
    [InlineData("/spec/template/spec/containers/0/securityContext/privileged", "root on the node")]
    [InlineData("/spec/template/spec/containers/0/securityContext/allowPrivilegeEscalation", "more privileges")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/add", "extra Linux capabilities")]
    [InlineData("/spec/template/spec/containers/0/securityContext/runAsUser", "UID 0")]
    [InlineData("/spec/template/spec/volumes/0/hostPath", "host directory")]
    public void A_path_naming_a_dangerous_field_is_annotated_even_when_the_op_carries_no_value(string pointer, string explanation)
    {
        var patch = $$"""[ { "op": "remove", "path": "{{pointer}}" } ]""";

        ExplanationsAt(patch, pointer).Should().Contain(e => e.Contains(explanation));
    }

    [Fact]
    public void The_same_explanation_is_reported_once_per_pointer()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/containers/-",
                "value": { "securityContext": { "privileged": true }, "other": { "securityContext": { "privileged": true } } } },
              { "op": "add", "path": "/spec/template/spec/containers/-",
                "value": { "securityContext": { "privileged": true } } }
            ]
            """;

        var annotations = WorkloadPatchDangerousPointers.Annotate(patch);

        annotations.Should().ContainSingle(a => a.Explanation.Contains("root on the node"));
    }

    [Fact]
    public void Path_findings_come_before_value_findings_of_the_same_op()
    {
        const string patch = """
            [
              { "op": "add", "path": "/spec/template/spec/hostNetwork", "value": { "privileged": true } }
            ]
            """;

        var annotations = WorkloadPatchDangerousPointers.Annotate(patch);

        annotations.Should().HaveCount(2);
        annotations[0].Explanation.Should().Contain("host network stack");
        annotations[1].Explanation.Should().Contain("root on the node");
    }

    [Theory]
    [InlineData("/spec/template/spec/containers/0/securityContext/seccompProfile/type", "\"Unconfined\"", "Unconfined")]
    [InlineData("/spec/template/spec/containers/0/securityContext/seccompProfile/type", "\"RuntimeDefault\"", null)]
    [InlineData("/spec/template/spec/containers/0/securityContext/seccompProfile/type", "\"Localhost\"", null)]
    [InlineData("/spec/template/spec/containers/0/ports/0/hostPort", "8080", "binds a host port")]
    [InlineData("/spec/template/spec/containers/0/ports/0/hostPort", "0", null)]
    [InlineData("/spec/template/spec/containers/0/ports/0/hostPort", "\"8080\"", null)]
    [InlineData("/spec/template/spec/containers/0/ports/hostPort", "8080", null)]
    [InlineData("/spec/template/spec/containers/0/securityContext/runAsNonRoot", "false", "may run as root")]
    [InlineData("/spec/template/spec/containers/0/securityContext/runAsNonRoot", "true", null)]
    [InlineData("/spec/serviceAccount", "\"admin\"", "cluster identity")]
    [InlineData("/spec/serviceAccount", "\"\"", "cluster identity")]
    [InlineData("/spec/serviceAccount", "7", "cluster identity")]
    [InlineData("/spec/shareProcessNamespace", "true", "process namespace across containers")]
    [InlineData("/spec/template/spec/automountServiceAccountToken", "true", "service-account token")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop", "[\"NET_RAW\"]", "weakens")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop", "[\"ALL\"]", null)]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop/0", "\"NET_RAW\"", "weakens")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop/0", "\"ALL\"", null)]
    public void A_leaf_value_is_judged_by_its_pointer_and_its_kind(string pointer, string value, string? expected)
    {
        var patch = $$"""[ { "op": "replace", "path": "{{pointer}}", "value": {{value}} } ]""";

        var explanations = ExplanationsAt(patch, pointer);

        if (expected is null)
        {
            explanations.Should().BeEmpty();
        }
        else
        {
            explanations.Should().Contain(e => e.Contains(expected));
        }
    }

    [Theory]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop/0")]
    [InlineData("/spec/template/spec/containers/0/securityContext/capabilities/drop/-")]
    [InlineData("/spec/template/spec/containers/0/securityContext/allowPrivilegeEscalation")]
    [InlineData("/spec/template/spec/containers/0/securityContext/runAsNonRoot")]
    [InlineData("/spec/template/spec/containers/0/securityContext/seccompProfile")]
    public void Removing_a_hardening_field_is_flagged_as_removing_the_baseline(string pointer)
    {
        var patch = $$"""[ { "op": "remove", "path": "{{pointer}}" } ]""";

        ExplanationsAt(patch, pointer).Should().Contain(e => e.Contains("hardened security baseline"));
    }

    [Fact]
    public void Removing_an_unrelated_index_under_a_drop_list_sibling_is_not_flagged()
    {
        const string pointer = "/spec/template/spec/containers/0/securityContext/capabilities/add/0";
        var patch = $$"""[ { "op": "remove", "path": "{{pointer}}" } ]""";

        ExplanationsAt(patch, pointer).Should().NotContain(e => e.Contains("hardened security baseline"));
    }
}
