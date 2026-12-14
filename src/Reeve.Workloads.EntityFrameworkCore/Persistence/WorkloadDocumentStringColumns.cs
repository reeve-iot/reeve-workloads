using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Reeve.Workloads.Abstractions.Domain.Entities.Documents;

namespace Reeve.Workloads.EntityFrameworkCore.Persistence;

internal static class WorkloadDocumentStringColumns
{
    private static readonly WorkloadDocumentJsonContext Json = WorkloadDocumentJsonContext.Default;

    internal static JsonSerializerOptions Options => Json.Options;

    private static readonly Dictionary<Type, Action<ModelBuilder, WorkloadsJsonColumn>> Mappers = new()
    {
        [typeof(WorkloadStringMapDocument)] = (builder, column) => Map(builder, column, Json.WorkloadStringMapDocument),
        [typeof(WorkloadAttachmentPinDocument)] = (builder, column) => Map(builder, column, Json.WorkloadAttachmentPinDocument),
        [typeof(WorkloadDegradationsDocument)] = (builder, column) => Map(builder, column, Json.WorkloadDegradationsDocument),
        [typeof(RetainedVolumesSnapshotDocument)] = (builder, column) => Map(builder, column, Json.RetainedVolumesSnapshotDocument),
        [typeof(WorkloadSpecMapDocument)] = (builder, column) => Map(builder, column, Json.WorkloadSpecMapDocument),
        [typeof(WorkloadParameterMapDocument)] = (builder, column) => Map(builder, column, Json.WorkloadParameterMapDocument),
        [typeof(WorkloadUpdateEvidenceDocument)] = (builder, column) => Map(builder, column, Json.WorkloadUpdateEvidenceDocument),
        [typeof(PipelineJournalDocument)] = (builder, column) => Map(builder, column, Json.PipelineJournalDocument),
        [typeof(GateClockStateDocument)] = (builder, column) => Map(builder, column, Json.GateClockStateDocument),
    };

    public static void MapAll(ModelBuilder modelBuilder)
    {
        foreach (var column in WorkloadsModelContract.JsonDocumentColumns)
        {
            var declared = column.EntityType.GetProperty(column.PropertyName)
                ?? throw new InvalidOperationException(
                    $"'{column.EntityType.Name}' has no property '{column.PropertyName}' to map as a document.");
            var documentType = Nullable.GetUnderlyingType(declared.PropertyType) ?? declared.PropertyType;
            var map = Mappers.GetValueOrDefault(documentType)
                ?? throw new InvalidOperationException(
                    $"'{column.EntityType.Name}.{column.PropertyName}' is a '{documentType.Name}' document, which has "
                    + "no string-column mapping. Add the type to WorkloadDocumentStringColumns and to "
                    + "WorkloadDocumentJsonContext.");
            map(modelBuilder, column);
        }
    }

    private static void Map<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)] TDocument>(ModelBuilder modelBuilder, WorkloadsJsonColumn column, JsonTypeInfo<TDocument> info)
        where TDocument : class
    {
        var converter = new ValueConverter<TDocument?, string?>(
            document => document == null ? null : JsonSerializer.Serialize(document, info),
            column => column == null ? null : JsonSerializer.Deserialize(column, info));

        var comparer = new ValueComparer<TDocument?>(
            (left, right) => (left == null ? null : JsonSerializer.Serialize(left, info))
                == (right == null ? null : JsonSerializer.Serialize(right, info)),
            document => document == null
                ? 0
                : JsonSerializer.Serialize(document, info).GetHashCode(StringComparison.Ordinal),
            document => document == null
                ? null
                : JsonSerializer.Deserialize(JsonSerializer.Serialize(document, info), info));

        modelBuilder.Entity(column.EntityType)
            .Property<TDocument?>(column.PropertyName)
            .HasConversion(converter)
            .Metadata.SetValueComparer(comparer);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.General, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkloadStringMapDocument))]
[JsonSerializable(typeof(WorkloadAttachmentPinDocument))]
[JsonSerializable(typeof(WorkloadDegradationsDocument))]
[JsonSerializable(typeof(RetainedVolumesSnapshotDocument))]
[JsonSerializable(typeof(WorkloadSpecMapDocument))]
[JsonSerializable(typeof(WorkloadParameterMapDocument))]
[JsonSerializable(typeof(WorkloadUpdateEvidenceDocument))]
[JsonSerializable(typeof(PipelineJournalDocument))]
[JsonSerializable(typeof(GateClockStateDocument))]
internal sealed partial class WorkloadDocumentJsonContext : JsonSerializerContext;
