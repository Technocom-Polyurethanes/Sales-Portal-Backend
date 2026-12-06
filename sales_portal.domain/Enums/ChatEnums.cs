namespace sales_portal.domain.Enums
{
    public enum ChatConversationType
    {
        Direct
    }

    public enum ChatMessageKind
    {
        Text,
        Image,
        Document
    }

    public enum ChatAttachmentKind
    {
        Image,
        Document
    }

    public enum ChatAttachmentStatus
    {
        Pending,
        Attached
    }

    public enum ChatAttachmentScope
    {
        Chat,
        Announcement
    }

    public enum ChatPurgeStatus
    {
        Queued,
        Running,
        Completed,
        Failed
    }
}
