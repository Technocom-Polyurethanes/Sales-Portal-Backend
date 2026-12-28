using System.Text.Json;
using System.Text.Json.Nodes;
using sales_portal.core.DTOs;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using Xunit;

namespace SalesPortal.Tests;

public class OfferLineUomTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid CustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PaymentTermId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid MaterialId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid PackageTypeId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    [Theory]
    [InlineData("kg", 100d, 3990d, 399000d)]
    [InlineData("ton", 100000d, 3.99d, 399000d)]
    [InlineData("unit", 21000d, 19d, 399000d)]
    public void Billed_quantity_and_amount_follow_the_line_uom(
        string uom,
        double ratePerKg,
        double expectedQuantity,
        double expectedAmount)
    {
        var result = Calculate(DraftWithLines(new LineSpec(uom, (decimal)ratePerKg)));
        var json = Serialize(result);

        Assert.Empty(result.ValidationErrors);
        var line = json.GetProperty("lines")[0];
        Assert.Equal(uom, line.GetProperty("uom").GetString());
        Assert.Equal((decimal)expectedQuantity, line.GetProperty("quantity").GetDecimal());
        Assert.Equal((decimal)expectedAmount, line.GetProperty("amount").GetDecimal());
        Assert.Equal(3990m, line.GetProperty("quantityKg").GetDecimal());

        var item = json.GetProperty("document").GetProperty("items")[0];
        Assert.Equal(uom, item.GetProperty("uom").GetString());
        Assert.Equal((decimal)expectedQuantity, item.GetProperty("quantity").GetDecimal());
        Assert.Equal(3990m, item.GetProperty("quantityKg").GetDecimal());
        Assert.Equal((decimal)expectedAmount, item.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public void Missing_uom_defaults_to_kg_even_when_the_material_says_ton()
    {
        var result = Calculate(DraftWithLines(new LineSpec("", 100m)));
        var line = Serialize(result).GetProperty("lines")[0];

        Assert.Empty(result.ValidationErrors);
        Assert.Equal("kg", line.GetProperty("uom").GetString());
        Assert.Equal(3990m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal(399000m, line.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public void Unknown_uom_is_a_validation_error()
    {
        var result = Calculate(DraftWithLines(new LineSpec("pound", 100m)));

        Assert.Contains("Unit of measure pound was not found on line 1.", result.ValidationErrors);
    }

    [Fact]
    public void Mixed_uom_lines_add_up_with_the_existing_total_rules()
    {
        var result = Calculate(DraftWithLines(
            new LineSpec("kg", 100m),
            new LineSpec("ton", 100000m),
            new LineSpec("unit", 21000m)));
        var json = Serialize(result);

        Assert.Empty(result.ValidationErrors);
        Assert.Equal(1197000m, json.GetProperty("totals").GetProperty("subtotal").GetDecimal());
        Assert.Equal(1197000m, json.GetProperty("totals").GetProperty("total").GetDecimal());
        Assert.Equal([3990m, 3.99m, 19m], json.GetProperty("lines").EnumerateArray()
            .Select(line => line.GetProperty("quantity").GetDecimal()).ToArray());
        Assert.All(json.GetProperty("lines").EnumerateArray(),
            line => Assert.Equal(399000m, line.GetProperty("amount").GetDecimal()));
    }

    [Fact]
    public void Unit_uom_keeps_the_weight_based_packaging_and_delivery_text()
    {
        var draft = DraftWithLines(new LineSpec("unit", 21000m));
        var line = draft.Lines[0];
        draft.DeliveryBatches.Add(new OfferDraftDeliveryBatchDto
        {
            Id = Guid.NewGuid(),
            BatchNumber = 1,
            DeliveryDate = new DateOnly(2026, 11, 20),
            Allocations =
            [
                new OfferDraftDeliveryAllocationDto
                {
                    Id = Guid.NewGuid(),
                    OfferLineId = line.Id,
                    OfferLinePackagingId = line.Packaging[0].Id,
                    MaterialId = MaterialId,
                    PackageTypeId = PackageTypeId,
                    Packages = 19
                }
            ]
        });

        var json = Serialize(Calculate(draft));
        var item = json.GetProperty("document").GetProperty("items")[0];
        var allocation = json.GetProperty("deliveryBatches")[0].GetProperty("allocations")[0];

        Assert.Equal("19 Drum × 210 kg = 3,990.00 kg", item.GetProperty("packagingText").GetString());
        Assert.Equal(3990m, item.GetProperty("quantityKg").GetDecimal());
        Assert.Equal(19, item.GetProperty("quantity").GetDecimal());
        Assert.Equal(19, allocation.GetProperty("packages").GetInt32());
        Assert.Equal(3990m, allocation.GetProperty("totalWeightKg").GetDecimal());
        Assert.Equal(3990m, json.GetProperty("deliveryBatches")[0].GetProperty("totalWeightKg").GetDecimal());
    }

    [Fact]
    public async Task Revise_keeps_the_line_uom_and_billed_quantity()
    {
        using var db = new TestDatabase();
        var (service, basics) = await SeededServiceAsync(db);
        var created = await service.CreateAsync(
            DraftWithLines(new LineSpec("ton", 100000m)), basics.User.Id, CancellationToken.None);

        var revised = await service.ReviseAsync(created.Id, basics.User.Id, CancellationToken.None);
        var line = Serialize(revised.Lines[0]);

        Assert.Equal("ton", line.GetProperty("uom").GetString());
        Assert.Equal(3.99m, line.GetProperty("quantity").GetDecimal());
        var item = Serialize(revised.Document!).GetProperty("items")[0];
        Assert.Equal(3990m, item.GetProperty("quantityKg").GetDecimal());
        Assert.Equal(399000m, item.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Legacy_snapshot_without_uom_or_quantity_still_renders_in_kg()
    {
        using var db = new TestDatabase();
        var (service, basics) = await SeededServiceAsync(db);
        var offer = TestFactory.AddOffer(db.Context, basics, "Loc/100/YL/AA");

        // A legacy line: no unit stored, stale name copies that must never be read back.
        var line = new OfferLine
        {
            OfferId = offer.Id,
            SortOrder = 1,
            MaterialId = MaterialId,
            MaterialCode = "STALE",
            MaterialName = "STALE",
            Category = "STALE",
            RatePerKg = 100000m,
            Uom = string.Empty,
            QuantityKg = 3990m,
            Amount = 399000m
        };
        line.Packaging.Add(new OfferLinePackaging
        {
            SortOrder = 1,
            PackageTypeId = PackageTypeId,
            PackageTypeName = "STALE",
            PackageTypeNameAr = "STALE",
            WeightPerPackageKg = 210m,
            Packages = 19
        });
        db.Context.OfferLines.Add(line);
        offer.SnapshotJson = "{}";
        await db.Context.SaveChangesAsync();

        var detail = await service.GetByIdAsync(offer.Id, CancellationToken.None);
        var item = Serialize(detail!.Document!).GetProperty("items")[0];

        Assert.Equal("kg", item.GetProperty("uom").GetString());
        Assert.Equal(3990m, item.GetProperty("quantity").GetDecimal());
        Assert.Equal(3990m, item.GetProperty("quantityKg").GetDecimal());
        Assert.Equal(100000m, item.GetProperty("ratePerKg").GetDecimal());
        Assert.Equal(399000m, item.GetProperty("amount").GetDecimal());
        Assert.Equal("19 Drum × 210 kg = 3,990.00 kg", item.GetProperty("packagingText").GetString());
    }

    private static JsonElement Serialize<T>(T value) => JsonSerializer.SerializeToElement(value, Json);

    private static OfferCalculateResponseDto Calculate(OfferDraftDto draft)
        => new OfferCalculator(new OfferDocumentBuilder()).Calculate(draft, Catalog());

    private static OfferDraftDto DraftWithLines(params LineSpec[] specs)
    {
        var payload = new
        {
            reference = "Loc/100/YL/AA",
            offerType = OfferType.Loc,
            issueDate = "2026-11-01",
            customerId = CustomerId,
            paymentTermId = PaymentTermId,
            deliveryMode = OfferDeliveryMode.Batches,
            lines = specs.Select((spec, index) => new
            {
                id = Guid.NewGuid(),
                sortOrder = index + 1,
                materialId = MaterialId,
                uom = spec.Uom,
                ratePerKg = spec.RatePerKg,
                packaging = new[]
                {
                    new
                    {
                        id = Guid.NewGuid(),
                        sortOrder = 1,
                        packageTypeId = PackageTypeId,
                        weightPerPackageKg = spec.WeightPerPackageKg,
                        packages = spec.Packages
                    }
                }
            }).ToArray(),
            deliveryBatches = Array.Empty<object>()
        };

        return JsonSerializer.Deserialize<OfferDraftDto>(JsonSerializer.Serialize(payload, Json), Json)!;
    }

    private static OfferCatalog Catalog()
        => new()
        {
            Customer = new Customer { Id = CustomerId, Name = "Test Customer" },
            PaymentTerm = new PaymentTerm { Id = PaymentTermId, Label = "Bank Transfer", Days = 0 },
            PaymentTerms = [new PaymentTerm { Id = PaymentTermId, Label = "Bank Transfer", Days = 0 }],
            // Material.Uom stays a catalogue attribute; the line UOM is chosen on the offer line.
            Materials = [new Material { Id = MaterialId, ItemCode = "M-1", Name = "Material", Category = "Polyol", Uom = "ton" }],
            PackageTypes = [new PackageType { Id = PackageTypeId, Name = "Drum", NameAr = "برميل" }],
            CompanySettings = new CompanySettings { Name = "TECHNOCOM", ReferencePrefix = "YL" }
        };

    private static async Task<(OfferService Service, SeededBasics Basics)> SeededServiceAsync(TestDatabase db)
    {
        var basics = TestFactory.SeedBasics(db.Context);
        db.Context.AddRange(
            new Customer
            {
                Id = CustomerId,
                CustomerCode = "CUST-UOM",
                Name = "UOM Customer",
                Address = "Test address"
            },
            new PaymentTerm
            {
                Id = PaymentTermId,
                Code = "uom-terms",
                Label = "Bank Transfer",
                LabelAr = "تحويل بنكي",
                Days = 0
            },
            new Material
            {
                Id = MaterialId,
                ItemCode = "M-1",
                Name = "Material",
                Category = "Polyol",
                Uom = "ton"
            },
            new PackageType { Id = PackageTypeId, Name = "Drum", NameAr = "برميل" });
        await db.Context.SaveChangesAsync();
        return (TestFactory.CreateOfferService(db.Context), basics);
    }

    private sealed record LineSpec(
        string Uom,
        decimal RatePerKg,
        int Packages = 19,
        decimal WeightPerPackageKg = 210m);
}
