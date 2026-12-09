using System.Text.Json;
using MS.Microservice.Persistence.EFCore.Auditing;
using Riok.Mapperly.Abstractions;

namespace MS.Microservice.Lab.Controller;

public sealed record AuditDemoRecord(Guid Id, int SaveSequence, string Action, string Actor, string ResourceType,
    string ResourceId, AuditChangeKind Kind, DateTimeOffset OccurredAtUtc, JsonElement Changes);

[Mapper(RequiredMappingStrategy = RequiredMappingStrategy.Target)]
internal static partial class AuditDemoRecordMapper
{
    [MapProperty(nameof(AuditRecord.OccurredAtUtcTicks), nameof(AuditDemoRecord.OccurredAtUtc), Use = nameof(FromUtcTicks))]
    [MapProperty(nameof(AuditRecord.ChangesJson), nameof(AuditDemoRecord.Changes), Use = nameof(ParseChanges))]
    internal static partial AuditDemoRecord ToResponse(AuditRecord record);

    private static DateTimeOffset FromUtcTicks(long ticks) => new(ticks, TimeSpan.Zero);

    private static JsonElement ParseChanges(string json) => JsonSerializer.Deserialize<JsonElement>(json);
}
