using System.Text.Json;
using Ims.Shared.Events;
using Ims.Shared.Security;

namespace Ims.Api.Infrastructure;

public interface IAuditContext
{
    Guid? OrgId { get; }
    Guid? BranchId { get; }
    Guid? UserId { get; }
    Guid? DeviceId { get; }
    string Actor { get; }
    string? IpAddress { get; }
}

public sealed class HttpAuditContext : IAuditContext
{
    private readonly ICurrentUser _currentUser;

    public HttpAuditContext(ICurrentUser currentUser) => _currentUser = currentUser;

    public Guid? OrgId => _currentUser.OrgId;
    public Guid? BranchId => _currentUser.BranchId;
    public Guid? UserId => _currentUser.UserId;
    public Guid? DeviceId => _currentUser.DeviceId;
    public string Actor => _currentUser.Email ?? _currentUser.FullName ?? "system";
    public string? IpAddress => _currentUser.IpAddress;
}

public sealed class NullAuditContext : IAuditContext
{
    public static NullAuditContext Instance { get; } = new();
    public Guid? OrgId => null;
    public Guid? BranchId => null;
    public Guid? UserId => null;
    public Guid? DeviceId => null;
    public string Actor => "system";
    public string? IpAddress => null;
}

public sealed class NullDomainEventDispatcher : IDomainEventDispatcher
{
    public static NullDomainEventDispatcher Instance { get; } = new();
    public Task DispatchAsync(IReadOnlyList<IDomainEvent> domainEvents, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public static class AuditSerialization
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] SensitiveFragments =
    {
        "password", "pinhash", "tokenhash", "secret", "credential", "encrypted"
    };

    public static bool IsSensitive(string propertyName)
    {
        var normalized = propertyName.Replace("_", string.Empty).ToLowerInvariant();
        return SensitiveFragments.Any(f => normalized.Contains(f, StringComparison.Ordinal));
    }

    public static string? SerializeValues(IDictionary<string, object?>? values)
    {
        if (values is null) return null;
        var redacted = new Dictionary<string, object?>(values.Count, StringComparer.Ordinal);
        foreach (var kv in values)
            redacted[kv.Key] = IsSensitive(kv.Key) ? "[REDACTED]" : kv.Value;
        return JsonSerializer.Serialize(redacted, JsonOptions);
    }

    public static string RedactJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "{}";
        try
        {
            using var doc = JsonDocument.Parse(json);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                WriteRedacted(writer, doc.RootElement);
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    private static void WriteRedacted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject())
                {
                    writer.WritePropertyName(prop.Name);
                    if (IsSensitive(prop.Name)) writer.WriteStringValue("[REDACTED]");
                    else WriteRedacted(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) WriteRedacted(writer, item);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
