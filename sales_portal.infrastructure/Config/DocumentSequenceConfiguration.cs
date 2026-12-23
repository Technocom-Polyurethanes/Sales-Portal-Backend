using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.infrastructure.Config;

public class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> builder)
    {
        builder.ToTable("document_sequences");
        builder.HasKey(x => new { x.DocumentKind, x.Year });

        var kindConverter = new ValueConverter<DocumentKind, string>(
            v => v == DocumentKind.Offer ? "offer" : "purchase_order",
            v => v == "purchase_order" ? DocumentKind.PurchaseOrder : DocumentKind.Offer);

        builder.Property(x => x.DocumentKind)
            .HasConversion(kindConverter)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Year).IsRequired();
        builder.Property(x => x.LastValue).IsRequired();
    }
}
