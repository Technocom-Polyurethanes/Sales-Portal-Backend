using Microsoft.EntityFrameworkCore;
using Npgsql;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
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

        // Delete one version of a multi-version chain -> releases nothing while v1 remains,
        // then delete via CustomerService.DeleteAsync -> removes remaining chain and releases 40.
        var cascadeCustomer = new Customer { CustomerCode = "C2", Name = "Cascade", Address = "A", City = "Cairo" };
        await using (var ctx = CreateContext(ConnectionString()!))
        {
            ctx.Customers.Add(cascadeCustomer);
            await ctx.SaveChangesAsync();

            var v1 = MakeOffer("Loc/0040-2026/YL/BB", 40, 2026);
            v1.CustomerId = cascadeCustomer.Id;
            var v2 = MakeOffer("Loc/0040-2026/YL/BB", 40, 2026);
            v2.CustomerId = cascadeCustomer.Id;
            v2.RootOfferId = v1.Id;
            v2.ParentOfferId = v1.Id;
            v2.Version = 2;
            ctx.Offers.AddRange(v1, v2);
            await ctx.SaveChangesAsync();

            ctx.Offers.Remove(v2);
            await ctx.SaveChangesAsync();

            var releasedMidChain = await ctx.Database.SqlQueryRaw<ReleasedRow>(
                "SELECT document_kind AS \"Kind\", year AS \"Year\", number AS \"Number\" FROM released_sequence_numbers WHERE document_kind = 'offer' AND year = 2026 AND number = 40")
                .ToListAsync();
            Assert.Empty(releasedMidChain);

            var customerService = new CustomerService(new Repository<Customer>(ctx), new Repository<Offer>(ctx));
            Assert.True(await customerService.DeleteAsync(cascadeCustomer.Id, CancellationToken.None));
        }

        // Delete a user owning a multi-version chain via UserService.DeleteAsync -> releases 41 once.
        var deletedUser = new User { Username = "u_del", FullName = "User Delete", Initials = "UD", PasswordHash = "x", Role = UserRole.Sales };
        await using (var ctx = CreateContext(ConnectionString()!))
        {
            ctx.Users.Add(deletedUser);
            await ctx.SaveChangesAsync();

            var v1 = MakeOffer("Loc/0041-2026/YL/UD", 41, 2026);
            v1.CreatedByUserId = deletedUser.Id;
            v1.UpdatedByUserId = deletedUser.Id;
            var v2 = MakeOffer("Loc/0041-2026/YL/UD", 41, 2026);
            v2.CreatedByUserId = deletedUser.Id;
            v2.UpdatedByUserId = deletedUser.Id;
            v2.RootOfferId = v1.Id;
            v2.ParentOfferId = v1.Id;
            v2.Version = 2;
            ctx.Offers.AddRange(v1, v2);
            await ctx.SaveChangesAsync();

            var userService = new UserService(new Repository<User>(ctx), new Repository<Offer>(ctx));
            Assert.True(await userService.DeleteAsync(deletedUser.Id, user.Id, CancellationToken.None));
        }

        // Assert released numbers contain only offer kind
        await using (var check = CreateContext(ConnectionString()!))
        {
            var released = await check.Database.SqlQueryRaw<ReleasedRow>(
                "SELECT document_kind AS \"Kind\", year AS \"Year\", number AS \"Number\" FROM released_sequence_numbers ORDER BY document_kind, number")
                .ToListAsync();
            Assert.All(released, r => Assert.Equal("offer", r.Kind));
            // A legacy reference never releases its number; customer and user deletes release each chain once.
            Assert.DoesNotContain(released, r => r.Number == 5);
            Assert.Equal(1, released.Count(r => r.Number == 40 && r.Year == 2026));
            Assert.Equal(1, released.Count(r => r.Number == 41 && r.Year == 2026));
            Assert.DoesNotContain(released, r => r.Kind == "purchase_order");
        }
    }

    [Fact]
    public async Task Sync_and_runtime_guards_heal_lagging_counter_and_occupied_released_numbers()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var setup = await PrepareAsync();

        var user = new User { Username = "u_sync", FullName = "U Sync", Initials = "US", PasswordHash = "x", Role = UserRole.Admin };
        var customer = new Customer { CustomerCode = "CS1", Name = "Cust Sync", Address = "A", City = "Cairo" };
        var pt = new PaymentTerm { Code = "ts", Label = "T", LabelAr = "T", Days = 0 };
        setup.AddRange(user, customer, pt);
        await setup.SaveChangesAsync();

        // Simulate migration having seeded 420 before offers 421..425 were created by older code (sequence_year = 0).
        await setup.Database.ExecuteSqlRawAsync(
            "INSERT INTO document_sequences (document_kind, year, last_value) VALUES ('offer', 2026, 420);");

        for (var serial = 421; serial <= 425; serial++)
        {
            var id = Guid.NewGuid();
            setup.Offers.Add(new Offer
            {
                Id = id,
                RootOfferId = id,
                Reference = $"Loc/{serial:0000}-2026/YL/US",
                OfferType = OfferType.Loc,
                SerialNumber = serial,
                SequenceYear = 0,
                Version = 1,
                CustomerId = customer.Id,
                CreatedByUserId = user.Id,
                UpdatedByUserId = user.Id,
                IssueDate = new DateOnly(2026, 12, 22),
                DueDate = new DateOnly(2026, 12, 22),
                PaymentTermId = pt.Id,
                Status = OfferStatus.Draft,
                SnapshotJson = "{}"
            });
        }
        await setup.SaveChangesAsync();

        // Stale occupied number 421 and genuinely free deleted number 419.
        await setup.Database.ExecuteSqlRawAsync(
            "INSERT INTO released_sequence_numbers (document_kind, year, number) VALUES ('offer', 2026, 421), ('offer', 2026, 419);");

        await using (var ctx = CreateContext(ConnectionString()!))
        {
            var store = new DocumentSequenceStore(ctx);
            Assert.Equal(419, await store.PeekAsync(DocumentKind.Offer, 2026));
            Assert.Equal(419, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
            // Runtime guard must skip stale occupied 421 and advance past existing 425.
            Assert.Equal(426, await store.PeekAsync(DocumentKind.Offer, 2026));
        }

        // Re-insert stale 421 and a genuinely free 418 to verify SyncAsync prunes only occupied rows.
        await setup.Database.ExecuteSqlRawAsync(
            "INSERT INTO released_sequence_numbers (document_kind, year, number) VALUES ('offer', 2026, 421), ('offer', 2026, 418) ON CONFLICT DO NOTHING;");

        await using (var ctx = CreateContext(ConnectionString()!))
        {
            var store = new DocumentSequenceStore(ctx);
            await store.SyncAsync();

            var zeroYearCount = await ctx.Offers.CountAsync(o => o.SequenceYear == 0);
            Assert.Equal(0, zeroYearCount);

            var counter = await ctx.DocumentSequences.SingleAsync(x => x.DocumentKind == DocumentKind.Offer && x.Year == 2026);
            Assert.True(counter.LastValue >= 425);

            var released = await ctx.Database.SqlQueryRaw<ReleasedRow>(
                "SELECT document_kind AS \"Kind\", year AS \"Year\", number AS \"Number\" FROM released_sequence_numbers WHERE document_kind = 'offer' AND year = 2026 ORDER BY number")
                .ToListAsync();
            Assert.DoesNotContain(released, r => r.Number == 421);
            Assert.Contains(released, r => r.Number == 418);

            // Consume genuinely free 418, then verify next allocation is 426.
            Assert.Equal(418, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
            Assert.Equal(426, await store.AllocateAsync(DocumentKind.Offer, 2026, null));
        }
    }

    private sealed class ReleasedRow
    {
        public string Kind { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Number { get; set; }
    }
}
