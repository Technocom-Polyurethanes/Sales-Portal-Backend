using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace SalesPortal.Tests;

/// <summary>
/// The hub authenticates with the JWT from the query string (WebSockets cannot send headers),
/// and only for /hubs/chat.
/// </summary>
[Collection(ProcessEnvironment.Name)]
public class ChatHubAuthTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public ChatHubAuthTests(SalesPortalApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Negotiate_requires_a_token_and_accepts_it_from_header_or_query()
    {
        using var authenticated = _factory.CreateAuthenticatedClient();
        var token = authenticated.DefaultRequestHeaders.Authorization!.Parameter!;
        using var anonymous = _factory.CreateClient();

        var noToken = await anonymous.PostAsync("/hubs/chat/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

        var header = await authenticated.PostAsync("/hubs/chat/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.OK, header.StatusCode);

        var query = await anonymous.PostAsync(
            $"/hubs/chat/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(token)}",
            null);
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);

        var invalid = await anonymous.PostAsync(
            "/hubs/chat/negotiate?negotiateVersion=1&access_token=not-a-token", null);
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
    }

    [Fact]
    public async Task Query_token_is_not_accepted_outside_the_hub()
    {
        using var authenticated = _factory.CreateAuthenticatedClient();
        var token = authenticated.DefaultRequestHeaders.Authorization!.Parameter!;
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.GetAsync(
            $"/api/chat/conversations?access_token={Uri.EscapeDataString(token)}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
