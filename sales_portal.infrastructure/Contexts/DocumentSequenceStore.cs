using Microsoft.EntityFrameworkCore;
using Npgsql;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Contexts;

public class DocumentSequenceStore : IDocumentSequenceStore, IDocumentSequenceReleaser
{
    private const string StdSerialPattern = "^(?:[Ll][Oo][Cc]|[Ii][Nn][Tt])/([0-9]{1,9})(?:-[0-9]{4})?/";
    private const string LegacySerialPattern = "^([0-9]{1,9})/";
    private const string StdYearPattern = "^(?:[Ll][Oo][Cc]|[Ii][Nn][Tt])/[0-9]{1,9}-([0-9]{4})/";
    private const string LegacyYearPattern = "^[0-9]{1,9}/([0-9]{4})(?:/|$)";

    private const string OfferEffectiveYearSql =
        "(CASE WHEN o.sequence_year > 0 THEN o.sequence_year ELSE EXTRACT(YEAR FROM o.issue_date)::int END)";

    private const string OfferEffectiveSerialSql =
        @"GREATEST(o.serial_number,
                   COALESCE((substring(btrim(o.reference) from @stdSerialPattern))::int,
                            (substring(btrim(o.reference) from @legacySerialPattern))::int, 0), 0)";

    private const string SeedFloorSql =
        @"INSERT INTO document_sequences (document_kind, year, last_value)
          VALUES (@kind, @year, @seed)
          ON CONFLICT (document_kind, year) DO NOTHING;";

    private const string PruneReleasedOffersSql =
        $@"DELETE FROM released_sequence_numbers r
           WHERE r.document_kind = @kind AND r.year = @year
             AND EXISTS (
                 SELECT 1 FROM offers o
                 WHERE {OfferEffectiveYearSql} = r.year
                   AND {OfferEffectiveSerialSql} = r.number
             );";

    private const string AllocateOfferSql =
        $@"WITH freed AS (
            DELETE FROM released_sequence_numbers WHERE (document_kind, year, number) = (
                SELECT r.document_kind, r.year, r.number FROM released_sequence_numbers r
                WHERE r.document_kind = @kind AND r.year = @year
                  AND NOT EXISTS (
                      SELECT 1 FROM offers o
                      WHERE {OfferEffectiveYearSql} = r.year
                        AND {OfferEffectiveSerialSql} = r.number
                  )
                ORDER BY r.number LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING number
        ), existing_max AS (
            SELECT COALESCE(MAX({OfferEffectiveSerialSql}), 0) AS max_val
            FROM offers o
            WHERE {OfferEffectiveYearSql} = @year
        ), next AS (
            INSERT INTO document_sequences (document_kind, year, last_value)
            SELECT @kind, @year, (SELECT max_val FROM existing_max) + 1
            WHERE NOT EXISTS (SELECT 1 FROM freed)
            ON CONFLICT (document_kind, year) DO UPDATE
              SET last_value = GREATEST(document_sequences.last_value, (SELECT max_val FROM existing_max)) + 1
            RETURNING last_value
        )
        SELECT number AS ""Value"" FROM freed
        UNION ALL
        SELECT last_value AS ""Value"" FROM next";

    private const string AllocateGenericSql =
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
        SELECT last_value AS ""Value"" FROM next";

    private const string PeekOfferSql =
        $@"SELECT COALESCE((
            SELECT MIN(r.number) FROM released_sequence_numbers r
            WHERE r.document_kind = @kind AND r.year = @year
              AND NOT EXISTS (
                  SELECT 1 FROM offers o
                  WHERE {OfferEffectiveYearSql} = r.year
                    AND {OfferEffectiveSerialSql} = r.number
              )
        ), GREATEST(
            COALESCE((
                SELECT last_value FROM document_sequences
                WHERE document_kind = @kind AND year = @year
            ), 0),
            COALESCE((
                SELECT MAX({OfferEffectiveSerialSql})
                FROM offers o
                WHERE {OfferEffectiveYearSql} = @year
            ), 0)
        ) + 1) AS ""Value""";

    private const string PeekGenericSql =
        @"SELECT COALESCE((
            SELECT MIN(number) FROM released_sequence_numbers
            WHERE document_kind = @kind AND year = @year
        ), (
            SELECT last_value + 1 FROM document_sequences
            WHERE document_kind = @kind AND year = @year
        ), 1) AS ""Value""";

    private const string SyncSchemaReadySql =
        @"SELECT CASE WHEN to_regclass('document_sequences') IS NOT NULL
                       AND to_regclass('released_sequence_numbers') IS NOT NULL
                       AND EXISTS (
                           SELECT 1 FROM information_schema.columns
                           WHERE table_schema = current_schema()
                             AND table_name = 'offers'
                             AND column_name = 'sequence_year'
                       )
                      THEN 1 ELSE 0 END AS ""Value""";

    private const string SyncBackfillSequenceYearSql =
        @"UPDATE offers
          SET sequence_year = COALESCE(
                CASE
                  WHEN substring(btrim(reference) from @stdYearPattern) IS NOT NULL
                       AND (substring(btrim(reference) from @stdYearPattern))::int BETWEEN 1900 AND 9999
                  THEN (substring(btrim(reference) from @stdYearPattern))::int
                END,
                CASE
                  WHEN substring(btrim(reference) from @legacyYearPattern) IS NOT NULL
                       AND (substring(btrim(reference) from @legacyYearPattern))::int BETWEEN 1900 AND 9999
                  THEN (substring(btrim(reference) from @legacyYearPattern))::int
                END,
                EXTRACT(YEAR FROM issue_date)::int)
          WHERE sequence_year = 0;";

    private const string SyncAdvanceOfferCounterSql =
        $@"INSERT INTO document_sequences (document_kind, year, last_value)
           SELECT 'offer',
                  {OfferEffectiveYearSql},
                  MAX({OfferEffectiveSerialSql})
           FROM offers o
           GROUP BY 2
           ON CONFLICT (document_kind, year) DO UPDATE
             SET last_value = GREATEST(document_sequences.last_value, EXCLUDED.last_value);";

    private const string SyncPruneReleasedOffersSql =
        $@"DELETE FROM released_sequence_numbers r
           WHERE r.document_kind = 'offer'
             AND EXISTS (
                 SELECT 1 FROM offers o
                 WHERE {OfferEffectiveYearSql} = r.year
                   AND {OfferEffectiveSerialSql} = r.number
             );";

    private const string HasCounterSql =
        @"SELECT CASE WHEN EXISTS (
              SELECT 1 FROM document_sequences WHERE document_kind = @kind
          ) OR EXISTS (
              SELECT 1 FROM released_sequence_numbers WHERE document_kind = @kind
          ) THEN 1 ELSE 0 END AS ""Value""";

    private const string ReleaseSql =
        @"INSERT INTO released_sequence_numbers (document_kind, year, number)
          VALUES (@kind, @year, @number) ON CONFLICT DO NOTHING;";

    public static IReadOnlyList<string> AllRawSqlTemplates { get; } =
    [
        SeedFloorSql,
        PruneReleasedOffersSql,
        AllocateOfferSql,
        AllocateGenericSql,
        PeekOfferSql,
        PeekGenericSql,
        SyncSchemaReadySql,
        SyncBackfillSequenceYearSql,
        SyncAdvanceOfferCounterSql,
        SyncPruneReleasedOffersSql,
        HasCounterSql,
        ReleaseSql
    ];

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
                    SeedFloorSql,
                    new object[]
                    {
                        new NpgsqlParameter("kind", kindValue),
                        new NpgsqlParameter("year", year),
                        new NpgsqlParameter("seed", floor.Value - 1)
                    },
                    cancellationToken);
            }
        }

        if (kind == DocumentKind.Offer)
        {
            // Prune stale released numbers that are already occupied in offers.
            await _db.Database.ExecuteSqlRawAsync(
                PruneReleasedOffersSql,
                new object[]
                {
                    new NpgsqlParameter("kind", kindValue),
                    new NpgsqlParameter("year", year),
                    new NpgsqlParameter("stdSerialPattern", StdSerialPattern),
                    new NpgsqlParameter("legacySerialPattern", LegacySerialPattern)
                },
                cancellationToken);

            // Materialise with ToListAsync (do not compose over INSERT ... RETURNING).
            var offerRows = await _db.Database.SqlQueryRaw<int>(
                AllocateOfferSql,
                new NpgsqlParameter("kind", kindValue),
                new NpgsqlParameter("year", year),
                new NpgsqlParameter("stdSerialPattern", StdSerialPattern),
                new NpgsqlParameter("legacySerialPattern", LegacySerialPattern))
                .ToListAsync(cancellationToken);

            return offerRows.Single();
        }

        // Materialise with ToListAsync (do not compose over INSERT ... RETURNING).
        var rows = await _db.Database.SqlQueryRaw<int>(
            AllocateGenericSql,
            new NpgsqlParameter("kind", kindValue),
            new NpgsqlParameter("year", year))
            .ToListAsync(cancellationToken);

        return rows.Single();
    }

    public async Task<int> PeekAsync(DocumentKind kind, int year, CancellationToken cancellationToken = default)
    {
        var kindValue = ToDbValue(kind);

        if (kind == DocumentKind.Offer)
        {
            var offerRows = await _db.Database.SqlQueryRaw<int>(
                PeekOfferSql,
                new NpgsqlParameter("kind", kindValue),
                new NpgsqlParameter("year", year),
                new NpgsqlParameter("stdSerialPattern", StdSerialPattern),
                new NpgsqlParameter("legacySerialPattern", LegacySerialPattern))
                .ToListAsync(cancellationToken);

            return offerRows.Single();
        }

        var rows = await _db.Database.SqlQueryRaw<int>(
            PeekGenericSql,
            new NpgsqlParameter("kind", kindValue),
            new NpgsqlParameter("year", year))
            .ToListAsync(cancellationToken);

        return rows.Single();
    }

    public async Task SyncAsync(CancellationToken cancellationToken = default)
    {
        if (!_db.Database.IsRelational())
            return;

        var ready = await _db.Database.SqlQueryRaw<int>(SyncSchemaReadySql)
            .ToListAsync(cancellationToken);

        if (ready.Single() != 1)
            return;

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);

        // 1. Backfill offers written with sequence_year = 0 (e.g. by older code or rollback/redeploy).
        await _db.Database.ExecuteSqlRawAsync(
            SyncBackfillSequenceYearSql,
            new object[]
            {
                new NpgsqlParameter("stdYearPattern", StdYearPattern),
                new NpgsqlParameter("legacyYearPattern", LegacyYearPattern)
            },
            cancellationToken);

        // 2. Advance offer counters without shrinking them or inserting rows when offers is empty.
        await _db.Database.ExecuteSqlRawAsync(
            SyncAdvanceOfferCounterSql,
            new object[]
            {
                new NpgsqlParameter("stdSerialPattern", StdSerialPattern),
                new NpgsqlParameter("legacySerialPattern", LegacySerialPattern)
            },
            cancellationToken);

        // 3. Remove stale released offer numbers that are currently occupied in offers.
        await _db.Database.ExecuteSqlRawAsync(
            SyncPruneReleasedOffersSql,
            new object[]
            {
                new NpgsqlParameter("stdSerialPattern", StdSerialPattern),
                new NpgsqlParameter("legacySerialPattern", LegacySerialPattern)
            },
            cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }

    public async Task<bool> HasCounterAsync(DocumentKind kind, CancellationToken cancellationToken = default)
    {
        var kindValue = ToDbValue(kind);
        var rows = await _db.Database.SqlQueryRaw<int>(
            HasCounterSql,
            new NpgsqlParameter("kind", kindValue))
            .ToListAsync(cancellationToken);

        return rows.Single() == 1;
    }

    public async Task ReleaseAsync(DocumentKind kind, int year, int number, CancellationToken cancellationToken = default)
    {
        await _db.Database.ExecuteSqlRawAsync(
            ReleaseSql,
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
