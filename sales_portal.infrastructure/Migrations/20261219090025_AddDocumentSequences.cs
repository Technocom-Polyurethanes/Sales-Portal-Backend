using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace sales_portal.infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentSequences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Match existing trigger migration: fail fast on lock waits.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");

            migrationBuilder.AddColumn<int>(
                name: "sequence_year",
                table: "offers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql(
                "UPDATE offers SET sequence_year = EXTRACT(YEAR FROM issue_date)::int WHERE sequence_year = 0;");

            migrationBuilder.CreateTable(
                name: "document_sequences",
                columns: table => new
                {
                    document_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    last_value = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_sequences", x => new { x.document_kind, x.year });
                    table.CheckConstraint("ck_document_sequences_document_kind", "document_kind IN ('offer','purchase_order')");
                    table.CheckConstraint("ck_document_sequences_last_value_non_negative", "last_value >= 0");
                });

            // Not an EF entity (no model type); raw SQL avoids snapshot drift.
            migrationBuilder.Sql(@"
CREATE TABLE released_sequence_numbers (
  document_kind text NOT NULL CHECK (document_kind IN ('offer','purchase_order')),
  year          int  NOT NULL,
  number        int  NOT NULL CHECK (number > 0),
  PRIMARY KEY (document_kind, year, number)
);");

            migrationBuilder.CreateIndex(
                name: "ix_offers_sequence_year_serial_number",
                table: "offers",
                columns: new[] { "sequence_year", "serial_number" });

            // Seed offers only. Safe to run again (e.g. after rollback/redeploy).
            migrationBuilder.Sql(@"
INSERT INTO document_sequences (document_kind, year, last_value)
SELECT 'offer', EXTRACT(YEAR FROM issue_date)::int,
       MAX(GREATEST(serial_number,
           COALESCE((substring(reference from '^(?:[Ll]oc|[Ii]nt)/([0-9]{1,9})(?:-[0-9]{4})?/'))::int,
                    (substring(reference from '^([0-9]{1,9})/'))::int, 0)))
FROM offers GROUP BY 2
ON CONFLICT (document_kind, year) DO UPDATE
  SET last_value = GREATEST(document_sequences.last_value, EXCLUDED.last_value);");

            // Release on delete. Handles both tables now; purchase_orders trigger is added by AddPurchaseOrders.
            // A number is released only when the whole chain is gone.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION release_document_number()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
  IF TG_TABLE_NAME = 'offers' THEN
    IF OLD.reference ~ ('^(Loc|Int)/0*' || OLD.serial_number || '-' || OLD.sequence_year || '/')
       AND NOT EXISTS (SELECT 1 FROM offers
                       WHERE sequence_year = OLD.sequence_year AND serial_number = OLD.serial_number) THEN
      INSERT INTO released_sequence_numbers (document_kind, year, number)
      VALUES ('offer', OLD.sequence_year, OLD.serial_number) ON CONFLICT DO NOTHING;
    END IF;
  ELSIF TG_TABLE_NAME = 'purchase_orders' THEN
    IF OLD.reference ~ ('^(PO-Loc|PO-Int)/0*' || OLD.serial_number || '-' || OLD.sequence_year || '/')
       AND NOT EXISTS (SELECT 1 FROM purchase_orders
                       WHERE sequence_year = OLD.sequence_year AND serial_number = OLD.serial_number) THEN
      INSERT INTO released_sequence_numbers (document_kind, year, number)
      VALUES ('purchase_order', OLD.sequence_year, OLD.serial_number) ON CONFLICT DO NOTHING;
    END IF;
  END IF;
  RETURN NULL;
END $$;");

            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_release_number ON offers;
CREATE TRIGGER trg_release_number
AFTER DELETE ON offers
FOR EACH ROW
EXECUTE FUNCTION release_document_number();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");

            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_release_number ON offers;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS release_document_number();");

            migrationBuilder.Sql("DROP TABLE IF EXISTS released_sequence_numbers;");
            migrationBuilder.DropTable(name: "document_sequences");

            migrationBuilder.DropIndex(
                name: "ix_offers_sequence_year_serial_number",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "sequence_year",
                table: "offers");
        }
    }
}
