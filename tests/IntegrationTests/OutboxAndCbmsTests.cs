using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ims.Api.Outbox;
using Ims.Shared.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class OutboxAndCbmsTests
{
    private readonly TestDatabaseFixture _fixture;

    public OutboxAndCbmsTests(TestDatabaseFixture fixture) => _fixture = fixture;

    private static string Slug(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private sealed record CapturedRequest(string Url, string? Authorization, string? MessageType, string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;
        private readonly List<CapturedRequest> _requests = new();
        private readonly object _gate = new();

        public RecordingHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) => _responder = responder;

        public TimeSpan Delay { get; set; }

        public IReadOnlyList<CapturedRequest> Requests
        {
            get { lock (_gate) return _requests.ToList(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var messageType = request.Headers.TryGetValues("X-IMS-Message-Type", out var values) ? values.FirstOrDefault() : null;
            lock (_gate)
            {
                _requests.Add(new CapturedRequest(request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), messageType, body));
            }
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return _responder(request, body);
        }
    }

    private sealed class RecordingHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public RecordingHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private async Task ConfigureCbmsAsync(TestApi api, string endpoint, string username, string password)
    {
        var response = await api.PutJsonAsync("/api/v1/settings/cbms", new
        {
            endpointUrl = endpoint,
            username,
            password,
            isEnabled = true
        });
        Assert.Equal(username, response.GetProperty("username").GetString());
        Assert.Equal(endpoint, response.GetProperty("endpointUrl").GetString());
        Assert.True(response.GetProperty("hasPassword").GetBoolean());
        Assert.False(response.TryGetProperty("password", out _));
        Assert.False(response.TryGetProperty("passwordEncrypted", out _));
    }

    private async Task<int> DispatchAsync(WebApplicationFactory<Program> factory, string workerId = "test-worker")
    {
        using var scope = factory.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
        return await dispatcher.ProcessBatchAsync(workerId, 50);
    }

    [Fact]
    public async Task CbmsCredentials_AreEncryptedAndRedacted_AndHttp101IsDeliveredWithoutRetry()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("cbms"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("CBMS-1", "CBMS product");
        await api.StockInAsync(productId, 5m);
        var invoice = await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: "cbms-" + Guid.NewGuid().ToString("N")));
        var documentNumber = invoice.GetProperty("documentNumber").GetString()!;
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.outbox_messages WHERE org_id = @org AND status = 'pending'", ("org", api.OrgId)));

        const string password = "SuperSecret!123";
        const string endpoint = "https://cbms.example.test/api/submit";
        await ConfigureCbmsAsync(api, endpoint, "cbms-user", password);

        // Stored credential is encrypted, never plaintext.
        var stored = await _fixture.ScalarOwnerAsync<string>(
            "SELECT password_encrypted FROM sync.cbms_credentials WHERE org_id = @org", ("org", api.OrgId));
        Assert.False(string.IsNullOrWhiteSpace(stored));
        Assert.DoesNotContain(password, stored);
        Assert.NotEqual(password, stored);

        // Status endpoint never returns the secret; only hasPassword.
        var status = await api.GetJsonAsync("/api/v1/settings/cbms");
        Assert.True(status.GetProperty("hasPassword").GetBoolean());
        Assert.DoesNotContain(password, status.ToString());

        // Audit log records the credential change with the encrypted value redacted.
        var auditCount = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND entity_type = 'CbmsCredential' AND action = 'create' AND after_json::text LIKE '%[REDACTED]%' AND after_json::text NOT LIKE '%SuperSecret%'",
            ("org", api.OrgId));
        Assert.True(auditCount >= 1);
        var secretLeak = await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.audit_log WHERE org_id = @org AND (coalesce(before_json::text,'') LIKE '%SuperSecret%' OR coalesce(after_json::text,'') LIKE '%SuperSecret%' OR coalesce(after_json::text,'') LIKE '%' || @encrypted || '%')",
            ("org", api.OrgId), ("encrypted", stored));
        Assert.Equal(0, secretLeak);
        var handler = new RecordingHandler((_, _) => JsonResponse((HttpStatusCode)101, "{\"status\":\"accepted\",\"message\":\"ok\"}"));
        using var factory = _fixture.CreateDerivedFactory(services =>
        {
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(new RecordingHttpClientFactory(handler));
        });

        // First dispatch claims and sends once; HTTP 101 marks the message delivered.
        var processed = await DispatchAsync(factory);
        Assert.True(processed >= 1);
        var sent = handler.Requests.Single(r => r.Url == endpoint);
        var expectedAuth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"cbms-user:{password}"));
        Assert.Equal(expectedAuth, sent.Authorization);
        Assert.Equal("cbms.invoice.submit", sent.MessageType);
        Assert.Contains(documentNumber, sent.Body);

        var row = await _fixture.ScalarOwnerAsync<string>(
            "SELECT status || '|' || attempt_count || '|' || coalesce(response_code::text,'') || '|' || (sent_at_utc IS NOT NULL)::text || '|' || (delivered_at_utc IS NOT NULL)::text || '|' || (request_redacted_json IS NOT NULL)::text || '|' || coalesce(last_error,'') FROM shared.outbox_messages WHERE org_id = @org",
            ("org", api.OrgId));
        Assert.Equal("delivered|1|101|true|true|true|", row);
        var redactedRequest = await _fixture.ScalarOwnerAsync<string>(
            "SELECT request_redacted_json::text FROM shared.outbox_messages WHERE org_id = @org", ("org", api.OrgId));
        Assert.False(string.IsNullOrWhiteSpace(redactedRequest));
        Assert.DoesNotContain(password, redactedRequest);
        var responseJson = await _fixture.ScalarOwnerAsync<string>(
            "SELECT response_redacted_json FROM shared.outbox_messages WHERE org_id = @org", ("org", api.OrgId));
        Assert.Contains("accepted", responseJson);

        // Delivered messages are never retried.
        var secondProcessed = await DispatchAsync(factory, "test-worker-2");
        Assert.Equal(0, secondProcessed);
        Assert.Equal(1, handler.Requests.Count(r => r.Url == endpoint));
    }

    [Fact]
    public async Task Outbox_FailuresRespectBackoff_DeadLetterAfterMaxAttempts_AndRecoverExpiredLeases()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("outbox"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("OUT-1", "Outbox product");
        await api.StockInAsync(productId, 5m);
        var endpoint = "https://cbms.example.test/fail";
        await ConfigureCbmsAsync(api, endpoint, "user1", "Pass!12345");
        var invoice1 = await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: "outbox-" + Guid.NewGuid().ToString("N")));
        var number1 = invoice1.GetProperty("documentNumber").GetString()!;

        await _fixture.ExecuteOwnerAsync(
            "UPDATE shared.outbox_messages SET max_attempts = 2 WHERE org_id = @org", ("org", api.OrgId));

        var respondFailure = true;
        var handler = new RecordingHandler((_, _) => respondFailure
            ? JsonResponse(HttpStatusCode.InternalServerError, "{\"error\":\"down\",\"password\":\"leak-me\"}")
            : JsonResponse((HttpStatusCode)101, "{\"status\":\"accepted\"}"));
        using var factory = _fixture.CreateDerivedFactory(services =>
        {
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(new RecordingHttpClientFactory(handler));
        });

        // Attempt 1 fails with HTTP 500: stays pending, schedules a backoff with jitter, redacts response secrets.
        await DispatchAsync(factory);
        var state = await _fixture.ScalarOwnerAsync<string>(
            """
            SELECT status || '|' || attempt_count || '|' || coalesce(response_code::text,'') || '|' ||
                   (next_attempt_at > now())::text || '|' ||
                   (last_error LIKE '%HTTP 500%')::text || '|' ||
                   (response_redacted_json::text NOT LIKE '%leak-me%' AND response_redacted_json::text LIKE '%[REDACTED]%')::text || '|' ||
                   (request_redacted_json IS NOT NULL)::text || '|' || (sent_at_utc IS NOT NULL)::text
            FROM shared.outbox_messages WHERE org_id = @org
            """, ("org", api.OrgId));
        Assert.Equal("pending|1|500|true|true|true|true|true", state);

        // Not claimed again before next_attempt_at.
        var immediate = await DispatchAsync(factory, "worker-immediate");
        Assert.Equal(0, immediate);
        Assert.Equal(1, handler.Requests.Count(r => r.Body.Contains(number1)));

        // Backoff elapsed: attempt 2 fails again, reaching max_attempts => dead-letter.
        await _fixture.ExecuteOwnerAsync(
            "UPDATE shared.outbox_messages SET next_attempt_at = now() - interval '1 second' WHERE org_id = @org", ("org", api.OrgId));
        await DispatchAsync(factory, "worker-second");
        var dead = await _fixture.ScalarOwnerAsync<string>(
            "SELECT status || '|' || attempt_count || '|' || (delivered_at_utc IS NULL)::text FROM shared.outbox_messages WHERE org_id = @org",
            ("org", api.OrgId));
        Assert.Equal("dead_letter|2|true", dead);

        // Dead-lettered messages are never retried even when CBMS recovers.
        respondFailure = false;
        await _fixture.ExecuteOwnerAsync(
            "UPDATE shared.outbox_messages SET next_attempt_at = now() - interval '1 second' WHERE org_id = @org", ("org", api.OrgId));
        await DispatchAsync(factory, "worker-after-dead");
        Assert.Equal(2, handler.Requests.Count(r => r.Body.Contains(number1)));
        Assert.Equal("dead_letter", await _fixture.ScalarOwnerAsync<string>(
            "SELECT status FROM shared.outbox_messages WHERE org_id = @org", ("org", api.OrgId)));

        // Lease recovery: a message stuck in 'processing' with an expired lease is reclaimed and delivered.
        var invoice2 = await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: "lease-" + Guid.NewGuid().ToString("N")));
        var number2 = invoice2.GetProperty("documentNumber").GetString()!;
        await _fixture.ExecuteOwnerAsync(
            """
            UPDATE shared.outbox_messages
            SET status = 'processing', locked_by = 'crashed-worker', locked_until = now() - interval '1 minute'
            WHERE org_id = @org AND payload_json::text LIKE '%' || @number || '%'
            """, ("org", api.OrgId), ("number", number2));
        await DispatchAsync(factory, "worker-lease-recovery");
        Assert.Equal("delivered", await _fixture.ScalarOwnerAsync<string>(
            "SELECT status FROM shared.outbox_messages WHERE org_id = @org AND payload_json::text LIKE '%' || @number || '%'",
            ("org", api.OrgId), ("number", number2)));
        Assert.True(await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.outbox_messages WHERE org_id = @org AND status = 'delivered' AND locked_by IS NULL AND locked_until IS NULL",
            ("org", api.OrgId)) == 1);
    }

    [Fact]
    public async Task ConcurrentOutboxDispatchers_DoNotDoubleSend_TheSameLease()
    {
        using var api = await TestApi.CreateReadyOrgAsync(_fixture, Slug("lease"), allowNegativeStock: true);
        var productId = await api.CreateProductAsync("LEASE-1", "Lease product");
        await api.StockInAsync(productId, 5m);
        const string endpoint = "https://cbms.example.test/lease";
        await ConfigureCbmsAsync(api, endpoint, "lease-user", "LeasePass!123");
        var invoice = await api.PostInvoiceAsync(api.InvoiceBody(productId, idempotencyKey: "lease-conc-" + Guid.NewGuid().ToString("N")));
        var documentNumber = invoice.GetProperty("documentNumber").GetString()!;

        var handler = new RecordingHandler((_, _) => JsonResponse((HttpStatusCode)101, "{\"status\":\"accepted\"}"))
        {
            Delay = TimeSpan.FromMilliseconds(300)
        };
        using var factory = _fixture.CreateDerivedFactory(services =>
        {
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(new RecordingHttpClientFactory(handler));
        });

        var task1 = DispatchAsync(factory, "parallel-worker-1");
        var task2 = DispatchAsync(factory, "parallel-worker-2");
        var results = await Task.WhenAll(task1, task2);

        Assert.Equal(1, handler.Requests.Count(r => r.Url == endpoint && r.Body.Contains(documentNumber)));
        Assert.Equal(1, await _fixture.ScalarOwnerAsync<long>(
            "SELECT count(*) FROM shared.outbox_messages WHERE org_id = @org AND status = 'delivered' AND attempt_count = 1",
            ("org", api.OrgId)));
        Assert.Equal(1, results.Sum());
    }
}
