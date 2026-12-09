namespace Reeve.Workloads.EntityFrameworkCore.Persistence;

internal static class WorkloadsStoreAot
{
    internal const string Unsupported =
        "The Reeve workloads EF Core store builds its model and its queries at run time, which Entity Framework Core "
        + "does by generating code; the package ships no compiled model and no precompiled queries, so the store is "
        + "not NativeAOT-compatible. A NativeAOT host implements the repository ports itself or runs the store in "
        + "a JIT process.";
}
