using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using sales_portal.core.Caching;
using sales_portal.core.Live;
using sales_portal.core.Notifications;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Contexts;

namespace SalesPortal.Tests;

// Tests that read or set process-wide environment variables (JWT_*, BOOTSTRAP_ADMIN_*,
// host startup) share this collection so xUnit runs them one at a time.
internal static class ProcessEnvironment
{
    public const string Name = "ProcessEnvironment";
}

internal sealed class TestDatabase : IDisposable
{
    public TestDatabase()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sales-portal-tests-{Guid.NewGuid()}")
            .ConfigureWarnings(warnings =>
                warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        Context = new AppDbContext(options);
    }

    public AppDbContext Context { get; }

    public void Dispose() => Context.Dispose();
}

internal static class TestFactory
{
    public static OfferService CreateOfferService(
        AppDbContext context,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null,
        sales_portal.domain.Interfaces.IDocumentSequenceStore? sequences = null)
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
            actor: actor,
            publisher: publisher,
            sequences: sequences ?? CreateSequenceStore(context),
            users: new Repository<User>(context),
            reviews: new Repository<DocumentReview>(context));
    }

    public static ReviewService CreateReviewService(
        AppDbContext context,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null,
        IChangeBroadcaster? changes = null,
        sales_portal.core.Audit.IAuditContext? audit = null)
    {
        var offers = CreateOfferService(context, actor, publisher);
        return new ReviewService(
            new Repository<Offer>(context),
            new Repository<DocumentReview>(context),
            new Repository<User>(context),
            offers,
            changes: changes,
            actor: actor,
            publisher: publisher,
            audit: audit);
    }

    public static global::SalesPortal.Tests.TestSupport.InMemoryDocumentSequenceStore CreateSequenceStore(AppDbContext context)
    {
        var store = new global::SalesPortal.Tests.TestSupport.InMemoryDocumentSequenceStore();
        var offers = context.Offers.AsNoTracking().ToList();
        foreach (var yearGroup in offers.GroupBy(o => o.SequenceYear > 0 ? o.SequenceYear : o.IssueDate.Year))
        {
            var max = 0;
            foreach (var offer in yearGroup)
            {
                var n = offer.SerialNumber;
                if (sales_portal.core.Calculations.ReferenceRules.TryGetSequence(offer.Reference, out var parsed) && parsed > n)
                    n = parsed;
                if (n > max) max = n;
            }
            if (max > 0)
                store.Seed(DocumentKind.Offer, yearGroup.Key, max);
        }
        return store;
    }

    public static CustomerService CreateCustomerService(
        AppDbContext context,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null)
        => new(new Repository<Customer>(context), new Repository<Offer>(context), actor: actor, publisher: publisher, users: new Repository<User>(context));

    public static MaterialService CreateMaterialService(
        AppDbContext context,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null)
        => new(new Repository<Material>(context), new Repository<Offer>(context), actor: actor, publisher: publisher);

    public static BankAccountService CreateBankAccountService(
        AppDbContext context,
        IReferenceDataCache? cache = null,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null)
        => new(new Repository<BankAccount>(context), cache, actor, publisher);

    public static UserService CreateUserService(
        AppDbContext context,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null,
        INotificationBroadcaster? notifications = null)
        => new(
            new Repository<User>(context),
            new Repository<Offer>(context),
            actor: actor,
            publisher: publisher,
            notifications: notifications,
            reviews: new Repository<DocumentReview>(context));

    public static ImportService CreateImportService(
        AppDbContext context,
        INotificationPublisher? publisher = null,
        ICurrentActor? actor = null)
        => new(
            new Repository<ImportBatch>(context),
            new Repository<Customer>(context),
            new Repository<Material>(context),
            new Repository<PaymentTerm>(context),
            new Repository<User>(context),
            new Repository<BankAccount>(context),
            publisher: publisher,
            actor: actor);

    public static SettingsService CreateSettingsService(AppDbContext context)
        => new(
            new Repository<CompanySettings>(context),
            new Repository<WorkspaceSettings>(context),
            new Repository<BankAccount>(context));

    public static SeededBasics SeedBasics(AppDbContext context)
    {
        var user = new User
        {
            Username = "tester",
            FullName = "Test User",
            Initials = "TU",
            PasswordHash = "not-used",
            Role = UserRole.Admin
        };

        var secondUser = new User
        {
            Username = "modifier",
            FullName = "Modifier User",
            Initials = "MU",
            PasswordHash = "not-used",
            Role = UserRole.Admin
        };

        var customer = new Customer
        {
            CustomerCode = "CUST-TEST",
            Name = "Test Customer",
            NameAr = "عميل اختبار",
            Address = "Test address",
            City = "Cairo"
        };

        var paymentTerm = new PaymentTerm
        {
            Code = "transfer-order",
            Label = "Bank Transfer",
            LabelAr = "تحويل بنكي",
            Days = 0
        };

        context.AddRange(user, secondUser, customer, paymentTerm);
        context.SaveChanges();

        return new SeededBasics(user, secondUser, customer, paymentTerm);
    }

    public static Offer AddOffer(
        AppDbContext context,
        SeededBasics basics,
        string reference,
        int version = 1,
        OfferStatus status = OfferStatus.Draft,
        DateOnly? issueDate = null,
        Guid? updatedByUserId = null,
        int? serialNumber = null,
        OfferType offerType = OfferType.Loc)
    {
        var offer = new Offer
        {
            Reference = reference,
            OfferType = offerType,
            SerialNumber = serialNumber ?? version,
            Version = version,
            CustomerId = basics.Customer.Id,
            CreatedByUserId = basics.User.Id,
            UpdatedByUserId = updatedByUserId ?? basics.User.Id,
            IssueDate = issueDate ?? new DateOnly(2026, 10, 1),
            DueDate = issueDate ?? new DateOnly(2026, 10, 1),
            PaymentTermId = basics.PaymentTerm.Id,
            Status = status,
            SnapshotJson = "{}"
        };

        // Versions that share a reference form one chain, like offers created through the service.
        offer.RootOfferId = context.Offers
            .Where(existing => existing.Reference == reference)
            .Select(existing => (Guid?)existing.RootOfferId)
            .FirstOrDefault() ?? offer.Id;

        context.Offers.Add(offer);
        context.SaveChanges();
        return offer;
    }
}

