using Microsoft.EntityFrameworkCore;
using sales_portal.core.DTOs;
using sales_portal.domain.Enums;
using Xunit;

namespace SalesPortal.Tests;

public class OfferIdempotencyTests
{
    [Fact]
    public async Task Create_with_the_same_key_returns_the_same_offer_once()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);

        var first = await service.CreateAsync(
            Draft(basics), basics.User.Id, CancellationToken.None, "create-1");
        var second = await service.CreateAsync(
            Draft(basics), basics.User.Id, CancellationToken.None, "create-1");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await db.Context.Offers.CountAsync());
    }

    [Fact]
    public async Task A_different_key_creates_a_different_offer()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);

        var first = await service.CreateAsync(
            Draft(basics), basics.User.Id, CancellationToken.None, "create-1");
        var second = await service.CreateAsync(
            Draft(basics), basics.User.Id, CancellationToken.None, "create-2");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, await db.Context.Offers.CountAsync());
    }

    [Fact]
    public async Task Revise_with_the_same_key_returns_the_same_version()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);
        var created = await service.CreateAsync(
            Draft(basics), basics.User.Id, CancellationToken.None);

        var first = await service.ReviseAsync(
            created.Id, basics.User.Id, CancellationToken.None, "revise-1");
        var second = await service.ReviseAsync(
            created.Id, basics.User.Id, CancellationToken.None, "revise-1");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(2, await db.Context.Offers.CountAsync());
    }

    private static OfferDraftDto Draft(SeededBasics basics) => new()
    {
        OfferType = OfferType.Loc,
        IssueDate = new DateOnly(2026, 10, 1),
        CustomerId = basics.Customer.Id,
        PaymentTermId = basics.PaymentTerm.Id
    };
}
