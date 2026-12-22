using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using SalesPortal.Tests.TestSupport;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class ApiContractTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public ApiContractTests(SalesPortalApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Health_reports_live_listener_state()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"liveListener\":\"disconnected\"", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("draft")]
    [InlineData("ISSUED")]
    [InlineData("Accepted")]
    [InlineData("Rejected")]
    public async Task Status_filter_accepts_known_values_case_insensitively(string status)
    {
        using var client = _factory.CreateAuthenticatedClient();

        var response = await client.GetAsync($"/api/offers?status={status}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_status_returns_a_readable_problem_details_response()
    {
        using var client = _factory.CreateAuthenticatedClient();

        var response = await client.GetAsync("/api/offers?status=Banana");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("status", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Banana", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("An unexpected error occurred.", body, StringComparison.OrdinalIgnoreCase);
    }
}

public class SalesPortalApiFactory : WebApplicationFactory<Program>
{
    private const string JwtSecret = "test-only-secret-change-me-0123456789abcdef";
    private const string JwtIssuer = "SalesPortalAPI";
    private const string JwtAudience = "SalesPortalClient";

    public InMemoryDocumentSequenceStore Sequences { get; } = new();

    public SalesPortalApiFactory()
    {
        Environment.SetEnvironmentVariable("JWT_SECRET", JwtSecret);
        Environment.SetEnvironmentVariable("JWT_ISSUER", JwtIssuer);
        Environment.SetEnvironmentVariable("JWT_AUDIENCE", JwtAudience);
        Environment.SetEnvironmentVariable(
            "DB_CONNECTION_STRING",
            "Server=localhost;Port=5433;Database=sales_portal_tests;User Id=test;Password=test;");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:AutoMigrate", "false");
        builder.UseSetting(
            "Chat:StoragePath",
            Path.Combine(Path.GetTempPath(), "sales-portal-chat-tests"));

        // Fixed once per factory: the options callback runs for every request scope.
        var databaseName = $"sales-portal-api-tests-{Guid.NewGuid()}";

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<AppDbContext>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseInMemoryDatabase(databaseName)
                    .ConfigureWarnings(warnings =>
                        warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
            services.RemoveAll<IDocumentSequenceStore>();
            services.AddSingleton<IDocumentSequenceStore>(Sequences);
        });
    }

    /// <summary>
    /// A client signed in as <paramref name="userId"/>. Tokens are only accepted for users that exist
    /// and are active, so the user is created here when the id is new.
    /// </summary>
    public HttpClient CreateAuthenticatedClient(Guid? userId = null, string role = "Admin")
    {
        var id = userId ?? Guid.NewGuid();
        EnsureUser(id, Enum.Parse<UserRole>(role));

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(id, role));
        return client;
    }

    /// <summary>Adds a user to the test database and returns its id.</summary>
    public Guid SeedUser(UserRole role, bool isActive = true)
    {
        var id = Guid.NewGuid();
        EnsureUser(id, role, isActive);
        return id;
    }

    /// <summary>A token for an existing user whose claimed role may differ from the stored one.</summary>
    public HttpClient CreateClientWithToken(Guid userId, string tokenRole)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken(userId, tokenRole));
        return client;
    }

    private void EnsureUser(Guid id, UserRole role, bool isActive = true)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Users.Any(u => u.Id == id))
        {
            return;
        }

        db.Users.Add(new User
        {
            Id = id,
            Username = $"test-{id:N}",
            FullName = "Test User",
            Initials = "TU",
            PasswordHash = "not-used",
            Role = role,
            IsActive = isActive
        });
        db.SaveChanges();
    }

    private static string CreateToken(Guid userId, string role)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: JwtIssuer,
            audience: JwtAudience,
            claims: new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, role)
            },
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
