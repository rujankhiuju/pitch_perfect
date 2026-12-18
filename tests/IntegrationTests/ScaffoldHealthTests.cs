using System.Net;
using System.Text.Json;
using Ims.Api.Infrastructure;

namespace Ims.IntegrationTests;

[Collection("Database")]
public sealed class ScaffoldHealthTests
{
    private readonly TestDatabaseFixture _fixture;

    public ScaffoldHealthTests(TestDatabaseFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Health_and_readiness_return_ok_and_emit_correlation_id()
    {
        using var client = _fixture.Factory.CreateClient();
        var correlationId = "test-" + Guid.NewGuid().ToString("N");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, correlationId);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(correlationId, response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());

        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        using (var json = JsonDocument.Parse(await ready.Content.ReadAsStringAsync()))
        {
            Assert.Equal("ready", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("ok", json.RootElement.GetProperty("database").GetString());
        }
        Assert.True(ready.Headers.Contains(CorrelationIdMiddleware.HeaderName));

        using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        invalidRequest.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, new string('a', 200));
        using var invalidResponse = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.OK, invalidResponse.StatusCode);
        var generated = invalidResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.True(generated.Length <= 128);
        Assert.NotEqual(new string('a', 200), generated);
    }
}
