using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.infrastructure.Config;

/// <summary>Chat tables. Enum columns are stored as the lowercase strings the API exposes.</summary>
public static class ChatEnumConverters
{
    public static ValueConverter<TEnum, string> Lowercase<TEnum>() where TEnum : struct, Enum =>
        new(value => value.ToString().ToLowerInvariant(), value => Enum.Parse<TEnum>(value, true));
}

public class ChatConversationConfiguration : IEntityTypeConfiguration<ChatConversation>
{
    public void Configure(EntityTypeBuilder<ChatConversation> builder)
    {
        builder.ToTable("chat_conversations");
        builder.HasKey(conversation => conversation.Id);

        builder.Property(conversation => conversation.Type)
            .HasConversion(ChatEnumConverters.Lowercase<ChatConversationType>())
            .HasMaxLength(20)
            .IsRequired();
        builder.Property(conversation => conversation.DirectKey).IsRequired().HasMaxLength(100);
        builder.Property(conversation => conversation.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(conversation => conversation.DirectKey).IsUnique();
    }
}

public class ChatParticipantConfiguration : IEntityTypeConfiguration<ChatParticipant>
{
    public void Configure(EntityTypeBuilder<ChatParticipant> builder)
    {
        builder.ToTable("chat_participants");
        builder.HasKey(participant => new { participant.ConversationId, participant.UserId });

        builder.HasOne<ChatConversation>()
            .WithMany()
            .HasForeignKey(participant => participant.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(participant => participant.UserId);
    }
}

public class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
    public void Configure(EntityTypeBuilder<ChatMessage> builder)
    {
        builder.ToTable("chat_messages");
        builder.HasKey(message => message.Id);

        builder.Property(message => message.Kind)
            .HasConversion(ChatEnumConverters.Lowercase<ChatMessageKind>())
            .HasMaxLength(20)
            .IsRequired();
        builder.Property(message => message.Body).HasMaxLength(4000);
        builder.Property(message => message.CreatedAt).HasDefaultValueSql("now()");

        builder.HasOne<ChatConversation>()
            .WithMany()
            .HasForeignKey(message => message.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ChatAttachment>()
            .WithMany()
            .HasForeignKey(message => message.AttachmentId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(message => new { message.ConversationId, message.Seq }).IsUnique();
        builder.HasIndex(message => new { message.SenderId, message.ClientMessageId }).IsUnique();
    }
}

public class ChatAttachmentConfiguration : IEntityTypeConfiguration<ChatAttachment>
{
    public void Configure(EntityTypeBuilder<ChatAttachment> builder)
    {
        builder.ToTable("chat_attachments");
        builder.HasKey(attachment => attachment.Id);

        builder.Property(attachment => attachment.FileName).IsRequired().HasMaxLength(255);
        builder.Property(attachment => attachment.ContentType).IsRequired().HasMaxLength(150);
        builder.Property(attachment => attachment.StorageKey).IsRequired().HasMaxLength(300);
        builder.Property(attachment => attachment.Kind)
            .HasConversion(ChatEnumConverters.Lowercase<ChatAttachmentKind>())
            .HasMaxLength(20);
        builder.Property(attachment => attachment.Status)
            .HasConversion(ChatEnumConverters.Lowercase<ChatAttachmentStatus>())
            .HasMaxLength(20);
        builder.Property(attachment => attachment.Scope)
            .HasConversion(ChatEnumConverters.Lowercase<ChatAttachmentScope>())
            .HasMaxLength(20);
        builder.Property(attachment => attachment.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(attachment => attachment.CreatedAt)
            .HasDatabaseName("ix_chat_attachments_created_at_live")
            .HasFilter("purged_at IS NULL");
    }
}

public class ChatPurgeJobConfiguration : IEntityTypeConfiguration<ChatPurgeJob>
{
    public void Configure(EntityTypeBuilder<ChatPurgeJob> builder)
    {
        builder.ToTable("chat_purge_jobs");
        builder.HasKey(job => job.Id);

        builder.Property(job => job.Criteria).IsRequired().HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(job => job.Status)
            .HasConversion(ChatEnumConverters.Lowercase<ChatPurgeStatus>())
            .HasMaxLength(20)
            .IsRequired();
        builder.Property(job => job.Error).HasMaxLength(2000);
        builder.Property(job => job.CreatedAt).HasDefaultValueSql("now()");
    }
}

public class AnnouncementConfiguration : IEntityTypeConfiguration<Announcement>
{
    public void Configure(EntityTypeBuilder<Announcement> builder)
    {
        builder.ToTable("announcements");
        builder.HasKey(announcement => announcement.Id);

        builder.Property(announcement => announcement.Body).IsRequired().HasMaxLength(4000);
        builder.Property(announcement => announcement.CreatedAt).HasDefaultValueSql("now()");

        builder.HasOne<ChatAttachment>()
            .WithMany()
            .HasForeignKey(announcement => announcement.AttachmentId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

public class ChatMessageOfferConfiguration : IEntityTypeConfiguration<ChatMessageOffer>
{
    public void Configure(EntityTypeBuilder<ChatMessageOffer> builder)
    {
        builder.ToTable("chat_message_offers");
        builder.HasKey(link => new { link.MessageId, link.OfferId });

        builder.HasOne<ChatMessage>()
            .WithMany()
            .HasForeignKey(link => link.MessageId)
            .OnDelete(DeleteBehavior.Cascade);

        // The offer side has no foreign key on purpose: deleting an offer must not fail because
        // a chat message mentioned it, and the bubble then shows the missing offer gracefully.
        builder.HasIndex(link => link.OfferId);
    }
}

public class AnnouncementReceiptConfiguration : IEntityTypeConfiguration<AnnouncementReceipt>{
    public void Configure(EntityTypeBuilder<AnnouncementReceipt> builder)
    {
        builder.ToTable("announcement_receipts");
        builder.HasKey(receipt => new { receipt.AnnouncementId, receipt.UserId });

        builder.HasOne<Announcement>()
            .WithMany()
            .HasForeignKey(receipt => receipt.AnnouncementId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(receipt => new { receipt.UserId, receipt.ReadAt });
    }
}