internal sealed record SeededBasics(
    User User,
    User SecondUser,
    Customer Customer,
    PaymentTerm PaymentTerm);

/// <summary>A throwaway folder under the OS temp directory, removed on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sales-portal-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a locked file must not fail a test run.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class ImportTestFiles
{
    public static MemoryStream Csv(string text) => new(System.Text.Encoding.UTF8.GetBytes(text));

    public static MemoryStream BomCsv(string text) => new(
    [
        0xEF, 0xBB, 0xBF,
        .. System.Text.Encoding.UTF8.GetBytes(text)
    ]);

    public const string CustomerHeader =
        "customerCode,erpNextId,name,nameAr,taxId,contactPerson,contactPersonAr,email,phone,city,cityAr,address,addressAr,defaultPaymentTerm,defaultCurrency";

    public const string MaterialHeader =
        "itemCode,erpNextItemCode,name,category,referencePricePerKg,uom,isActive,defaultWeightKg";

    public const string PriceHeader = "itemCode,referencePricePerKg";

    public const string BankAccountHeader =
        "bank,bankAr,branch,branchAr,accountHolderName,accountHolderNameAr,accountNumber,swift,iban,currency,isActive,sortOrder";

    public static Task<sales_portal.core.DTOs.ImportPreviewDto> PreviewAsync(
        AppDbContext context,
        string type,
        string csv,
        string fileName = "import.csv")
    {
        var stream = Csv(csv);
        return TestFactory.CreateImportService(context)
            .PreviewAsync(type, stream, fileName, stream.Length, null, CancellationToken.None);
    }
}
