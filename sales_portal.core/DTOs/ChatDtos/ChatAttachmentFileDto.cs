namespace sales_portal.core.DTOs;

/// <summary>An authorised attachment stream, ready to be returned by the controller.</summary>
public class ChatAttachmentFileDto
{
    public Stream Content { get; set; } = Stream.Null;
    public string ContentType { get; set; } = "application/octet-stream";
    public string FileName { get; set; } = "file";

    /// <summary>Images open in place; documents download.</summary>
    public bool Inline { get; set; }
}
