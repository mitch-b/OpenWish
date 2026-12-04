namespace OpenWish.Shared.RequestModels;

public class AvoidPastPairingsRequest
{
    /// <summary>The past exchange whose matches to avoid, or null to allow repeats.</summary>
    public string? PreviousEventPublicId { get; set; }
}