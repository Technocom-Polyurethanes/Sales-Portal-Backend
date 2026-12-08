namespace sales_portal.core.DTOs;

public class AnnouncementDto
{
    public Guid Id { get; set; }
    public ChatPeerDto Author { get; set; } = new();
    public string Body { get; set; } = string.Empty;
    public ChatAttachmentDto? Attachment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public class AnnouncementListDto
{
    public List<AnnouncementDto> Items { get; set; } = new();
    public long UnreadCount { get; set; }
}

public class AnnouncementReadRequestDto
{
    public DateTimeOffset? UpToCreatedAt { get; set; }
    public List<Guid>? Ids { get; set; }
}

public class CreateAnnouncementDto
{
    public string Body { get; set; } = string.Empty;
    public Guid? AttachmentId { get; set; }
}

public class AnnouncementReceiptUserDto
{
    public Guid Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public class AnnouncementReceiptsDto
{
    public int Total { get; set; }
    public int Delivered { get; set; }
    public int Read { get; set; }
    public List<AnnouncementReceiptUserDto> Users { get; set; } = new();
}
