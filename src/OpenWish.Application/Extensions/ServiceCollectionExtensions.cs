using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Application.Integrations;
using OpenWish.Application.Models.Configuration;
using OpenWish.Application.Products;
using OpenWish.Application.Services;
using OpenWish.Application.Services.Administration;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOpenWishApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OpenWishSettings>(configuration.GetSection(nameof(OpenWishSettings)));

        services.AddHttpClient("ProductHttpClient", client =>
        {
            client.DefaultRequestVersion = new Version(2, 0);
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            // Stores such as Amazon compress pages even when compression was not requested.
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
            EnableMultipleHttp2Connections = true,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(
                    context.DnsEndPoint.Host,
                    cancellationToken);
                var safeAddresses = addresses.Where(ProductService.IsSafeAddress).ToArray();
                if (safeAddresses.Length == 0 || safeAddresses.Length != addresses.Length)
                {
                    throw new HttpRequestException("The requested address is not publicly routable.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(safeAddresses, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        });

        services.AddSingleton<ProductLookupCache>();

        services.AddScoped<IAppEmailSender, OpenWishEmailSender>();

        // Core services
        services.AddScoped<IActivityService, ActivityService>();
        services.AddScoped<IWishlistService, WishlistService>();
        services.AddScoped<IWishlistItemService, WishlistItemService>();
        services.AddScoped<IWishlistSharingService, WishlistSharingService>();
        services.AddScoped<IWishlistItemCommentService, WishlistItemCommentService>();
        services.AddScoped<IWishlistItemReservationService, WishlistItemReservationService>();
        services.AddScoped<IEventService, EventService>();
        services.AddScoped<IEventInvitationService, EventInvitationService>();
        services.AddScoped<IGiftExchangeService, GiftExchangeService>();
        services.AddScoped<GuestEventService>();
        services.AddScoped<PublicWishlistService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IGiftPlanService, GiftPlanService>();
        services.AddScoped<IWishlistPortabilityService, WishlistPortabilityService>();
        services.AddScoped<IBirthdayService, BirthdayService>();
        services.AddScoped<IGiftProfileService, GiftProfileService>();

        // Operator console
        services.AddScoped<IAdministrationService, AdministrationService>();
        services.AddScoped<IRegistrationPolicyService, RegistrationPolicyService>();

        // Social features
        services.AddScoped<IFriendService, FriendService>();
        services.AddScoped<ICircleService, CircleService>();
        services.AddScoped<IFriendJoinService, FriendJoinService>();
        services.AddScoped<INotificationService, NotificationService>();

        // Connected apps
        services.AddSingleton<IntegrationAppRegistry>();
        services.AddScoped<IIntegrationClientStore, IntegrationClientStore>();
        services.AddScoped<IIntegrationConnectionService, IntegrationConnectionService>();
        services.AddScoped<IIntegrationItemService, IntegrationItemService>();

        return services;
    }
}