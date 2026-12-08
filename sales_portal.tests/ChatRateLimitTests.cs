using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace SalesPortal.Tests;

/// <summary>Chat writes are limited per user: 30 sends a minute, then 429 with a code.</summary>
[Collection(ProcessEnvironment.Name)]
public class ChatRateLimitTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public ChatRateLimitTests(SalesPortalApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_31st_send_in_a_minute_is_rejected()
    {
        using var client = _factory.CreateAuthenticatedClient();

        HttpResponseMessage? last = null;
        for (var index = 0; index < 30; index++)
        {
            last = await client.PostAsJsonAsync("/api/chat/messages", new { });
        }

        Assert.NotEqual(HttpStatusCode.TooManyRequests, last!.StatusCode);

        var blocked = await client.PostAsJsonAsync("/api/chat/messages", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.RetryAfter is not null);

        var body = await blocked.Content.ReadAsStringAsync();
        Assert.Contains("chat.rate_limited", body, StringComparison.Ordinal);
    }
}
