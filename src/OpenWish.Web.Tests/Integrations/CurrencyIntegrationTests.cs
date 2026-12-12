using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenWish.Data;
using OpenWish.Shared.Integrations;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

[Collection(IntegrationCollection.Name)]
public sealed class CurrencyIntegrationTests(OpenWishAppFactory factory)
{
    [Fact]
    public async Task DefaultAndImportedCurrenciesAreSavedThroughTheRealApi()
    {
        var products = new ProductLookup();
        using var configured = factory.WithWebHostBuilder(builder => builder
            .UseSetting("OpenWishSettings:DefaultCurrency", "UAH")
            .ConfigureTestServices(services => services.AddSingleton<IProductService>(products)));
        var browserOptions = new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        };
        using var owner = new OpenWishBrowser(configured.CreateClient(browserOptions));
        await owner.SignInAsync("owner");
        var list = await owner.CreateWishlistAsync($"Currency list {Guid.NewGuid():N}");

        var manual = await owner.AddOwnItemAsync(list.PublicId, new WishlistItemModel { Name = "Manual price", Price = 125.50m });
        Assert.Equal("UAH", manual.PriceCurrency);
        using var eventResponse = await owner.Client.PostAsJsonAsync("api/events", new EventModel
        {
            Name = "Currency test",
            Date = DateTimeOffset.UtcNow.AddDays(1),
            Budget = 200m,
            EventUsers = []
        });
        Assert.True(eventResponse.IsSuccessStatusCode, await eventResponse.Content.ReadAsStringAsync());
        Assert.Equal("UAH", (await eventResponse.Content.ReadFromJsonAsync<EventModel>())?.BudgetCurrency);

        using var chosenResponse = await owner.Client.PostAsJsonAsync("api/events", new EventModel
        {
            Name = "Chosen currency",
            Date = DateTimeOffset.UtcNow.AddDays(1),
            Budget = 75m,
            BudgetCurrency = "eur",
            EventUsers = []
        });
        var chosen = await chosenResponse.Content.ReadFromJsonAsync<EventModel>();
        Assert.Equal("EUR", chosen?.BudgetCurrency);
        // Reads drop the column's four-place padding so edit forms show 75, not 75.0000.
        var reloaded = await owner.Client.GetStringAsync($"api/events/{chosen!.PublicId}");
        Assert.Contains("\"budget\":75,", reloaded, StringComparison.Ordinal);

        var app = new FakeConnectedApp(OpenWishAppFactory.Studio, () => configured.CreateClient(browserOptions));
        var callback = await owner.ApproveAsync(app.BuildAuthorizeUrl(), [list.PublicId]);
        await app.ExchangeAsync(app.ReadCallback(callback));
        using var api = app.Api();
        var request = new IntegrationItemRequest
        {
            WishlistId = list.PublicId,
            ExternalId = "tg:1:2",
            Name = "Gift from Telegram",
            PriceSourceUrl = "https://shop.example.test/product",
            Url = "https://t.me/example/2",
            ImageUrl = "https://wish.example.test/telegram-images/photo.jpg"
        };

        using var response = await api.PostAsJsonAsync("items", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var item = Assert.IsType<IntegrationItemModel>(await response.Content.ReadFromJsonAsync<IntegrationItemModel>());
        Assert.Equal((18.125m, "KWD", request.Url, request.ImageUrl), (item.Price, item.PriceCurrency, item.Url, item.ImageUrl));

        using var duplicate = await api.PostAsJsonAsync("items", request);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(request.PriceSourceUrl, Assert.Single(products.Lookups));

        request.ExternalId = "tg:1:3";
        request.PriceSourceUrl = "https://shop.example.test/amount-only";
        using var missingCurrency = await api.PostAsJsonAsync("items", request);
        Assert.Equal(HttpStatusCode.Created, missingCurrency.StatusCode);
        var withoutPrice = Assert.IsType<IntegrationItemModel>(await missingCurrency.Content.ReadFromJsonAsync<IntegrationItemModel>());
        Assert.Null(withoutPrice.Price);
        Assert.Null(withoutPrice.PriceCurrency);

        request.PriceSourceUrl = "https://shop.example.test/product";
        using var createdByExternalId = await api.PutAsJsonAsync("items/external/shop-4", request);
        Assert.Equal(HttpStatusCode.Created, createdByExternalId.StatusCode);
        using var retriedByExternalId = await api.PutAsJsonAsync("items/external/shop-4", request);
        Assert.Equal(HttpStatusCode.OK, retriedByExternalId.StatusCode);
        var retried = Assert.IsType<IntegrationItemModel>(await retriedByExternalId.Content.ReadFromJsonAsync<IntegrationItemModel>());
        Assert.Equal((18.125m, "KWD"), (retried.Price, retried.PriceCurrency));
        Assert.Equal(3, products.Lookups.Count);
    }

    [Fact]
    public async Task MigrationPreservesExistingAmountsAndRecordsUsd()
    {
        await using var shared = await factory.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync();
        var connection = new NpgsqlConnectionStringBuilder(shared.Database.GetConnectionString())
        {
            Database = $"openwish_currency_upgrade_{Guid.NewGuid():N}"
        };
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options);
        var migrator = db.GetService<IMigrator>();
        try
        {
            await migrator.MigrateAsync("20261211063843_AddPublicWishlistSharing");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "AccessFailedCount", "EmailConfirmed", "LockoutEnabled", "PhoneNumberConfirmed", "TwoFactorEnabled")
                VALUES ('migration-test', 0, true, false, false, false);
                INSERT INTO "Wishlists" ("Id", "OwnerId", "Name", "Deleted", "IsArchived", "IsCollaborative", "IsFriendsOnly", "IsPrivate")
                VALUES (1, 'migration-test', 'List', false, false, false, false, false);
                INSERT INTO "WishlistItems" ("WishlistId", "Name", "Price", "Deleted", "IsHiddenFromOwner", "IsPinned", "IsPrivate")
                VALUES (1, 'Priced', 12.34, false, false, false, false), (1, 'Unpriced', NULL, false, false, false, false);
                INSERT INTO "Events" ("Id", "Name", "Date", "Budget", "AllowGuestParticipants", "Deleted", "IsGiftExchange", "IsRecurring", "UseGiftBoxReveal")
                VALUES (1, 'Exchange', now(), 70.50, false, false, true, false, false);
                INSERT INTO "GiftExchanges" ("EventId", "Budget", "Deleted", "IsAnonymous", "ReceiverPreferences")
                VALUES (1, 62.50, false, false, '');
                """);

            await migrator.MigrateAsync();
            var items = await db.WishlistItems.OrderBy(item => item.Name).ToListAsync();
            Assert.Equal((12.34m, "USD"), (items[0].Price, items[0].PriceCurrency));
            Assert.Null(items[1].PriceCurrency);
            var evt = await db.Events.SingleAsync();
            Assert.Equal((70.50m, "USD"), (evt.Budget, evt.BudgetCurrency));
            var exchange = await db.GiftExchanges.SingleAsync();
            Assert.Equal((62.50m, "USD"), (exchange.Budget, exchange.BudgetCurrency));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class ProductLookup : IProductService
    {
        public List<string> Lookups { get; } = [];

        public Task<ProductModel?> TryScrapeProductFromUrl(string url, CancellationToken cancellationToken = default)
        {
            Lookups.Add(url);
            var currency = url.EndsWith("/amount-only", StringComparison.Ordinal) ? null : "KWD";
            return Task.FromResult<ProductModel?>(new() { Price = 18.125m, PriceCurrency = currency });
        }
    }
}