using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.infrastructure.Config;

public class BackgroundJobConfiguration : IEntityTypeConfiguration<BackgroundJob>
{
    public void Configure(EntityTypeBuilder<BackgroundJob> builder)
    {
        builder.HasKey(job => job.Id);
        builder.ToTable("background_jobs");

        builder.Property(job => job.Type).IsRequired().HasMaxLength(80);
        builder.Property(job => job.Status).IsRequired().HasMaxLength(20);
        builder.Property(job => job.Payload)
            .IsRequired()
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");
        builder.Property(job => job.Result).HasColumnType("jsonb");
        builder.Property(job => job.Checkpoint).HasColumnType("jsonb");
        builder.Property(job => job.ProgressMessage).HasMaxLength(250);
        builder.Property(job => job.IdempotencyKey).HasMaxLength(200);
        builder.Property(job => job.LockedBy).HasMaxLength(100);
        builder.Property(job => job.ErrorCode).HasMaxLength(60);
        builder.Property(job => job.ErrorMessage).HasMaxLength(500);

        builder.HasOne(job => job.CreatedByUser)
            .WithMany()
            .HasForeignKey(job => job.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(job => new { job.Status, job.NextAttemptAt })
            .HasDatabaseName("ix_background_jobs_claim");
        builder.HasIndex(job => new { job.CreatedByUserId, job.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_background_jobs_owner");
        builder.HasIndex(job => new { job.Status, job.LeaseExpiresAt })
            .HasFilter($"status = '{JobStatuses.Running}'")
            .HasDatabaseName("ix_background_jobs_leases");
        builder.HasIndex(job => new { job.CreatedByUserId, job.Type, job.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_background_jobs_idempotency");

        builder.ToTable(table => table.HasCheckConstraint(
            "ck_background_jobs_status",
            $"status IN ('{string.Join("','", JobStatuses.All)}')"));
        builder.ToTable(table => table.HasCheckConstraint(
            "ck_background_jobs_attempt", "attempt >= 0"));
        builder.ToTable(table => table.HasCheckConstraint(
            "ck_background_jobs_progress", "progress_percent BETWEEN 0 AND 100"));
    }
}
