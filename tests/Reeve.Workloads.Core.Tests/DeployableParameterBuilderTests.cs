using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using NSubstitute;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Core.Tests;

public sealed class DeployableParameterBuilderTests
{
    private readonly IWorkloadParameterReferenceResolver references = Substitute.For<IWorkloadParameterReferenceResolver>();
    private readonly DeployableParameterBuilder builder;

    public DeployableParameterBuilderTests()
        => builder = new DeployableParameterBuilder(
            new WorkloadParameterSecretCodec(new EphemeralDataProtectionProvider()), references);

    [Theory]
    [InlineData("Reconcile")]
    [InlineData("UpdateCandidate")]
    [InlineData("RollbackTargetRender")]
    public async Task A_policy_violation_in_a_context_that_validates_policies_is_refused(string contextName)
    {
        var context = Enum.Parse<DeployableParameterApplyContext>(contextName);
        var act = async () => await builder.BuildAsync(
            WorkloadWithSerialPort(), SerialPortOutsideDev(), KubernetesProvider.Descriptor, context);

        await act.Should().ThrowAsync<WorkloadParameterResolutionException>();
    }

    [Theory]
    [InlineData("IntentReplay")]
    [InlineData("UpdateRollback")]
    [InlineData("RolloutApproval")]
    public async Task A_policy_violation_in_a_stored_spec_context_is_recorded_not_refused(string contextName)
    {
        var context = Enum.Parse<DeployableParameterApplyContext>(contextName);
        var result = await builder.BuildAsync(
            WorkloadWithSerialPort(), SerialPortOutsideDev(), KubernetesProvider.Descriptor, context);

        result.StoredSpecPolicyFallbackParameter.Should().Be("serial");
        result.Context.Should().Be(context);
    }

    [Fact]
    public async Task A_stored_spec_context_with_nothing_violated_records_no_fallback()
    {
        var result = await builder.BuildAsync(
            WorkloadWithSerialPort(),
            new Dictionary<string, string?> { ["serial"] = "/dev/ttyUSB0" },
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.IntentReplay);

        result.StoredSpecPolicyFallbackParameter.Should().BeNull();
        result.Values["serial"].Should().Be("/dev/ttyUSB0");
    }

    [Fact]
    public async Task A_password_violation_in_a_stored_spec_context_is_still_refused()
    {
        var workload = DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges { Devices = [new WorkloadDevice { Parameter = "serial" }] },
            parameters: [DeploymentManifestBuilder.Param("serial", required: false, type: WorkloadParameterType.Password)]);

        var act = async () => await builder.BuildAsync(
            workload, SerialPortOutsideDev(), KubernetesProvider.Descriptor, DeployableParameterApplyContext.IntentReplay);

