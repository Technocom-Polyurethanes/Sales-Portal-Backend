using Microsoft.EntityFrameworkCore;
using Npgsql;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Contexts;

public class DocumentSequenceStore : IDocumentSequenceStore, IDocumentSequenceReleaser
{
    private readonly AppDbContext _db;

    public DocumentSequenceStore(AppDbContext db)
    {
        _db = db;
    }

    public async Task<int> AllocateAsync(DocumentKind kind, int year, int? floor, CancellationToken cancellationToken = default)
    {
        var kindValue = ToDbValue(kind);

        // Only the first document of a fresh install may start above 1.
        if (floor.HasValue && floor.Value > 1)
        {
            var hasCounter = await HasCounterAsync(kind, cancellationToken);
            var hasDocument = kind == DocumentKind.Offer
                ? await _db.Offers.AsNoTracking().AnyAsync(cancellationToken)
                : false; // purchase_orders table is added by P2-BE-01; no PO documents can exist yet.

            if (!hasDocument && !hasCounter)
            {
                // Seed the counter at floor-1 so the normal allocation below returns floor.
                await _db.Database.ExecuteSqlRawAsync(
                    @"INSERT INTO document_sequences (document_kind, year, last_value)
                      VALUES (@kind, @year, @seed)
                      ON CONFLICT (document_kind, year) DO NOTHING;",
                    new object[]
                    {
                        new NpgsqlParameter("kind", kindValue),
                        new NpgsqlParameter("year", year),
                        new NpgsqlParameter("seed", floor.Value - 1)
                    },
                    cancellationToken);
            }
        }

        // Materialise with ToListAsync (do not compose over INSERT ... RETURNING).
        var rows = await _db.Database.SqlQueryRaw<int>(
            @"WITH freed AS (
                DELETE FROM released_sequence_numbers WHERE (document_kind, year, number) = (
                    SELECT document_kind, year, number FROM released_sequence_numbers
                    WHERE document_kind = @kind AND year = @year
                    ORDER BY number LIMIT 1 FOR UPDATE SKIP LOCKED)
                RETURNING number
            ), next AS (
                INSERT INTO document_sequences (document_kind, year, last_value)
                SELECT @kind, @year, 1 WHERE NOT EXISTS (SELECT 1 FROM freed)
                ON CONFLICT (document_kind, year) DO UPDATE SET last_value = document_sequences.last_value + 1
                RETURNING last_value
            )
            SELECT number AS ""Value"" FROM freed
            UNION ALL
            SELECT last_value AS ""Value"" FROM next",
            new NpgsqlParameter("kind", kindValue),
            new NpgsqlParameter("year", year))
            .ToListAsync(cancellationToken);

        return rows.Single();
    }

    public async Task<int> PeekAsync(DocumentKind kind, int year, CancellationToken cancellationToken = default)
    {
        var kindValue = ToDbValue(kind);
        var rows = await _db.Database.SqlQueryRaw<int>(
            @"SELECT COALESCE((
                SELECT MIN(number) FROM released_sequence_numbers
                WHERE document_kind = @kind AND year = @year
            ), (
                SELECT last_value + 1 FROM document_sequences
                WHERE document_kind = @kind AND year = @year
            ), 1) AS ""Value""",
            new NpgsqlParameter("kind", kindValue),
            new NpgsqlParameter("year", year))
            .ToListAsync(cancellationToken);

        return rows.Single();
    }

    public async Task<bool> HasCounterAsync(DocumentKind kind, CancellationToken cancellationToken = default)
    {
        var kindValue = ToDbValue(kind);
        var rows = await _db.Database.SqlQueryRaw<int>(
            @"SELECT CASE WHEN EXISTS (
                  SELECT 1 FROM document_sequences WHERE document_kind = @kind
              ) OR EXISTS (
                  SELECT 1 FROM released_sequence_numbers WHERE document_kind = @kind
              ) THEN 1 ELSE 0 END AS ""Value""",
            new NpgsqlParameter("kind", kindValue))
            .ToListAsync(cancellationToken);

        return rows.Single() == 1;
    }

    public async Task ReleaseAsync(DocumentKind kind, int year, int number, CancellationToken cancellationToken = default)
    {
        await _db.Database.ExecuteSqlRawAsync(
            @"INSERT INTO released_sequence_numbers (document_kind, year, number)
              VALUES (@kind, @year, @number) ON CONFLICT DO NOTHING;",
            new object[]
            {
                new NpgsqlParameter("kind", ToDbValue(kind)),
                new NpgsqlParameter("year", year),
                new NpgsqlParameter("number", number)
            },
            cancellationToken);
    }

    internal static string ToDbValue(DocumentKind kind) => kind switch
    {
        DocumentKind.Offer => "offer",
        DocumentKind.PurchaseOrder => "purchase_order",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown document kind.")
    };
}
