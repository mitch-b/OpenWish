using System.Globalization;
using OpenWish.Shared.Models;

namespace OpenWish.Shared.Products;

/// <summary>
/// A product someone sent to OpenWish from elsewhere: a phone's share sheet, the "Add to OpenWish"
/// bookmarklet, or a pasted link. Values arrive as untrusted query-string text and are cleaned here.
/// </summary>
public sealed record ProductCapture
{
    private const int MaxImageUrlLength = 2048;

    public Uri? Link { get; init; }
    public string? StoreName { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public decimal? Price { get; init; }
    public string? PriceCurrency { get; init; }
    public string? Image { get; init; }

    public bool HasLink => Link is not null;
    public bool IsEmpty => Link is null && Name is null;

    /// <summary>
    /// Reads share target or bookmarklet values. Shopping apps put links in any of url, text, or title,
    /// often with the product name around them, so each is checked.
    /// </summary>
    public static ProductCapture FromQuery(
        string? url,
        string? text = null,
        string? title = null,
        string? description = null,
        string? price = null,
        string? image = null,
        string? priceCurrency = null,
        string? defaultCurrency = null)
    {
        Uri? sharedUrl = null;
        string? titleHint = null;
        foreach (var candidate in new[] { url, text, title })
        {
            if (ProductLink.TryParse(candidate, out var parsed))
            {
                sharedUrl ??= parsed.Url;
                titleHint ??= parsed.TitleHint;
            }
        }

        var link = sharedUrl is null ? null : ProductLink.Clean(sharedUrl);
        var storeName = link is null ? null : ProductLink.GetStoreName(link);
        // Text shared with a link usually names the product, while a share's title is often just the app's name.
        var name = CleanName(titleHint, storeName) ?? CleanName(title, storeName) ?? CleanName(text, storeName);
        var cleanDescription = ProductLink.CleanDescription(description, name);
        var currency = Currencies.Normalize(priceCurrency);
        // Drop an amount whose stated currency is unknown rather than relabel it with the default.
        var currencyIsValid = currency is not null || string.IsNullOrWhiteSpace(priceCurrency);
        decimal? cleanPrice = currencyIsValid && ProductLink.TryParsePrice(price, out var parsedPrice, currency ?? defaultCurrency) ? parsedPrice : null;

        return new ProductCapture
        {
            Link = link,
            StoreName = storeName,
            Name = name,
            Description = cleanDescription,
            Price = cleanPrice,
            PriceCurrency = cleanPrice.HasValue ? currency : null,
            Image = CleanImage(image)
        };
    }

    /// <summary>Fills empty fields on a new item with the captured details.</summary>
    public void ApplyTo(WishlistItemModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Name) && Name is not null)
        {
            item.Name = Name;
        }

        if (string.IsNullOrWhiteSpace(item.Description) && Description is not null)
        {
            item.Description = Description;
        }

        if (!item.Price.HasValue && string.IsNullOrWhiteSpace(item.PriceCurrency) && Price.HasValue)
        {
            item.Price = Price;
            item.PriceCurrency = PriceCurrency;
        }

        if (string.IsNullOrWhiteSpace(item.Image) && Image is not null)
        {
            item.Image = Image;
        }

        if (string.IsNullOrWhiteSpace(item.Url) && Link is not null)
        {
            item.Url = Link.AbsoluteUri;
        }

        if (string.IsNullOrWhiteSpace(item.WhereToBuy) && StoreName is not null)
        {
            item.WhereToBuy = StoreName;
        }
    }

    /// <summary>Builds the query string that carries this capture to the add-item page.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>();
        addPart("url", Link?.AbsoluteUri);
        addPart("title", Name);
        addPart("description", Description);
        addPart("price", Price?.ToString("0.####", CultureInfo.InvariantCulture));
        addPart("currency", Price.HasValue ? PriceCurrency : null);
        addPart("image", Image);
        return parts.Count == 0 ? string.Empty : "?" + string.Join('&', parts);

        void addPart(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add($"{key}={Uri.EscapeDataString(value)}");
            }
        }
    }

    private static string? CleanName(string? value, string? storeName)
    {
        // A bare link such as etsy.com/listing/123/mug is still a link, not a product name.
        if (ProductLink.ContainsWebAddress(value) || ProductLink.TryParse(value, out _))
        {
            return null;
        }

        var name = ProductLink.CleanProductName(value, storeName);
        return name is null || ProductLink.IsStoreName(name, storeName) ? null : name;
    }

    private static string? CleanImage(string? image)
    {
        if (string.IsNullOrWhiteSpace(image) || image.Length > MaxImageUrlLength)
        {
            return null;
        }

        return Uri.TryCreate(image.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(uri.Host)
                ? uri.AbsoluteUri
                : null;
    }
}