        await act.Should().ThrowAsync<WorkloadParameterResolutionException>();
    }

    [Theory]
    [InlineData("IntentReplay")]
    [InlineData("Reconcile")]
    public async Task A_refused_password_value_is_never_part_of_the_exception_message(string contextName)
    {
        var context = Enum.Parse<DeployableParameterApplyContext>(contextName);
        var workload = DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges { Devices = [new WorkloadDevice { Parameter = "serial" }] },
            parameters: [DeploymentManifestBuilder.Param("serial", required: false, type: WorkloadParameterType.Password)]);

        var codec = new WorkloadParameterSecretCodec(new EphemeralDataProtectionProvider());
        var stored = codec.Protect(workload, new Dictionary<string, string?> { ["serial"] = "hunter2-/etc/passwd" });

        var act = async () => await new DeployableParameterBuilder(codec, references).BuildAsync(
            workload, stored, KubernetesProvider.Descriptor, context);

        var thrown = (await act.Should().ThrowAsync<WorkloadParameterResolutionException>()).Which;
        thrown.ParameterName.Should().Be("serial");
        thrown.Message.Should().Contain("serial").And.NotContain("hunter2");
    }

    [Fact]
    public async Task A_parameter_retyped_away_from_password_still_never_shows_its_stored_password_in_the_message()
    {
        var codec = new WorkloadParameterSecretCodec(new EphemeralDataProtectionProvider());
        var passwordSchema = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("serial", required: false, type: WorkloadParameterType.Password)]);
        var stored = codec.Protect(passwordSchema, new Dictionary<string, string?> { ["serial"] = "hunter2-/etc/passwd" });
        var retyped = WorkloadWithSerialPort();

        var act = async () => await new DeployableParameterBuilder(codec, references).BuildAsync(
            retyped,
            stored,
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            storedSchema: passwordSchema,
            passwordParameterNames: ["serial"]);

        var thrown = (await act.Should().ThrowAsync<WorkloadParameterResolutionException>()).Which;
        thrown.Message.Should().Contain("serial").And.NotContain("hunter2");
    }

    [Fact]
    public async Task A_password_violation_on_an_indexed_device_key_in_a_stored_spec_context_is_still_refused()
    {
        var workload = DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges { Devices = [new WorkloadDevice { Parameter = "serial", MaxCount = 2 }] },
            parameters: [DeploymentManifestBuilder.Param("serial", required: false, type: WorkloadParameterType.Password)]);
        var codec = new WorkloadParameterSecretCodec(new EphemeralDataProtectionProvider());
        var stored = codec.Protect(workload, new Dictionary<string, string?> { ["serial[1]"] = "/etc/passwd" });

        var act = async () => await new DeployableParameterBuilder(codec, references).BuildAsync(
            workload, stored, KubernetesProvider.Descriptor, DeployableParameterApplyContext.IntentReplay,
            passwordParameterNames: ["serial"]);

        await act.Should().ThrowAsync<WorkloadParameterResolutionException>();
    }

    [Fact]
    public async Task A_submitted_password_the_manifest_does_not_declare_reaches_the_values_of_a_named_password()
    {
        var result = await builder.BuildAsync(
            DeploymentManifestBuilder.Workload(),
            new Dictionary<string, string?>(),
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            submitted: new Dictionary<string, string?> { ["legacyPassword"] = "s3cret" },
            passwordParameterNames: ["legacyPassword"]);

        result.Values["legacyPassword"].Should().Be("s3cret");
        result.PasswordNames.Should().BeEquivalentTo(["legacyPassword"]);
    }

    [Fact]
    public async Task A_masked_submitted_password_does_not_replace_anything()
    {
        var result = await builder.BuildAsync(
            DeploymentManifestBuilder.Workload(),
            new Dictionary<string, string?>(),
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            submitted: new Dictionary<string, string?> { ["legacyPassword"] = "***" },
            passwordParameterNames: ["legacyPassword"]);

        result.Values.Should().NotContainKey("legacyPassword");
    }

    [Fact]
    public async Task An_ambiguous_submitted_password_is_not_taken()
    {
        var result = await builder.BuildAsync(
            DeploymentManifestBuilder.Workload(),
            new Dictionary<string, string?>(),
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            submitted: new Dictionary<string, string?> { ["legacyPassword"] = "s3cret" },
            ambiguousKeys: new HashSet<string>(StringComparer.Ordinal) { "legacyPassword" },
            passwordParameterNames: ["legacyPassword"]);

        result.Values.Should().NotContainKey("legacyPassword");
    }

    [Fact]
    public async Task A_submitted_password_that_is_not_named_is_not_taken()
    {
        var result = await builder.BuildAsync(
            DeploymentManifestBuilder.Workload(),
            new Dictionary<string, string?>(),
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            submitted: new Dictionary<string, string?> { ["legacyPassword"] = "s3cret" },
            passwordParameterNames: ["other"]);

        result.Values.Should().NotContainKey("legacyPassword");
    }

    [Fact]
    public async Task A_declared_parameter_submitted_alongside_named_passwords_keeps_its_own_resolution()
    {
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("name", required: false, @default: "fallback")]);

        var result = await builder.BuildAsync(
            workload,
            new Dictionary<string, string?>(),
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile,
            submitted: new Dictionary<string, string?> { ["name"] = "web", ["legacyPassword"] = "s3cret" },
            passwordParameterNames: ["legacyPassword"]);

        result.Values["name"].Should().Be("web");
        result.Values["legacyPassword"].Should().Be("s3cret");
    }

    private static WorkloadManifest WorkloadWithSerialPort()
        => DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges { Devices = [new WorkloadDevice { Parameter = "serial" }] },
            parameters: [DeploymentManifestBuilder.Param("serial", required: false, type: WorkloadParameterType.DevicePath)]);

    private static Dictionary<string, string?> SerialPortOutsideDev()
        => new() { ["serial"] = "/etc/passwd" };
}
