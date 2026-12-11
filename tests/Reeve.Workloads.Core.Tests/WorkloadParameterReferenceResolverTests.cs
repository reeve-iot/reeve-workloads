using AwesomeAssertions;
using NSubstitute;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Core;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Core.Tests;

public sealed class WorkloadParameterReferenceResolverTests
{
    [Fact]
    public async Task ReferenceValuesResolveForRenderingAndRemainReferencesForHashing()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:secrets:app#password", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("resolved-secret"));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);
        var inputs = new Dictionary<string, string?> { ["dbPassword"] = "ref:secrets:app#password" };

        var result = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, inputs, KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);

        result.Values["dbPassword"].Should().Be("resolved-secret");
        result.ReferencesForHash["dbPassword"].Should().Be("ref:secrets:app#password");
        result.UnpinnedReferences.Should().ContainKey("dbPassword");
    }

    [Fact]
    public async Task Resolver_pin_metadata_excludes_pinned_reference_from_rollout_guard()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:secrets:app#password@v7", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("resolved-secret", IsVersionPinned: true));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);

        var result = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "ref:secrets:app#password@v7" },
            KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);

        result.ReferencesForHash.Should().ContainKey("dbPassword");
        result.UnpinnedReferences.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolverFailureNamesTheReferenceAndReason()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:missing", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Failure(WorkloadReferenceFailureKind.NotFound, "secret not found"));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);

        Func<Task> act = async () =>
        {
            _ = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
                workload, new Dictionary<string, string?> { ["dbPassword"] = "ref:missing" },
                KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);
        };

        var error = await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>();
        error.Which.Reference.Should().Be("ref:missing");
        error.Which.Message.Should().Contain("NotFound").And.Contain("secret not found");
    }

    [Fact]
    public async Task LiteralPasswordIsNotSentToResolver()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);
        var result = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "literal" },
            KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);

        result.Values["dbPassword"].Should().Be("literal");
        result.ReferencesForHash.Should().BeEmpty();
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankSuccessDoesNotResolveToAnEmptyPassword(string resolvedValue)
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:blank", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success(resolvedValue));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);

        var act = async () => await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "ref:blank" },
            KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);

        var error = await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>();
        error.Which.FailureKind.Should().Be(WorkloadReferenceFailureKind.NotFound);
    }

    [Fact]
    public async Task A_reference_that_is_only_the_manifests_default_is_never_resolved()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("host-secret"));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: false, @default: "ref:vault:host-root-ca", type: WorkloadParameterType.Password)]);

        Func<Task> act = async () => _ = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?>(), KubernetesProvider.Descriptor, resolver, cancellationToken: CancellationToken.None);

        (await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>())
            .Which.FailureKind.Should().Be(WorkloadReferenceFailureKind.Forbidden);
        await resolver.DidNotReceive().ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_blank_operator_value_does_not_let_the_default_reference_through()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: false, @default: "ref:vault:host-root-ca", type: WorkloadParameterType.Password)]);

        Func<Task> act = async () => _ = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "  " }, KubernetesProvider.Descriptor, resolver,
            cancellationToken: CancellationToken.None);

        await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>();
        await resolver.DidNotReceive().ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_context_aware_resolver_is_told_which_workload_and_parameter_the_reference_is_for()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceContextResolver>();
        WorkloadParameterReferenceContext? seen = null;
        resolver.ResolveAsync("ref:secrets:app#password", Arg.Do<WorkloadParameterReferenceContext>(c => seen = c), Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("resolved-secret"));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);
        var groupInstanceId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var scope = new WorkloadParameterReferenceContext
        {
            WorkloadId = "ignored",
            ParameterName = "ignored",
            GroupId = "com.acme.app",
            GroupInstanceId = groupInstanceId,
            InstanceId = instanceId,
        };

        var result = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "ref:secrets:app#password" },
            KubernetesProvider.Descriptor, resolver, passwordParameterNames: null, scope, CancellationToken.None);

        result.Values["dbPassword"].Should().Be("resolved-secret");
        seen.Should().BeEquivalentTo(new WorkloadParameterReferenceContext
        {
            WorkloadId = workload.Id,
            ParameterName = "dbPassword",
            GroupId = "com.acme.app",
            GroupInstanceId = groupInstanceId,
            InstanceId = instanceId,
        });
        await resolver.DidNotReceive().ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_resolver_that_throws_makes_the_reference_unavailable_with_its_message()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:down", Arg.Any<CancellationToken>())
            .Returns<ValueTask<WorkloadReferenceResolution>>(_ => throw new InvalidOperationException("vault is down"));

        var act = async () => await ResolvePasswordAsync(resolver, "ref:down");

        var error = await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>();
        error.Which.FailureKind.Should().Be(WorkloadReferenceFailureKind.Unavailable);
        error.Which.FailureReason.Should().Be("vault is down");
        error.Which.Reference.Should().Be("ref:down");
    }

    [Fact]
    public async Task A_resolver_cancelled_by_the_callers_token_propagates_the_cancellation()
    {
        using var cts = new CancellationTokenSource();
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:slow", Arg.Any<CancellationToken>())
            .Returns<ValueTask<WorkloadReferenceResolution>>(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        var act = async () => await ResolvePasswordAsync(resolver, "ref:slow", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_resolver_that_throws_a_cancellation_nobody_asked_for_makes_the_reference_unavailable()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:timeout", Arg.Any<CancellationToken>())
            .Returns<ValueTask<WorkloadReferenceResolution>>(_ => throw new OperationCanceledException("upstream timeout"));

        var act = async () => await ResolvePasswordAsync(resolver, "ref:timeout");

        (await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>())
            .Which.FailureKind.Should().Be(WorkloadReferenceFailureKind.Unavailable);
    }

    [Fact]
    public async Task A_token_cancelled_before_resolution_stops_before_the_resolver_is_asked()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();

        var act = async () => await ResolvePasswordAsync(resolver, "ref:any", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await resolver.DidNotReceive().ResolveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_outcome_that_is_neither_success_nor_failure_makes_the_reference_unavailable()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:odd", Arg.Any<CancellationToken>())
            .Returns(new ValueTask<WorkloadReferenceResolution>(result: null!));

        var act = async () => await ResolvePasswordAsync(resolver, "ref:odd");

        var error = await act.Should().ThrowAsync<WorkloadParameterReferenceResolutionException>();
        error.Which.FailureKind.Should().Be(WorkloadReferenceFailureKind.Unavailable);
        error.Which.FailureReason.Should().Be("The resolver returned an invalid outcome.");
    }

    [Fact]
    public async Task A_password_the_operator_did_not_submit_but_the_caller_names_is_taken_from_the_submitted_values()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:extra", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("extra-secret"));
        var workload = DeploymentManifestBuilder.Workload();

        var result = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["undeclared"] = "ref:extra" },
            KubernetesProvider.Descriptor, resolver, passwordParameterNames: ["undeclared"], cancellationToken: CancellationToken.None);

        result.Values["undeclared"].Should().Be("extra-secret");
        result.ReferencesForHash["undeclared"].Should().Be("ref:extra");
    }

    [Fact]
    public async Task The_stored_spec_variant_resolves_references_the_same_way()
    {
        var resolver = Substitute.For<IWorkloadParameterReferenceResolver>();
        resolver.ResolveAsync("ref:secrets:app#password", Arg.Any<CancellationToken>())
            .Returns(new WorkloadReferenceResolution.Success("resolved-secret"));
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);

        var result = await WorkloadParameterReferenceResolutionHelper.ResolveForStoredSpecAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = "ref:secrets:app#password" },
            KubernetesProvider.Descriptor, resolver);

        result.Values["dbPassword"].Should().Be("resolved-secret");
        result.UnpinnedReferences.Should().ContainKey("dbPassword");
    }

    private static async Task ResolvePasswordAsync(
        IWorkloadParameterReferenceResolver resolver, string reference, CancellationToken cancellationToken = default)
    {
        var workload = DeploymentManifestBuilder.Workload(
            parameters: [DeploymentManifestBuilder.Param("dbPassword", required: true, type: WorkloadParameterType.Password)]);
        _ = await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
            workload, new Dictionary<string, string?> { ["dbPassword"] = reference },
            KubernetesProvider.Descriptor, resolver, cancellationToken: cancellationToken);
    }
}
