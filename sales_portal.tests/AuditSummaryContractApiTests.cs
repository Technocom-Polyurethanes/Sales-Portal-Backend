using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using sales_portal.api.Audit;
using sales_portal.core.Audit;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class AuditSummaryContractApiTests
{
    [Fact]
    public async Task Failed_sign_ins_and_last_metadata_respect_filters()
    {
        using var factory = new SalesPortalApiFactory();
        using var client = factory.CreateAuthenticatedClient();

        Seed(factory,
            Failed("early", At(2026, 1, 1, 8), "out of range"),
            Failed("attacker", At(2026, 1, 2, 9), "in range"),
            Failed("later", At(2026, 1, 3, 9), "out of range"),
            Log(action: AuditActions.Login, category: "auth", actorUsername: "admin",
                outcome: "success", occurredAt: At(2026, 1, 2, 10), description: "signed in"));

        using var window = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?from=2026-01-02T00:00:00Z&to=2026-01-02T23:59:59Z"));
        var scoped = window.RootElement;
        var lastAt = DateTimeOffset.Parse(scoped.GetProperty("lastFailedSignInAt").GetString()!);

        Assert.Equal(1, scoped.GetProperty("failedSignIns").GetInt32());
        Assert.Equal(At(2026, 1, 2, 9), lastAt);
        Assert.Equal(TimeSpan.Zero, lastAt.Offset);
        Assert.Equal("attacker", scoped.GetProperty("lastFailedSignInUsername").GetString());

        using var searched = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?search=early"));
        var bySearch = searched.RootElement;

        Assert.Equal(1, bySearch.GetProperty("failedSignIns").GetInt32());
        Assert.Equal("early", bySearch.GetProperty("lastFailedSignInUsername").GetString());

        using var succeeded = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?outcome=success"));
        var noFailures = succeeded.RootElement;

        Assert.Equal(0, noFailures.GetProperty("failedSignIns").GetInt32());
        Assert.Null(noFailures.GetProperty("lastFailedSignInAt").GetString());
        Assert.Null(noFailures.GetProperty("lastFailedSignInUsername").GetString());
    }

    [Fact]
    public async Task Sign_ins_count_only_successful_logins_not_all_auth_rows()
    {
        using var factory = new SalesPortalApiFactory();
        using var client = factory.CreateAuthenticatedClient();
        var actorId = factory.SeedUser(UserRole.Admin);

        Seed(factory,
            Log(action: AuditActions.Login, category: "auth", actorId: actorId,
                actorUsername: "admin", occurredAt: At(2026, 1, 1, 8)),
            Log(action: AuditActions.Login, category: "auth", actorId: actorId,
                actorUsername: "admin", occurredAt: At(2026, 1, 1, 9)),
            Log(action: AuditActions.PasswordChanged, category: "auth", actorId: actorId,
                actorUsername: "admin", occurredAt: At(2026, 1, 1, 10)),
            Failed("attacker", At(2026, 1, 1, 11), "wrong password"),
            Log(action: AuditActions.OfferCreated, category: "offers", actorId: actorId,
                actorUsername: "admin", occurredAt: At(2026, 1, 1, 12)));

        using var body = JsonDocument.Parse(await client.GetStringAsync("/api/audit-logs/summary"));
        var root = body.RootElement;

        Assert.Equal(2, root.GetProperty("signIns").GetInt32());
        Assert.Equal(5, root.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Active_users_is_uncapped_and_ignores_attempted_usernames()
    {
        using var factory = new SalesPortalApiFactory();
        using var client = factory.CreateAuthenticatedClient();

        var realUsers = Enumerable.Range(0, 25)
            .Select(index => Log(
                action: AuditActions.OfferCreated,
                category: "offers",
                actorId: Guid.NewGuid(),
                actorUsername: $"user{index}",
                occurredAt: At(2026, 1, 1, 8)))
            .ToList();
        var attempted = Enumerable.Range(0, 5)
            .Select(index => Failed($"attacker{index}", At(2026, 1, 1, 9), "attempt"))
            .ToList();
        var orphan = Log(action: AuditActions.OfferCreated, category: "offers",
            actorUsername: "ghost", occurredAt: At(2026, 1, 1, 10));
        Seed(factory, realUsers.Concat(attempted).Append(orphan).ToArray());

        using var body = JsonDocument.Parse(await client.GetStringAsync("/api/audit-logs/summary"));
        Assert.Equal(25, body.RootElement.GetProperty("activeUsers").GetInt32());

        using var failedOnly = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?action=auth.login_failed"));
        Assert.Equal(0, failedOnly.RootElement.GetProperty("activeUsers").GetInt32());
    }

    [Fact]
    public async Task By_hour_buckets_are_utc_and_respect_filters()
    {
        using var factory = new SalesPortalApiFactory();
        using var client = factory.CreateAuthenticatedClient();

        Seed(factory,
            Log(action: AuditActions.OfferCreated, category: "offers",
                occurredAt: At(2026, 1, 1, 1)),
            Log(action: AuditActions.OfferCreated, category: "offers",
                occurredAt: At(2026, 1, 1, 12)),
            Log(action: AuditActions.CustomerCreated, category: "customers",
                occurredAt: At(2026, 1, 1, 12)),
            Log(action: AuditActions.OfferCreated, category: "offers", outcome: "failure",
                occurredAt: At(2026, 1, 1, 23)));

        using var body = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?category=offers"));
        var hours = body.RootElement.GetProperty("byHour");

        Assert.Equal(
            Enumerable.Range(0, 24).Select(hour => hour.ToString("D2", CultureInfo.InvariantCulture)),
            hours.EnumerateArray().Select(bucket => bucket.GetProperty("key").GetString()));
        Assert.Equal(1, HourCount(hours, "01"));
        Assert.Equal(1, HourCount(hours, "12"));
        Assert.Equal(1, HourCount(hours, "23"));
        Assert.Equal(0, HourCount(hours, "00"));
        Assert.Equal(3, hours.EnumerateArray().Sum(bucket => bucket.GetProperty("count").GetInt32()));

        using var failures = JsonDocument.Parse(await client.GetStringAsync(
            "/api/audit-logs/summary?category=offers&outcome=failure"));
        var failedHours = failures.RootElement.GetProperty("byHour");

        Assert.Equal(0, HourCount(failedHours, "01"));
        Assert.Equal(0, HourCount(failedHours, "12"));
        Assert.Equal(1, HourCount(failedHours, "23"));
    }

    private static int HourCount(JsonElement hours, string key) =>
        hours.EnumerateArray()
            .Single(bucket => bucket.GetProperty("key").GetString() == key)
            .GetProperty("count").GetInt32();

    private static DateTimeOffset At(int year, int month, int day, int hour) =>
        new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static AuditLog Failed(string username, DateTimeOffset occurredAt, string description) =>
        Log(action: AuditActions.LoginFailed, category: "auth", actorId: null,
            actorUsername: username, outcome: "failure", occurredAt: occurredAt,
            description: description);

    private static AuditLog Log(
        string action = AuditActions.OfferCreated,
        string category = "offers",
        string actorUsername = "actor",
        string description = "Changed",
        string outcome = "success",
        DateTimeOffset? occurredAt = null,
        Guid? actorId = null) => new()
    {
        OccurredAt = occurredAt ?? DateTimeOffset.UtcNow,
        ActorUserId = actorId,
        ActorUsername = actorUsername,
        ActorFullName = "Actor",
        ActorRole = "Admin",
        Action = action,
        Category = category,
        Description = description,
        Outcome = outcome,
        HttpMethod = "POST",
        Path = "/api/audit-logs",
        StatusCode = 201
    };

    private static void Seed(SalesPortalApiFactory factory, params AuditLog[] logs)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AuditLogs.AddRange(logs);
        db.SaveChanges();
    }
}
