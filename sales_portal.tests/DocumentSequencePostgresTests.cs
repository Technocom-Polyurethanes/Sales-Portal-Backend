using Microsoft.EntityFrameworkCore;
using Npgsql;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class DocumentSequencePostgresTests
{
    private const string TestConnectionStringEnv = "SALES_PORTAL_TEST_DB_CONNECTION_STRING";

    private static string? ConnectionString() => Environment.GetEnvironmentVariable(TestConnectionStringEnv);

    private static AppDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("sales_portal.infrastructure"))
            .UseSnakeCaseNamingConvention()
            .Options);

    private static async Task<AppDbContext> PrepareAsync()
    {
        var cs = ConnectionString()!;
        await using (var cleanup = CreateContext(cs))
        {
            // Throwaway/local DB only: drop and recreate schema objects via migrations.
            await cleanup.Database.EnsureDeletedAsync();
        }
        var context = CreateContext(cs);
        await context.Database.MigrateAsync();
        return context;
    }

    [Fact]
    public async Task Sequence_allocates_reuses_and_releases_only_offer_numbers()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var setup = await PrepareAsync();

        // Seed legacy rows (both formats handled by migration seed regex).
        var user = new User { Username = "u1", FullName = "U One", Initials = "UO", PasswordHash = "x", Role = UserRole.Admin };
        var user2 = new User { Username = "u2", FullName = "U Two", Initials = "UT", PasswordHash = "x", Role = UserRole.Admin };
        var customer = new Customer { CustomerCode = "C1", Name = "Cust", Address = "A", City = "Cairo" };
        var pt = new PaymentTerm { Code = "t", Label = "T", LabelAr = "T", Days = 0 };
        setup.AddRange(user, user2, customer, pt);
        await setup.SaveChangesAsync();

        Offer MakeOffer(string reference, int serial, int year)
        {
            var id = Guid.NewGuid();
            return new Offer
            {
                Id = id,
                RootOfferId = id,
                Reference = reference,
                OfferType = OfferType.Loc,
                SerialNumber = serial,
                SequenceYear = year,
                Version = 1,
                CustomerId = customer.Id,
                CreatedByUserId = user.Id,
                UpdatedByUserId = user.Id,
                IssueDate = new DateOnly(year, 1, 10),
                DueDate = new DateOnly(year, 1, 10),
                PaymentTermId = pt.Id,
                Status = OfferStatus.Draft,
                SnapshotJson = "{}"
            };
        }

        // Legacy formats: Loc/0002-2026/YL/AA and 0005/2026
        var o2 = MakeOffer("Loc/0002-2026/YL/AA", 2, 2026);
        var o5 = MakeOffer("0005/2026", 5, 2026);
        setup.Offers.AddRange(o2, o5);
        await setup.SaveChangesAsync();

        // The migration seed ran before these rows existed; apply the same upsert so the counter reflects legacy rows.
        await setup.Database.ExecuteSqlRawAsync(@"
INSERT INTO document_sequences (document_kind, year, last_value)
SELECT 'offer', 2026,
       MAX(GREATEST(serial_number,
           COALESCE((substring(reference from '^(?:[Ll]oc|[Ii]nt)/([0-9]{1,9})(?:-[0-9]{4})?/'))::int,
                    (substring(reference from '^([0-9]{1,9})/'))::int, 0)))
FROM offers WHERE EXTRACT(YEAR FROM issue_date)::int = 2026
ON CONFLICT (document_kind, year) DO UPDATE
  SET last_value = GREATEST(document_sequences.last_value, EXCLUDED.last_value);");

        // 30 parallel allocations per kind
        var offerTasks = Enumerable.Range(0, 30).Select(async _ =>
        {
            await using var ctx = CreateContext(ConnectionString()!);
            var store = new DocumentSequenceStore(ctx);
            await using var tx = await ctx.Database.BeginTransactionAsync();
            var n = await store.AllocateAsync(DocumentKind.Offer, 2026, null);
            await tx.CommitAsync();
            return n;
        });
        var poTasks = Enumerable.Range(0, 30).Select(async _ =>
        {
            await using var ctx = CreateContext(ConnectionString()!);
            var store = new DocumentSequenceStore(ctx);
            await using var tx = await ctx.Database.BeginTransactionAsync();
            var n = await store.AllocateAsync(DocumentKind.PurchaseOrder, 2026, null);
            await tx.CommitAsync();
            return n;
        });

        var offerNumbers = (await Task.WhenAll(offerTasks)).OrderBy(x => x).ToArray();
        var poNumbers = (await Task.WhenAll(poTasks)).OrderBy(x => x).ToArray();

        Assert.Equal(30, offerNumbers.Distinct().Count());
        Assert.Equal(Enumerable.Range(6, 30), offerNumbers); // legacy max was 5
        Assert.Equal(30, poNumbers.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 30), poNumbers); // independent counter

        // Delete an offer chain directly -> releases only offer number
        await using (var del = CreateContext(ConnectionString()!))
        {
            var toDelete = await del.Offers.SingleAsync(o => o.Id == o5.Id);
            del.Offers.Remove(toDelete);
            await del.SaveChangesAsync();
        }

        // Delete an offer chain via customer cascade (deleting customer removes its offers).
        var cascadeCustomer = new Customer { CustomerCode = "C2", Name = "Cascade", Address = "A", City = "Cairo" };
        await using (var ctx = CreateContext(ConnectionString()!))
        {
            ctx.Customers.Add(cascadeCustomer);
            await ctx.SaveChangesAsync();
            var o = MakeOffer("Loc/0040-2026/YL/BB", 40, 2026);
            o.CustomerId = cascadeCustomer.Id;
            ctx.Offers.Add(o);
            await ctx.SaveChangesAsync();

            var c = await ctx.Customers.SingleAsync(x => x.Id == cascadeCustomer.Id);
            ctx.Customers.Remove(c);
            await ctx.SaveChangesAsync();
        }

        // Assert released numbers contain only offer kind
        await using (var check = CreateContext(ConnectionString()!))
        {
            var released = await check.Database.SqlQueryRaw<ReleasedRow>(
                "SELECT document_kind AS \"Kind\", year AS \"Year\", number AS \"Number\" FROM released_sequence_numbers ORDER BY document_kind, number")
                .ToListAsync();
            Assert.All(released, r => Assert.Equal("offer", r.Kind));
            // A legacy reference never releases its number; the cascaded offer does.
            Assert.DoesNotContain(released, r => r.Number == 5);
            Assert.Contains(released, r => r.Number == 40 && r.Year == 2026);
            Assert.DoesNotContain(released, r => r.Kind == "purchase_order");
        }
    }

    private sealed class ReleasedRow
    {
        public string Kind { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Number { get; set; }
    }
}
