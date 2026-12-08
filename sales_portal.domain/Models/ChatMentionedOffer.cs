namespace sales_portal.domain.Models
{
    /// <summary>
    /// An offer mentioned by a message, joined with what a chat chip shows. It lives in the
    /// domain because the store returns it; the API maps it to its own DTO.
    /// </summary>
    public class ChatMentionedOffer
    {
        public Guid MessageId { get; set; }
        public Guid OfferId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
    }
}
