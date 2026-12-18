using System.Text;
using System.Text.Json;
using Ims.Api.Data;
using Ims.Api.Infrastructure;
using Ims.Modules.Sync;
using Ims.Shared.Outbox;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ims.Api.Outbox;

public sealed record CbmsSendResult(int StatusCode, string RedactedResponseJson, bool Delivered);

public interface ICbmsClient
{
    Task<CbmsSendResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Minimal HTTP adapter for CBMS/IRD invoice submission. The real IRD API contract, auth flow and
/// payload schema are not publicly fixed here; see docs/open-legal-questions.md. This adapter posts the
/// stored payload JSON to the per-organization endpoint using HTTP Basic credentials decrypted only at send.
/// </summary>
public sealed class CbmsClient : ICbmsClient
{
    private readonly DbContext _db;
    private readonly IDataProtector _protector;
    private readonly IHttpClientFactory _httpClientFactory;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CbmsClient(DbContext db, IDataProtectionProvider protectionProvider, IHttpClientFactory httpClientFactory)
    {
        _db = db;
        _protector = protectionProvider.CreateProtector("ims.cbms.credentials.v1");
        _httpClientFactory = httpClientFactory;
    }

    public async Task<CbmsSendResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        var credential = await _db.Set<CbmsCredential>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.OrgId == message.OrgId, cancellationToken);
        if (credential is null || !credential.IsEnabled)
            throw new InvalidOperationException("CBMS credentials are not configured or disabled for this organization.");

        // Credentials are decrypted only here, in memory, immediately before the outbound request.
        var password = _protector.Unprotect(credential.PasswordEncrypted);
        using var request = new HttpRequestMessage(HttpMethod.Post, credential.EndpointUrl);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{password}")));
        request.Headers.TryAddWithoutValidation("X-IMS-Message-Type", message.MessageType);
        request.Content = new StringContent(message.PayloadJson, Encoding.UTF8, "application/json");

        var client = _httpClientFactory.CreateClient("cbms");
        using var response = await client.SendAsync(request, cancellationToken);
        var code = (int)response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (body.Length > 4000) body = body[..4000];

        string redacted;
        try
        {
            using var _ = JsonDocument.Parse(body);
            redacted = AuditSerialization.RedactJson(body);
        }
        catch (JsonException)
        {
            redacted = JsonSerializer.Serialize(new { statusCode = code, body }, JsonOptions);
        }

        // 101 is the IRD/CBMS success acknowledgement code; treat it as delivered with no retry.
        var delivered = code == 101 || (code >= 200 && code < 300);
        return new CbmsSendResult(code, redacted, delivered);
    }
}
