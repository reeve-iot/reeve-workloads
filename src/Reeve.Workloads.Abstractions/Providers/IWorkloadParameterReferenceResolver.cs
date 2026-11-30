namespace Reeve.Workloads.Abstractions.Providers;

/// <summary>Resolves an opaque workload parameter reference supplied by the host.</summary>
public interface IWorkloadParameterReferenceResolver
{
    /// <summary>Resolves one reference without interpreting its format.</summary>
    ValueTask<WorkloadReferenceResolution> ResolveAsync(string reference, CancellationToken cancellationToken = default);
}

/// <summary>A resolver that is told which workload and parameter a reference is resolved for. When the registered
/// <see cref="IWorkloadParameterReferenceResolver"/> also implements this interface, the library calls
/// <see cref="ResolveAsync(string, WorkloadParameterReferenceContext, CancellationToken)"/> instead of the
/// context-free overload. A host should implement it and authorize the reference against the context (for example,
/// that the reference belongs to the instance's installation) rather than resolve any reference it is handed.</summary>
public interface IWorkloadParameterReferenceContextResolver : IWorkloadParameterReferenceResolver
{
    /// <summary>Resolves one reference for the workload and parameter in <paramref name="context"/>.</summary>
    ValueTask<WorkloadReferenceResolution> ResolveAsync(
        string reference,
        WorkloadParameterReferenceContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>Who a password reference is resolved for. Only operator-supplied values reach a resolver: a reference
/// that is a manifest default is refused before the resolver is called.</summary>
public sealed record WorkloadParameterReferenceContext
{
    /// <summary>The declaring workload's id in the manifest.</summary>
    public required string WorkloadId { get; init; }

    /// <summary>The password parameter the reference was entered for.</summary>
    public required string ParameterName { get; init; }

    /// <summary>The module (group) id, when known.</summary>
    public string? GroupId { get; init; }

    /// <summary>The module (group) instance id, when known.</summary>
    public Guid? GroupInstanceId { get; init; }

    /// <summary>The workload instance id, when known. Null while an update or install is planned for a workload that
    /// has no instance row yet.</summary>
    public Guid? InstanceId { get; init; }

    /// <summary>The acting user, when an operator request triggered the resolution; null for a reconcile pass or any
    /// other background work.</summary>
    public Guid? ActorUserId { get; init; }
}

/// <summary>The outcome of resolving a workload parameter reference.</summary>
public abstract record WorkloadReferenceResolution
{
    private WorkloadReferenceResolution() { }

    /// <summary>A reference resolved to its value.</summary>
    public sealed record Success(string Value, bool IsVersionPinned = false) : WorkloadReferenceResolution;

    /// <summary>A reference could not be resolved.</summary>
    public sealed record Failure(WorkloadReferenceFailureKind Kind, string Reason) : WorkloadReferenceResolution;
}

/// <summary>The reason a workload parameter reference could not be resolved.</summary>
public enum WorkloadReferenceFailureKind
{
    NotFound,
    Forbidden,
    Unavailable,
    UnknownProvider,
}
