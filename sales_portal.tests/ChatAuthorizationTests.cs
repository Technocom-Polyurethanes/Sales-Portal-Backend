using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace SalesPortal.Tests;

/// <summary>Only Admin may send announcements, read receipts or touch storage tools.</summary>
[Collection(ProcessEnvironment.Name)]
public class ChatAuthorizationTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public ChatAuthorizationTests(SalesPortalApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Non_admins_cannot_send_announcements_read_receipts_or_manage_storage()
    {
        foreach (var role in new[] { "Sales", "Accountant" })
        {
            using var client = _factory.CreateAuthenticatedClient(role: role);

            var create = await client.PostAsJsonAsync(
                "/api/chat/announcements", new { body = "Hello" });
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

            var receipts = await client.GetAsync(
                $"/api/chat/announcements/{Guid.NewGuid()}/receipts");
            Assert.Equal(HttpStatusCode.Forbidden, receipts.StatusCode);

            var storage = await client.GetAsync("/api/chat/admin/storage");
            Assert.Equal(HttpStatusCode.Forbidden, storage.StatusCode);

            var purge = await client.PostAsJsonAsync(
                "/api/chat/admin/storage/purge", new { olderThanDays = 30, confirm = true });
            Assert.Equal(HttpStatusCode.Forbidden, purge.StatusCode);
        }
    }

    [Fact]
    public async Task Any_signed_in_user_can_list_and_presence_but_anonymous_cannot()
    {
        using var sales = _factory.CreateAuthenticatedClient(role: "Sales");
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/chat/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/chat/presence")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/chat/announcements")).StatusCode);

        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/chat/conversations")).StatusCode);
    }
}
