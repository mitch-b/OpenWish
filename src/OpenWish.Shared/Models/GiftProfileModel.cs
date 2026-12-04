using System.ComponentModel.DataAnnotations;
using OpenWish.Shared.Localization;

namespace OpenWish.Shared.Models;

/// <summary>Optional notes that help friends choose a gift. Shared with friends only.</summary>
public class GiftProfileModel
{
    public const int MaxLength = 300;

    [StringLength(MaxLength, ErrorMessageResourceType = typeof(ValidationText), ErrorMessageResourceName = nameof(ValidationText.Length))]
    [Display(Name = nameof(ValidationText.DisplaySizes), ResourceType = typeof(ValidationText))]
    public string? Sizes { get; set; }

    [StringLength(MaxLength, ErrorMessageResourceType = typeof(ValidationText), ErrorMessageResourceName = nameof(ValidationText.Length))]
    [Display(Name = nameof(ValidationText.DisplayFavorites), ResourceType = typeof(ValidationText))]
    public string? Favorites { get; set; }

    [StringLength(MaxLength, ErrorMessageResourceType = typeof(ValidationText), ErrorMessageResourceName = nameof(ValidationText.Length))]
    [Display(Name = nameof(ValidationText.DisplayAvoid), ResourceType = typeof(ValidationText))]
    public string? Avoid { get; set; }

    public bool HasContent =>
        !string.IsNullOrWhiteSpace(Sizes) || !string.IsNullOrWhiteSpace(Favorites) || !string.IsNullOrWhiteSpace(Avoid);
}