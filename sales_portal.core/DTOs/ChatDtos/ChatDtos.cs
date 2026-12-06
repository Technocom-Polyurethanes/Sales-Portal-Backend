namespace sales_portal.core.DTOs;

/// <summary>A user in the "new chat" search. Nothing beyond what the chat needs is exposed.</summary>
public class ChatUserSearchResultDto
{
    public Guid Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public bool Online { get; set; }
}

/// <summary>The other member of a conversation, as the chat lists show them.</summary>
public class ChatPeerDto
{
    public Guid Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
}

public class LastMessageDto
{
    public long Seq { get; set; }
    public string Kind { get; set; } = "text";
    public string Preview { get; set; } = string.Empty;
    public Guid SenderId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class ConversationSummaryDto
{
    public Guid Id { get; set; }
    public ChatPeerDto Peer { get; set; } = new();
    public long LastSeq { get; set; }
    public LastMessageDto? LastMessage { get; set; }
    public long UnreadCount { get; set; }
    public long MyReadSeq { get; set; }
    public long PeerDeliveredSeq { get; set; }
    public long PeerReadSeq { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }
}

public class ChatAttachmentDto
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Kind { get; set; } = "document";
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool HasThumbnail { get; set; }
    public bool Purged { get; set; }
}

/// <summary>An offer mentioned by a message: enough to show a chip and navigate to it.</summary>
public class ChatMessageOfferDto
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
}

public class MessageDto
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public long Seq { get; set; }
    public Guid SenderId { get; set; }
    public Guid ClientMessageId { get; set; }
    public string Kind { get; set; } = "text";
    public string? Body { get; set; }
    public ChatAttachmentDto? Attachment { get; set; }
    public List<ChatMessageOfferDto> Offers { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public class MessagesPageDto
{
    public List<MessageDto> Items { get; set; } = new();
    public bool HasMore { get; set; }
}

public class SendMessageRequestDto
{
    public Guid? ConversationId { get; set; }
    public Guid? RecipientUserId { get; set; }
    public Guid ClientMessageId { get; set; }
    public string Kind { get; set; } = "text";
    public string? Body { get; set; }
    public Guid? AttachmentId { get; set; }

    /// <summary>Offers mentioned by the message (at most five).</summary>
    public List<Guid>? OfferIds { get; set; }
}

public class SendMessageResponseDto
{
    public MessageDto Message { get; set; } = new();
    public ConversationSummaryDto Conversation { get; set; } = new();
}

public class ReceiptRequestDto
{
    public long Seq { get; set; }
}

public class PresenceDto
{
    public List<Guid> OnlineUserIds { get; set; } = new();
}
