using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

/// <summary>A signed-in person using OpenWish in a browser: cookies, antiforgery tokens, and form posts.</summary>
/// <remarks>Interactive pages call application services in-process, so tests set up data through those services as the signed-in person.</remarks>
public sealed partial class OpenWishBrowser(HttpClient client, IServiceProvider services) : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public HttpClient Client { get; } = client;

    public IServiceProvider Services { get; } = services;

    public string UserId { get; private set; } = string.Empty;

    public async Task SignInAsync(string persona)
    {
        var response = await Client.PostAsync($"auth/dev-login?persona={persona}", content: null);
        response.EnsureSuccessStatusCode();
        await using var scope = Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<DevelopmentDataSeeder>().EnsureUserAsync(persona);
        UserId = user!.Id;
    }

    /// <summary>Runs an application service as the signed-in person would from an interactive page.</summary>
    public async Task<TResult> UseAsync<TService, TResult>(Func<TService, string, Task<TResult>> action)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>(), UserId);
    }

    public async Task UseAsync<TService>(Func<TService, string, Task> action)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<TService>(), UserId);
    }

    public Task<WishlistModel> CreateWishlistAsync(string name) =>
        UseAsync<IWishlistService, WishlistModel>((wishlists, userId) =>
            wishlists.CreateWishlistAsync(new WishlistModel { Name = name, IsPrivate = true }, userId));

    public Task<WishlistItemModel> AddOwnItemAsync(string wishlistId, WishlistItemModel item) =>
        UseAsync<IWishlistItemService, WishlistItemModel>((wishlists, userId) =>
            wishlists.AddItemToWishlistByPublicIdAsync(wishlistId, item, userId));

    public async Task<List<WishlistItemModel>> GetItemsAsync(string wishlistId) =>
        [.. await UseAsync<IWishlistItemService, IEnumerable<WishlistItemModel>>((wishlists, userId) =>
            wishlists.GetWishlistItemsByPublicIdAsync(wishlistId, userId))];

    public async Task<List<WishlistModel>> GetWishlistsAsync() =>
        [.. await UseAsync<IWishlistService, IEnumerable<WishlistModel>>((wishlists, userId) =>
            wishlists.GetUserWishlistsAsync(userId))];

    public async Task<string> GetPageAsync(string url)
    {
        var response = await Client.GetAsync(url);
        var content = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"GET {url} returned {(int)response.StatusCode}: {content}");
        return content;
    }

    /// <summary>Opens the consent screen and approves it with the chosen lists. Returns the redirect back to the app.</summary>
    public async Task<Uri> ApproveAsync(string authorizeUrl, IEnumerable<string> wishlistIds, string? newListName = null,
        bool allowAllWishlists = false, bool manageExistingItems = true)
    {
        var page = await GetPageAsync(authorizeUrl);
        var fields = FormFields(page, "consent-approve");
        if (allowAllWishlists)
        {
            fields.Add(new("allowAllWishlists", "true"));
        }
        if (manageExistingItems)
        {
            fields.Add(new("manageExistingItems", "true"));
        }
        foreach (var wishlistId in wishlistIds)
        {
            fields.Add(new("wishlist", wishlistId));
        }

        if (newListName is not null)
        {
            fields.Add(new("createList", "true"));
            fields.Add(new("newListName", newListName));
        }

        var response = await Client.PostAsync(authorizeUrl, new FormUrlEncodedContent(fields));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"POST {authorizeUrl} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.Headers.Location!;
    }

    public async Task<Uri> DenyAsync(string authorizeUrl)
    {
        var page = await GetPageAsync(authorizeUrl);
        var response = await Client.PostAsync(authorizeUrl, new FormUrlEncodedContent(FormFields(page, "consent-deny")));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"POST {authorizeUrl} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response.Headers.Location!;
    }

    public async Task DisconnectFromSettingsAsync(string connectionId)
    {
        var url = $"Account/Manage/ConnectedApps?disconnect={Uri.EscapeDataString(connectionId)}";
        var page = await GetPageAsync(url);
        var response = await Client.PostAsync(url, new FormUrlEncodedContent(FormFields(page, $"disconnect-{connectionId}")));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"POST {url} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    public async Task SaveConnectedListsAsync(string connectionId, IEnumerable<string> wishlistIds, string defaultWishlistId,
        bool allowAllWishlists = false, bool manageExistingItems = true)
    {
        var url = $"Account/Manage/ConnectedApps?edit={Uri.EscapeDataString(connectionId)}";
        var page = await GetPageAsync(url);
        var fields = FormFields(page, $"lists-{connectionId}");
        fields.AddRange(wishlistIds.Select(id => new KeyValuePair<string, string>("wishlist", id)));
        fields.Add(new("defaultWishlist", defaultWishlistId));
        if (allowAllWishlists)
        {
            fields.Add(new("allowAllWishlists", "true"));
        }
        if (manageExistingItems)
        {
            fields.Add(new("manageExistingItems", "true"));
        }
        var response = await Client.PostAsync(url, new FormUrlEncodedContent(fields));
        Assert.True(response.StatusCode == HttpStatusCode.Redirect,
            $"POST {url} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>The hidden fields Blazor renders for a named static form: its handler name and antiforgery token.</summary>
    internal static List<KeyValuePair<string, string>> FormFields(string html, string formName)
    {
        var form = FormPattern().Matches(html)
            .Select(match => match.Value)
            .FirstOrDefault(segment => segment.Contains($"value=\"{formName}\"", StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException($"Form '{formName}' was not rendered.");

        var token = AntiforgeryPattern().Match(form);
        Assert.True(token.Success, $"Form '{formName}' has no antiforgery token.");

        return
        [
            new("_handler", formName),
            new("__RequestVerificationToken", WebUtility.HtmlDecode(token.Groups["value"].Value))
        ];
    }

    internal static string AntiforgeryToken(string html)
    {
        var token = AntiforgeryPattern().Match(html);
        Assert.True(token.Success, "The page has no antiforgery token.");
        return WebUtility.HtmlDecode(token.Groups["value"].Value);
    }

    internal static string ExternalLoginReturnUrl(string html)
    {
        var input = ExternalLoginReturnUrlPattern().Match(html);
        Assert.True(input.Success, "The external sign-in form has no return URL.");
        return WebUtility.HtmlDecode(input.Groups["value"].Value);
    }

    public void Dispose() => Client.Dispose();

    [GeneratedRegex("<form[\\s\\S]*?</form>", RegexOptions.IgnoreCase)]
    private static partial Regex FormPattern();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"(?<value>[^\"]+)\"|value=\"(?<value>[^\"]+)\"[^>]*name=\"__RequestVerificationToken\"")]
    private static partial Regex AntiforgeryPattern();

    [GeneratedRegex("name=\"ReturnUrl\"\\s+value=\"(?<value>[^\"]*)\"")]
    private static partial Regex ExternalLoginReturnUrlPattern();
}