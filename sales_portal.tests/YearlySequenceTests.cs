using System.Globalization;
using sales_portal.core.Audit;
using sales_portal.core.Calculations;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Contexts;
using SalesPortal.Tests.TestSupport;
using Xunit;

namespace SalesPortal.Tests;

public class YearlySequenceTests
{
    [Fact]
    public async Task Sequence_resets_at_a_new_year()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);

        var first2026 = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        var second2026 = await service.CreateAsync(Draft(basics, new DateOnly(2026, 11, 1)), basics.User.Id, CancellationToken.None);
        var first2027 = await service.CreateAsync(Draft(basics, new DateOnly(2027, 1, 1)), basics.User.Id, CancellationToken.None);

        Assert.Equal("Loc/0001-2026/YL/TU", first2026.Reference);
        Assert.Equal("Loc/0002-2026/YL/TU", second2026.Reference);
        Assert.Equal("Loc/0001-2027/YL/TU", first2027.Reference);
        Assert.Equal(2026, first2026.SequenceYear);
        Assert.Equal(2027, first2027.SequenceYear);
        var preview = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2027, 2, 1));
        Assert.Equal(2, preview.SuggestedSequence);
    }

    [Fact]
    public async Task Offer_and_PO_counters_are_independent_in_the_fake_store()
    {
        var store = new InMemoryDocumentSequenceStore();

        Assert.Equal(1, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
        Assert.Equal(1, await store.AllocateAsync(DocumentKind.PurchaseOrder, 2026, null));
        Assert.Equal(2, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
        Assert.Equal(2, await store.AllocateAsync(DocumentKind.PurchaseOrder, 2026, null));

        store.Release(DocumentKind.PurchaseOrder, 2026, 1);
        Assert.Equal(3, await store.PeekAsync(DocumentKind.Offer, 2026));
        Assert.Equal(1, await store.PeekAsync(DocumentKind.PurchaseOrder, 2026));
        Assert.Equal(1, await store.AllocateAsync(DocumentKind.Offer, 2027, null));
        Assert.Equal(1, await store.AllocateAsync(DocumentKind.PurchaseOrder, 2026, null));
    }

    [Fact]
    public async Task Revision_keeps_the_identical_reference_and_consumes_no_number()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        var previewBefore = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 12, 1));

        var revision = await service.ReviseAsync(first.Id, basics.User.Id, CancellationToken.None);

        Assert.Equal(first.Reference, revision.Reference);
        Assert.Equal(first.SerialNumber, revision.SerialNumber);
        Assert.Equal(first.SequenceYear, revision.SequenceYear);
        Assert.Equal(2, revision.Version);
        var previewAfter = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 12, 1));
        Assert.Equal(previewBefore.SuggestedSequence, previewAfter.SuggestedSequence);
    }

    [Fact]
    public async Task Revision_in_a_later_year_keeps_the_original_number_and_year()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var service = TestFactory.CreateOfferService(db.Context, sequences: store);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        var revision = await service.CreateAsync(new OfferDraftDto
        {
            OfferType = OfferType.Loc,
            IssueDate = new DateOnly(2027, 5, 1),
            CustomerId = basics.Customer.Id,
            PaymentTermId = basics.PaymentTerm.Id,
            ParentOfferId = first.Id
        }, basics.User.Id, CancellationToken.None);

        Assert.Equal(first.Reference, revision.Reference);
        Assert.Equal(2026, revision.SequenceYear);
        Assert.Equal(2, revision.Version);
        Assert.Equal(1, await store.PeekAsync(DocumentKind.Offer, 2027));
    }

    [Fact]
    public void Four_prefixes_and_legacy_references_are_parsed()
    {
        Assert.True(ReferenceRules.TryParseDocument(
            "Loc/0042-2026/YL/JD", out var locType, out var locSeq, out var locInitials, out var locYear));
        Assert.Equal(("Loc", 42, "JD", 2026), (locType, locSeq, locInitials, locYear));

        Assert.True(ReferenceRules.TryParseDocument(
            "Int/0043-2027/YL/AB", out var intType, out var intSeq, out _, out var intYear));
        Assert.Equal(("Int", 43, 2027), (intType, intSeq, intYear));

        Assert.True(ReferenceRules.TryParseDocument(
            "PO-Loc/0406-2026/YL/AA", out var poLocType, out var poLocSeq, out var poLocInitials, out var poLocYear));
        Assert.Equal(("PO-Loc", 406, "AA", 2026), (poLocType, poLocSeq, poLocInitials, poLocYear));

        Assert.True(ReferenceRules.TryParseDocument(
            "PO-Int/0007-2025/YL/BB", out var poIntType, out var poIntSeq, out _, out _));
        Assert.Equal(("PO-Int", 7), (poIntType, poIntSeq));

        Assert.True(ReferenceRules.TryParseDocument("0001/2026", out var legacyType, out var legacySeq, out _, out var legacyYear));
        Assert.Equal(("Legacy", 1, 2026), (legacyType, legacySeq, legacyYear));
        Assert.True(ReferenceRules.TryGetSequence("3089/OCT./YL/AA", out var octSeq));
        Assert.Equal(3089, octSeq);
        Assert.True(ReferenceRules.TryGetSequence("PO-Loc/0406-2026/YL/AA", out var poSeq));
        Assert.Equal(406, poSeq);
        Assert.Equal("PO-Loc/0406-2026/YL/AA", ReferenceRules.BuildPurchaseOrder("PO-Loc", 406, "aa", 2026));
    }

    [Fact]
    public async Task Cross_year_change_of_a_first_version_is_rejected_for_non_admin()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var sales = new User
        {
            Username = "sales",
            FullName = "Sales User",
            Initials = "SU",
            PasswordHash = "not-used",
            Role = UserRole.Sales
        };
        db.Context.Users.Add(sales);
        await db.Context.SaveChangesAsync();

        var service = TestFactory.CreateOfferService(db.Context);
        var created = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);

        var error = await Assert.ThrowsAsync<ValidationException>(() => service.UpdateAsync(
            created.Id, Draft(basics, new DateOnly(2027, 1, 15)), sales.Id, CancellationToken.None));

        Assert.Contains("2026", error.Message);
        Assert.Contains("Admin", error.Message);
    }

    [Fact]
    public async Task Admin_cross_year_override_takes_a_number_in_the_new_year_and_frees_the_old_one()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var service = TestFactory.CreateOfferService(db.Context, sequences: store);

        var created = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        var updated = await service.UpdateAsync(
            created.Id, Draft(basics, new DateOnly(2027, 1, 15)), basics.User.Id, CancellationToken.None);

        Assert.Equal(2027, updated.SequenceYear);
        Assert.Equal("Loc/0001-2027/YL/TU", updated.Reference);
        Assert.Equal(1, await store.PeekAsync(DocumentKind.Offer, 2026));
        Assert.Equal(1, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
    }

    [Fact]
    public async Task A_creator_without_stored_initials_gets_them_from_the_full_name()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        basics.User.Initials = string.Empty;
        basics.User.FullName = "Mona Adel";
        await db.Context.SaveChangesAsync();
        var service = TestFactory.CreateOfferService(db.Context);

        var created = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);

        Assert.Equal("Loc/0001-2026/YL/MA", created.Reference);
    }

    [Fact]
    public async Task Idempotent_replay_consumes_only_one_number()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var service = TestFactory.CreateOfferService(db.Context);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None, "replay-key");
        var replay = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None, "replay-key");

        Assert.Equal(first.Id, replay.Id);
        Assert.Equal("Loc/0001-2026/YL/TU", first.Reference);
        var preview = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 10, 2));
        Assert.Equal(2, preview.SuggestedSequence);
    }

    [Fact]
    public async Task Freed_number_in_the_fake_store_is_used_before_the_counter()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var service = TestFactory.CreateOfferService(db.Context, sequences: store);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);

        Assert.True(await service.DeleteAsync(first.Id, CancellationToken.None));
        store.Release(DocumentKind.Offer, 2026, 1);

        var preview = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 12, 1));
        Assert.Equal(1, preview.SuggestedSequence);
        Assert.Equal("Loc/0001-2026/YL/TU", preview.SuggestedReference);

        var reused = await service.CreateAsync(Draft(basics, new DateOnly(2026, 12, 1)), basics.User.Id, CancellationToken.None);
        Assert.Equal("Loc/0001-2026/YL/TU", reused.Reference);
        var next = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 12, 2));
        Assert.Equal(3, next.SuggestedSequence);
    }

    [Fact]
    public async Task Sort_by_serialNumber_orders_by_sequence_year_then_serial_regardless_of_issue_month()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var reused = TestFactory.AddOffer(
            db.Context, basics, "Loc/0005-2026/YL/AA",
            issueDate: new DateOnly(2026, 12, 22), serialNumber: 5);
        reused.SequenceYear = 2026;
        var higher2026 = TestFactory.AddOffer(
            db.Context, basics, "Loc/0402-2026/YL/AA",
            issueDate: new DateOnly(2026, 11, 30), serialNumber: 402);
        higher2026.SequenceYear = 2026;
        var revisedIn2027 = TestFactory.AddOffer(
            db.Context, basics, "Loc/0402-2026/YL/AA",
            version: 2, issueDate: new DateOnly(2027, 1, 5), serialNumber: 402);
        revisedIn2027.RootOfferId = higher2026.RootOfferId;
        revisedIn2027.SequenceYear = 2026;
        var first2027 = TestFactory.AddOffer(
            db.Context, basics, "Loc/0001-2027/YL/AA",
            issueDate: new DateOnly(2027, 1, 5), serialNumber: 1);
        first2027.SequenceYear = 2027;
        await db.Context.SaveChangesAsync();

        var service = TestFactory.CreateOfferService(db.Context);

        var desc = await service.GetListAsync(
            new OfferQueryParamsDto { SortBy = "serialNumber", SortDir = "desc" },
            CancellationToken.None);
        Assert.Equal(
            new[] { "Loc/0001-2027/YL/AA", "Loc/0402-2026/YL/AA", "Loc/0005-2026/YL/AA" },
            desc.Items.Select(o => o.Reference));

        var asc = await service.GetListAsync(
            new OfferQueryParamsDto { SortBy = "serialNumber" },
            CancellationToken.None);
        Assert.Equal(
            new[] { "Loc/0005-2026/YL/AA", "Loc/0402-2026/YL/AA", "Loc/0001-2027/YL/AA" },
            asc.Items.Select(o => o.Reference));

        var byId = await service.GetListAsync(
            new OfferQueryParamsDto { SortBy = "id", SortDir = "desc" },
            CancellationToken.None);
        Assert.Equal(
            new[] { "Loc/0402-2026/YL/AA", "Loc/0001-2027/YL/AA", "Loc/0005-2026/YL/AA" },
            byId.Items.Select(o => o.Reference));
    }

    [Fact]
    public async Task Deleting_offer_one_does_not_reopen_first_offer_floor()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var service = TestFactory.CreateOfferService(db.Context, sequences: store);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        Assert.Equal("Loc/0001-2026/YL/TU", first.Reference);

        Assert.True(await service.DeleteAsync(first.Id, CancellationToken.None));
        store.Release(DocumentKind.Offer, 2026, 1);

        var preview = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2026, 10, 2));
        Assert.False(preview.IsFirstOffer);
        Assert.False(preview.IsFirstDocument);
        Assert.Equal(1, preview.SuggestedSequence);

        var draftWithFloor = Draft(basics, new DateOnly(2026, 10, 2));
        draftWithFloor.SerialNumber = 3821;
        var created = await service.CreateAsync(draftWithFloor, basics.User.Id, CancellationToken.None);
        Assert.Equal("Loc/0001-2026/YL/TU", created.Reference);

        var next = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 3)), basics.User.Id, CancellationToken.None);
        Assert.Equal("Loc/0002-2026/YL/TU", next.Reference);
    }

    [Fact]
    public async Task Deleting_all_offers_in_previous_year_does_not_reopen_first_offer_floor_in_next_year()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var service = TestFactory.CreateOfferService(db.Context, sequences: store);

        var first = await service.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        Assert.True(await service.DeleteAsync(first.Id, CancellationToken.None));

        var preview2027 = await service.GetNextSequenceAsync(
            OfferType.Loc, basics.User.Id, CancellationToken.None, new DateOnly(2027, 1, 1));
        Assert.False(preview2027.IsFirstOffer);
        Assert.False(preview2027.IsFirstDocument);
        Assert.Equal(1, preview2027.SuggestedSequence);

        var draft2027WithFloor = Draft(basics, new DateOnly(2027, 1, 2));
        draft2027WithFloor.SerialNumber = 500;
        var created = await service.CreateAsync(draft2027WithFloor, basics.User.Id, CancellationToken.None);
        Assert.Equal("Loc/0001-2027/YL/TU", created.Reference);

        var releasedOnlyStore = new InMemoryDocumentSequenceStore();
        releasedOnlyStore.Release(DocumentKind.Offer, 2026, 1);
        Assert.True(await releasedOnlyStore.HasCounterAsync(DocumentKind.Offer));
    }

    [Fact]
    public async Task Child_version_of_legacy_offer_preserves_serial_year_and_creator_initials()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var creatorA = new User
        {
            Username = "creatorA",
            FullName = "Ahmed Ali",
            Initials = "AA",
            PasswordHash = "not-used",
            Role = UserRole.Sales
        };
        db.Context.Users.Add(creatorA);
        await db.Context.SaveChangesAsync();

        var legacy = TestFactory.AddOffer(
            db.Context, basics, "3089/OCT./YL/AA",
            issueDate: new DateOnly(2026, 10, 15), serialNumber: 0);
        legacy.CreatedByUserId = creatorA.Id;
        legacy.UpdatedByUserId = creatorA.Id;
        legacy.SequenceYear = 0;
        await db.Context.SaveChangesAsync();

        var offerService = TestFactory.CreateOfferService(db.Context);
        var child = await offerService.CreateAsync(new OfferDraftDto
        {
            OfferType = OfferType.Loc,
            IssueDate = new DateOnly(2027, 1, 5),
            CustomerId = basics.Customer.Id,
            PaymentTermId = basics.PaymentTerm.Id,
            ParentOfferId = legacy.Id
        }, basics.User.Id, CancellationToken.None);

        Assert.Equal(3089, child.SerialNumber);
        Assert.Equal(2026, child.SequenceYear);
        Assert.Equal("Loc/3089-2026/YL/AA", child.Reference);
        Assert.Equal(creatorA.Id, child.CreatedByUserId);

        var legacySlash = TestFactory.AddOffer(
            db.Context, basics, "0001/2026",
            issueDate: new DateOnly(2027, 1, 5), serialNumber: 0);
        legacySlash.CreatedByUserId = creatorA.Id;
        legacySlash.UpdatedByUserId = creatorA.Id;
        legacySlash.SequenceYear = 0;
        await db.Context.SaveChangesAsync();

        var slashChild = await offerService.CreateAsync(new OfferDraftDto
        {
            OfferType = OfferType.Loc,
            IssueDate = new DateOnly(2027, 1, 6),
            CustomerId = basics.Customer.Id,
            PaymentTermId = basics.PaymentTerm.Id,
            ParentOfferId = legacySlash.Id
        }, basics.User.Id, CancellationToken.None);

        Assert.Equal(1, slashChild.SerialNumber);
        Assert.Equal(2026, slashChild.SequenceYear);
        Assert.Equal("Loc/0001-2026/YL/AA", slashChild.Reference);
        Assert.Equal(creatorA.Id, slashChild.CreatedByUserId);
    }

    [Fact]
    public async Task DisplayReference_and_customer_offers_use_sequence_year()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var legacy = TestFactory.AddOffer(
            db.Context, basics, "3089/OCT./YL/TU",
            issueDate: new DateOnly(2027, 1, 5), serialNumber: 3089);
        legacy.SequenceYear = 2026;
        await db.Context.SaveChangesAsync();

        var offerService = TestFactory.CreateOfferService(db.Context);
        var detail = await offerService.GetByIdAsync(legacy.Id, CancellationToken.None);
        Assert.NotNull(detail);
        Assert.Equal("Loc/3089-2026/YL/TU", detail!.Reference);
        Assert.Equal(2026, detail.SequenceYear);

        var customerService = TestFactory.CreateCustomerService(db.Context);
        var customerOffers = await customerService.GetOffersAsync(basics.Customer.Id, 1, 20, CancellationToken.None);
        var item = Assert.Single(customerOffers.Items);
        Assert.Equal(2026, item.SequenceYear);
    }

    [Fact]
    public async Task Admin_year_move_releases_and_audits_standard_yearly_reference_only()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = new InMemoryDocumentSequenceStore();
        var standardAudit = new AuditContext();
        var standardService = CreateAuditedOfferService(db.Context, store, standardAudit);

        var standard = await standardService.CreateAsync(Draft(basics, new DateOnly(2026, 10, 1)), basics.User.Id, CancellationToken.None);
        var movedStandard = await standardService.UpdateAsync(
            standard.Id, Draft(basics, new DateOnly(2027, 1, 15)), basics.User.Id, CancellationToken.None);

        Assert.Equal("Loc/0001-2027/YL/TU", movedStandard.Reference);
        Assert.Equal("Offer:2026:1", standardAudit.Details["freedNumber"]);
        Assert.Equal(1, await store.PeekAsync(DocumentKind.Offer, 2026));

        var legacy = TestFactory.AddOffer(
            db.Context, basics, "0005/2026",
            issueDate: new DateOnly(2026, 10, 2), serialNumber: 5);
        legacy.SequenceYear = 2026;
        await db.Context.SaveChangesAsync();

        var legacyAudit = new AuditContext();
        var legacyService = CreateAuditedOfferService(db.Context, store, legacyAudit);
        var movedLegacy = await legacyService.UpdateAsync(
            legacy.Id, Draft(basics, new DateOnly(2027, 1, 20)), basics.User.Id, CancellationToken.None);

        Assert.Equal("Loc/0002-2027/YL/TU", movedLegacy.Reference);
        Assert.False(legacyAudit.Details.ContainsKey("freedNumber"));
        // Only #1 from the standard offer was freed in 2026; #5 was never released.
        Assert.Equal(1, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
        Assert.Equal(2, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
    }

    [Fact]
    public async Task Create_rejects_duplicate_serial_in_same_year_even_when_type_or_initials_differ()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var existing = TestFactory.AddOffer(
            db.Context, basics, "Loc/0421-2026/YL/AA",
            issueDate: new DateOnly(2026, 12, 20), serialNumber: 421);
        existing.SequenceYear = 0; // Also covers rows written before sequence_year was populated.
        await db.Context.SaveChangesAsync();

        var laggingStore = new InMemoryDocumentSequenceStore();
        laggingStore.Seed(DocumentKind.Offer, 2026, 420); // Next AllocateAsync returns 421.
        var service = TestFactory.CreateOfferService(db.Context, sequences: laggingStore);

        var draft = new OfferDraftDto
        {
            OfferType = OfferType.Int,
            IssueDate = new DateOnly(2026, 12, 22),
            CustomerId = basics.Customer.Id,
            PaymentTermId = basics.PaymentTerm.Id
        };

        await Assert.ThrowsAsync<ConflictException>(
            () => service.CreateAsync(draft, basics.User.Id, CancellationToken.None));
    }

    [Fact]
    public async Task List_versions_and_customer_offers_fall_back_to_issue_date_year_when_sequence_year_is_zero()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var legacy = TestFactory.AddOffer(
            db.Context, basics, "Loc/0421-2026/YL/TU",
            issueDate: new DateOnly(2026, 12, 22), serialNumber: 421);
        legacy.SequenceYear = 0;
        await db.Context.SaveChangesAsync();

        var offerService = TestFactory.CreateOfferService(db.Context);
        var list = await offerService.GetListAsync(new OfferQueryParamsDto(), CancellationToken.None);
        Assert.Equal(2026, Assert.Single(list.Items).SequenceYear);

        var versions = await offerService.GetVersionsAsync(legacy.Id, CancellationToken.None);
        Assert.Equal(2026, Assert.Single(versions).SequenceYear);

        var customerService = TestFactory.CreateCustomerService(db.Context);
        var customerOffers = await customerService.GetOffersAsync(basics.Customer.Id, 1, 20, CancellationToken.None);
        Assert.Equal(2026, Assert.Single(customerOffers.Items).SequenceYear);
    }

    [Fact]
    public void DocumentSequenceStore_raw_sql_contains_no_format_placeholders()
    {
        Assert.NotEmpty(DocumentSequenceStore.AllRawSqlTemplates);
        foreach (var sql in DocumentSequenceStore.AllRawSqlTemplates)
        {
            Assert.False(string.IsNullOrWhiteSpace(sql));
            Assert.DoesNotContain('{', sql);
            Assert.DoesNotContain('}', sql);
            Assert.Equal(sql, string.Format(CultureInfo.InvariantCulture, sql));
        }
    }

    private static OfferService CreateAuditedOfferService(
        sales_portal.infrastructure.Contexts.AppDbContext context,
        IDocumentSequenceStore store,
        IAuditContext audit)
    {
        var catalog = new CatalogService(
            new Repository<PaymentTerm>(context),
            new Repository<PackageType>(context),
            new Repository<BankAccount>(context),
            new Repository<CompanySettings>(context),
            new Repository<WorkspaceSettings>(context),
            new Repository<Customer>(context),
            new Repository<User>(context),
            new Repository<Material>(context));

        return new OfferService(
            new Repository<Offer>(context),
            new Repository<OfferLine>(context),
            new Repository<OfferLinePackaging>(context),
            new Repository<OfferDeliveryBatch>(context),
            new Repository<OfferDeliveryAllocation>(context),
            catalog,
            new OfferCalculator(new OfferDocumentBuilder()),
            sequences: store,
            users: new Repository<User>(context),
            audit: audit);
    }

    private static OfferDraftDto Draft(SeededBasics basics, DateOnly issueDate) => new()
    {
        OfferType = OfferType.Loc,
        IssueDate = issueDate,
        CustomerId = basics.Customer.Id,
        PaymentTermId = basics.PaymentTerm.Id
    };
}
