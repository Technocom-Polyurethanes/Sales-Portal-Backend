using sales_portal.core.DTOs;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using Xunit;

namespace SalesPortal.Tests;

/// <summary>Section 4.4: offer details and documents are built from current master data.</summary>
public class OfferLiveDetailsTests
{
    [Fact]
    public async Task Renaming_customer_and_material_changes_detail_and_document_without_resaving()
    {
        using var db = new TestDatabase();
        var setup = Seed(db);
        var service = TestFactory.CreateOfferService(db.Context);
        var created = await CreateAsync(service, setup, bankAccountIds: [setup.BankA.Id]);

        setup.Basics.Customer.Name = "Renamed Customer";
        setup.Basics.Customer.NameAr = "عميل جديد";
        setup.Basics.Customer.Address = "New address";
        setup.Material.ItemCode = "MAT-NEW";
        setup.Material.Name = "Renamed Material";
        setup.Material.Category = "Iso";
        setup.Drum.Name = "Barrel";
        await db.Context.SaveChangesAsync();

        var detail = await service.GetByIdAsync(created.Id, CancellationToken.None);
        var document = await service.GetDocumentAsync(created.Id, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.NotNull(document);
        Assert.Equal("Renamed Customer", detail!.Customer!.Name);
        Assert.Equal("New address", detail.Customer.Address);
        var line = Assert.Single(detail.Lines);
        Assert.Equal("MAT-NEW", line.MaterialCode);
        Assert.Equal("Renamed Material", line.MaterialName);
        Assert.Equal("Iso", line.Category);
        Assert.Equal("Barrel", Assert.Single(line.Packaging).PackageTypeName);

        Assert.Equal("Renamed Customer", document!.BillTo.Name);
        var item = Assert.Single(document.Items);
        Assert.Equal("Renamed Material", item.MaterialName);
        Assert.Equal("MAT-NEW", item.MaterialCode);
        Assert.Contains("Barrel", item.PackagingText);
        Assert.Equal(detail.Document!.BillTo.Name, document.BillTo.Name);
    }

    [Fact]
    public async Task Deactivated_or_renamed_banks_never_break_reading_an_offer()
    {
        using var db = new TestDatabase();
        var setup = Seed(db);
        var service = TestFactory.CreateOfferService(db.Context);
        var created = await CreateAsync(service, setup, bankAccountIds: [setup.BankA.Id, setup.BankB.Id]);

        setup.BankA.Bank = "Bank A Renamed";
        setup.BankB.IsActive = false;
        await db.Context.SaveChangesAsync();

        var detail = await service.GetByIdAsync(created.Id, CancellationToken.None);
        var document = await service.GetDocumentAsync(created.Id, CancellationToken.None);

        Assert.NotNull(detail);
        Assert.Equal(created.BankAccountIds, detail!.BankAccountIds);
        var bank = Assert.Single(document!.BankAccounts);
        Assert.Equal("Bank A Renamed", bank.Bank);
    }

    private static async Task<OfferDetailDto> CreateAsync(OfferService service, Setup setup, Guid[]? bankAccountIds)
    {
        var draft = new OfferDraftDto
        {
            OfferType = OfferType.Loc,
            IssueDate = new DateOnly(2026, 10, 21),
            CustomerId = setup.Basics.Customer.Id,
            PaymentTermId = setup.Basics.PaymentTerm.Id,
            BankAccountIds = bankAccountIds,
            Lines =
            [
                new OfferDraftLineDto
                {
                    Id = Guid.NewGuid(),
                    SortOrder = 1,
                    MaterialId = setup.Material.Id,
                    RatePerKg = 10m,
                    Packaging =
                    [
                        new OfferDraftPackagingDto
                        {
                            Id = Guid.NewGuid(),
                            SortOrder = 1,
                            PackageTypeId = setup.Drum.Id,
                            WeightPerPackageKg = 200m,
                            Packages = 2
                        }
                    ]
                }
            ]
        };

        return await service.CreateAsync(draft, setup.Basics.User.Id, CancellationToken.None);
    }

    private static Setup Seed(TestDatabase db)
    {
        var basics = TestFactory.SeedBasics(db.Context);
        var material = new Material { ItemCode = "MAT-1", Name = "Material", Category = "Polyol" };
        var drum = new PackageType { Name = "Drum", NameAr = "برميل" };
        var bankA = Bank("Bank A", sortOrder: 1);
        var bankB = Bank("Bank B", sortOrder: 2);

        db.Context.AddRange(material, drum, bankA, bankB);
        db.Context.SaveChanges();

        return new Setup(basics, material, drum, bankA, bankB);
    }

    private static BankAccount Bank(string name, int sortOrder) => new()
    {
        Bank = name,
        Branch = "Branch",
        AccountHolderName = "Holder",
        AccountNumber = name.Replace(" ", string.Empty),
        Swift = "SWIFT",
        Iban = "EG123",
        Currency = "EGP",
        SortOrder = sortOrder,
        IsActive = true
    };

    private sealed record Setup(
        SeededBasics Basics,
        Material Material,
        PackageType Drum,
        BankAccount BankA,
        BankAccount BankB);
}
