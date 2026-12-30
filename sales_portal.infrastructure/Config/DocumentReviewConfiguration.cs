using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using sales_portal.domain.Models;

namespace sales_portal.infrastructure.Config;

public class DocumentReviewConfiguration : IEntityTypeConfiguration<DocumentReview>
{
    public void Configure(EntityTypeBuilder<DocumentReview> builder)
    {
        builder.ToTable("document_reviews", t =>
        {
            t.HasCheckConstraint("ck_document_reviews_document_type", "document_type IN ('offer','purchase_order')");
            t.HasCheckConstraint(
                "ck_document_reviews_action",
                "action IN ('submitted','withdrawn','approved','changes_requested','revoked','invalidated')");
        });

        builder.HasKey(r => r.Id);

        builder.Property(r => r.DocumentType)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(r => r.Action)
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(r => r.ActorName)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(r => r.Note)
            .HasMaxLength(1000);

        builder.Property(r => r.ContentRevision)
            .IsRequired();

        builder.HasOne(r => r.ActorUser)
            .WithMany()
            .HasForeignKey(r => r.ActorUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(r => new { r.DocumentType, r.RootId, r.CreatedAt });
    }
}
