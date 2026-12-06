namespace sales_portal.domain.Models
{
    /// <summary>
    /// An offer mentioned by a chat message. Several offers can be mentioned by one message, and
    /// the body stays plain text: the links are stored here, never parsed out of the text.
    /// </summary>
    public class ChatMessageOffer
    {
        public Guid MessageId { get; set; }
        public Guid OfferId { get; set; }
    }
}
