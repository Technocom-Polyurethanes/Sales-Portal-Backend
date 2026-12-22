namespace sales_portal.core.DTOs;

/// <summary>
/// Suggestion for the next offer reference: the next sequence in the requested year and the reference
/// built from it. <see cref="IsFirstOffer"/> is true while no offer of this kind exists yet, which is
/// the only time the user may choose the starting number.
/// </summary>
public class OfferNextSequenceDto
{
    public int SuggestedSequence { get; set; }
    public string SuggestedReference { get; set; } = string.Empty;
    public bool IsFirstOffer { get; set; }
    /// <summary>Shared alias for <see cref="IsFirstOffer"/>, matching the PO next-sequence contract.</summary>
    public bool IsFirstDocument { get; set; }
}
