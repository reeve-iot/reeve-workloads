using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Reeve.Workloads.Abstractions;

namespace Reeve.Workloads.EntityFrameworkCore.Persistence;

internal sealed class EfWorkloadsSchemaMigrator(WorkloadsDbContext dbContext) : IWorkloadsSchemaMigrator
{
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Registered only by AddEntityFrameworkStores, which carries RequiresDynamicCode.")]
    public Task MigrateAsync(CancellationToken cancellationToken = default)
        => dbContext.Database.MigrateAsync(cancellationToken);
}
