using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.infrastructure.Config;

public class OfferConfiguration : IEntityTypeConfiguration<Offer>
{
    public void Configure(EntityTypeBuilder<Offer> builder)
    {
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Reference)
            .IsRequired()
            .HasMaxLength(100);

        // Stored as "Loc" / "Int", the same values the API uses.
        builder.Property(o => o.OfferType)
            .HasConversion<string>()
            .HasMaxLength(3)
            .IsRequired();

        // Stored as "Batches" / "Text", the same values the API uses.
        builder.Property(o => o.DeliveryMode)
            .HasConversion<string>()
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(o => o.DeliveryText).HasMaxLength(OfferTextLimits.DeliveryText);
        builder.Property(o => o.DeliveryPlace).HasMaxLength(OfferTextLimits.DeliveryPlace);
        builder.Property(o => o.PaymentTermsText).HasMaxLength(OfferTextLimits.PaymentTermsText);

        builder.Property(o => o.SequenceYear).HasDefaultValue(0);

        // The reference may change between versions, so a version is identified by its chain.
        builder.HasIndex(o => new { o.RootOfferId, o.Version })
            .IsUnique();
        builder.HasIndex(o => new { o.SequenceYear, o.SerialNumber });

        builder.HasIndex(o => o.Reference);

        builder.Property(o => o.IdempotencyKey).HasMaxLength(200);
        builder.HasIndex(o => o.IdempotencyKey)
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_offers_idempotency");

        // Columns the offer list filters and sorts by.
        builder.HasIndex(o => o.Status);
        builder.HasIndex(o => new { o.ReviewStatus, o.SubmittedForReviewAt });
        builder.HasIndex(o => o.UpdatedAt);
        builder.HasIndex(o => o.CreatedAt);
        builder.HasIndex(o => o.IssueDate);
        builder.HasIndex(o => o.SerialNumber);

        builder.Property(o => o.ReviewStatus)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(ReviewStatus.NotSubmitted)
            .IsRequired();

        builder.Property(o => o.ContentRevision)
            .HasDefaultValue(1)
            .IsRequired();

        builder.Property(o => o.SubmittedByName).HasMaxLength(150);
        builder.Property(o => o.ReviewedByName).HasMaxLength(150);
        builder.Property(o => o.ReviewNotes).HasMaxLength(1000);
        builder.Property(o => o.ReleaseReason).HasMaxLength(500);

        // Use PostgreSQL's system column as the concurrency token.
        builder.Property<uint>("xmin")
            .IsRowVersion();

        // Map SnapshotJson column as PostgreSQL jsonb type
        builder.Property(o => o.SnapshotJson)
            .HasColumnType("jsonb")
            .IsRequired();

        // Per-offer bank selection. Deliberately no foreign key: accounts may be deleted later.
        builder.Property(o => o.BankAccountIds)
            .HasColumnType("uuid[]")
            .HasColumnName("bank_account_ids");

        // High precision decimal formatting for currency and tax fields
        builder.Property(o => o.Subtotal).HasColumnType("decimal(18,2)");
        builder.Property(o => o.OrderDiscount).HasColumnType("decimal(18,2)");
        builder.Property(o => o.OrderDiscountPercent).HasColumnType("decimal(5,2)");
        builder.Property(o => o.TaxPercent).HasColumnType("decimal(5,2)");
        builder.Property(o => o.TaxAmount).HasColumnType("decimal(18,2)");
        builder.Property(o => o.OtherTaxPercent).HasColumnType("decimal(5,2)");
        builder.Property(o => o.OtherTaxAmount).HasColumnType("decimal(18,2)");
        builder.Property(o => o.Total).HasColumnType("decimal(18,2)");

        // Relationships
        builder.HasOne(o => o.Customer)
            .WithMany(c => c.Offers)
            .HasForeignKey(o => o.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.CreatedBy)
            .WithMany(u => u.Offers)
            .HasForeignKey(o => o.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.UpdatedBy)
            .WithMany()
            .HasForeignKey(o => o.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.SubmittedBy)
            .WithMany()
            .HasForeignKey(o => o.SubmittedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(o => o.ReviewedBy)
            .WithMany()
            .HasForeignKey(o => o.ReviewedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(o => o.ReleasedBy)
            .WithMany()
            .HasForeignKey(o => o.ReleasedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(o => o.Lines)
            .WithOne(l => l.Offer)
            .HasForeignKey(l => l.OfferId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(o => o.DeliveryBatches)
            .WithOne(b => b.Offer)
            .HasForeignKey(b => b.OfferId)
            .OnDelete(DeleteBehavior.Cascade);

        // Add these lines inside Configure(EntityTypeBuilder<Offer> builder):
        builder.HasIndex(o => o.CustomerId);
        builder.HasIndex(o => o.CreatedByUserId);
        builder.HasIndex(o => o.UpdatedByUserId);
    }
}