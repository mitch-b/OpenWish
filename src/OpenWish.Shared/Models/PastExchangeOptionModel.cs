namespace OpenWish.Shared.Models;

/// <summary>A previous gift exchange the organizer ran whose matches a new draw can avoid.</summary>
public class PastExchangeOptionModel
{
    public string PublicId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset Date { get; set; }
}