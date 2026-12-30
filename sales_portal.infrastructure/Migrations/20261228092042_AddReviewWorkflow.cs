using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace sales_portal.infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");

            migrationBuilder.AddColumn<int>(
                name: "content_revision",
                table: "offers",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "release_reason",
                table: "offers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "released_at",
                table: "offers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "released_by_user_id",
                table: "offers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "review_notes",
                table: "offers",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "review_status",
                table: "offers",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "NotSubmitted");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviewed_at",
                table: "offers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reviewed_by_name",
                table: "offers",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reviewed_by_user_id",
                table: "offers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "submitted_by_name",
                table: "offers",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "submitted_by_user_id",
                table: "offers",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "submitted_for_review_at",
                table: "offers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    root_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    action = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    content_revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_reviews", x => x.id);
                    table.CheckConstraint("ck_document_reviews_action", "action IN ('submitted','withdrawn','approved','changes_requested','revoked','invalidated')");
                    table.CheckConstraint("ck_document_reviews_document_type", "document_type IN ('offer','purchase_order')");
                    table.ForeignKey(
                        name: "fk_document_reviews_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_offers_released_by_user_id",
                table: "offers",
                column: "released_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_offers_review_status_submitted_for_review_at",
                table: "offers",
                columns: new[] { "review_status", "submitted_for_review_at" });

            migrationBuilder.CreateIndex(
                name: "ix_offers_reviewed_by_user_id",
                table: "offers",
                column: "reviewed_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_offers_submitted_by_user_id",
                table: "offers",
                column: "submitted_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_reviews_actor_user_id",
                table: "document_reviews",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_reviews_document_type_root_id_created_at",
                table: "document_reviews",
                columns: new[] { "document_type", "root_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_offers_users_released_by_user_id",
                table: "offers",
                column: "released_by_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_offers_users_reviewed_by_user_id",
                table: "offers",
                column: "reviewed_by_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_offers_users_submitted_by_user_id",
                table: "offers",
                column: "submitted_by_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Backfill offers issued/accepted/rejected before review workflow as Exempt (OfferStatus.Draft == 0).
            migrationBuilder.Sql("UPDATE offers SET review_status = 'Exempt' WHERE status <> 0;");

            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_portal_changes_notify ON document_reviews;
CREATE TRIGGER trg_portal_changes_notify
AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON document_reviews
FOR EACH STATEMENT
EXECUTE FUNCTION portal_changes_notify();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s'; SET LOCAL statement_timeout = '30s';");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_portal_changes_notify ON document_reviews;");

            migrationBuilder.DropForeignKey(
                name: "fk_offers_users_released_by_user_id",
                table: "offers");

            migrationBuilder.DropForeignKey(
                name: "fk_offers_users_reviewed_by_user_id",
                table: "offers");

            migrationBuilder.DropForeignKey(
                name: "fk_offers_users_submitted_by_user_id",
                table: "offers");

            migrationBuilder.DropTable(
                name: "document_reviews");

            migrationBuilder.DropIndex(
                name: "ix_offers_released_by_user_id",
                table: "offers");

            migrationBuilder.DropIndex(
                name: "ix_offers_review_status_submitted_for_review_at",
                table: "offers");

            migrationBuilder.DropIndex(
                name: "ix_offers_reviewed_by_user_id",
                table: "offers");

            migrationBuilder.DropIndex(
                name: "ix_offers_submitted_by_user_id",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "content_revision",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "release_reason",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "released_at",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "released_by_user_id",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "review_notes",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "review_status",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "reviewed_at",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "reviewed_by_name",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "reviewed_by_user_id",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "submitted_by_name",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "submitted_by_user_id",
                table: "offers");

            migrationBuilder.DropColumn(
                name: "submitted_for_review_at",
                table: "offers");
        }
    }
}
