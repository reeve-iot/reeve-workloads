using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Reeve.Workloads.EntityFrameworkCore.PostgreSql.Migrations;

/// <inheritdoc />
public partial class WorkloadFeatureDegradations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "degradations_document",
            schema: "workloads",
            table: "workload_instances",
            type: "jsonb",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "degradations_document",
            schema: "workloads",
            table: "workload_instances");
    }
}
