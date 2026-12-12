using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using FluentEmail.Core;
using FluentEmail.Core.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using OpenWish.Application.Extensions;
using OpenWish.Application.Integrations;
using OpenWish.Application.Models.Configuration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Extensions;
using OpenWish.Shared.Localization;
using OpenWish.Web.Components;
using OpenWish.Web.Components.Account;
using OpenWish.Web.Controllers;
using OpenWish.Web.Extensions;
using OpenWish.Web.Integrations;
using OpenWish.Web.Services;

// Request localization selects the browser culture. Work outside a request defaults to English.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo(UiText.EnglishCulture);
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.DefaultThreadCurrentCulture;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
var keyPath = builder.Configuration["OpenWishSettings:DataProtectionKeysPath"];
if (!string.IsNullOrWhiteSpace(keyPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("OpenWish")
        .PersistKeysToFileSystem(new DirectoryInfo(keyPath));
}

var certificateLoaded = configureTls(builder);
var useForwardedHeaders = configureForwardedHeaders(builder);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization(options => options.SerializeAllClaims = true);

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityUserAccessor>();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, PersistingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

// Connected apps authenticate with bearer tokens on the integration API and MCP server only.
builder.Services.AddAuthentication()
    .AddScheme<IntegrationAuthenticationOptions, IntegrationAuthenticationHandler>(
        IntegrationAuthenticationDefaults.Scheme,
        options => options.Audience = IntegrationAudience.Api)
    .AddScheme<IntegrationAuthenticationOptions, IntegrationAuthenticationHandler>(
        IntegrationAuthenticationDefaults.McpScheme,
        options => options.Audience = IntegrationAudience.Mcp);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(IntegrationAuthenticationDefaults.McpPolicy, policy => policy
        .AddAuthenticationSchemes(IntegrationAuthenticationDefaults.McpScheme)
        .RequireAuthenticatedUser());

// AI assistants reach the same scoped idea tools through the Model Context Protocol at /mcp.
builder.Services.AddHttpContextAccessor();
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "OpenWish", Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" };
        options.ServerInstructions = OpenWishMcpTools.ServerInstructions;
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<OpenWishMcpTools>();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
});

var googleClientId = builder.Configuration.GetValue<string>("Authentication:Google:ClientId");
var googleClientSecret = builder.Configuration.GetValue<string>("Authentication:Google:ClientSecret");
var formActionSources = "'self'";
if (!string.IsNullOrWhiteSpace(googleClientId) &&
    !string.IsNullOrWhiteSpace(googleClientSecret))
{
    // Browsers also enforce form-action on redirects from an OAuth challenge.
    formActionSources += " https://accounts.google.com";
    builder.Services.AddAuthentication().AddGoogle(googleOptions =>
    {
        googleOptions.ClientId = googleClientId;
        googleOptions.ClientSecret = googleClientSecret;
        // Only addresses Google verified, and is authoritative for, may link existing accounts.
        googleOptions.ClaimActions.MapJsonKey(ExternalAccountLinking.EmailVerifiedClaimType, "email_verified");
        googleOptions.ClaimActions.MapJsonKey(ExternalAccountLinking.HostedDomainClaimType, "hd");
    });
}

var connectionString = builder.Configuration.GetConnectionString("OpenWish")
    ?? throw new InvalidOperationException("Connection string 'OpenWish' not found.");

builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
{
    var dbOptions = options.UseNpgsql(connectionString)
        // HMM... https://github.com/dotnet/efcore/issues/34431
        .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));

    if (builder.Environment.IsDevelopment() &&
        builder.Configuration.GetValue<bool>("Database:EnableSensitiveDataLogging"))
    {
        dbOptions.EnableSensitiveDataLogging();
    }
});

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddErrorDescriber<LocalizedIdentityErrors>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddOpenWishApplicationServices(builder.Configuration);
builder.Services.AddOpenWishSharedServices(builder.Configuration);
builder.Services.AddOpenWishWebServices(builder.Configuration);
builder.Services.AddHostedService<DatabaseMigrationHostedService>();

// Email configuration without building a secondary service provider
var openWishSettings = builder.Configuration.GetSection(nameof(OpenWishSettings)).Get<OpenWishSettings>()
    ?? throw new InvalidOperationException("OpenWishSettings not found.");

if (!string.IsNullOrWhiteSpace(openWishSettings.EmailConfig?.SmtpFrom) &&
    !string.IsNullOrWhiteSpace(openWishSettings.EmailConfig?.SmtpHost))
{
    var emailConfig = openWishSettings.EmailConfig;
    var useMailCapture = builder.Environment.IsDevelopment() &&
        builder.Configuration.GetValue<bool>("Development:UseInsecureMailCapture");
    builder.Services.AddFluentEmail(emailConfig.SmtpFrom);
    builder.Services.AddScoped<ISender>(services => new SmtpEmailSender(
        () => new SmtpClient(emailConfig.SmtpHost, emailConfig.SmtpPort ?? (useMailCapture ? 1025 : 587))
        {
            EnableSsl = !useMailCapture,
            Credentials = useMailCapture ? null : new NetworkCredential(emailConfig.SmtpUser, emailConfig.SmtpPass)
        },
        services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,
        TimeSpan.FromMinutes(1)));
}
else
{
    Console.WriteLine("Full email configuration not found. Email will not work.");
    builder.Services.AddFluentEmail(openWishSettings.EmailConfig?.SmtpFrom ?? "no-reply@openwish.local");
}

builder.Services.AddControllersWithViews();
builder.Services.AddSingleton(services => new AccountEmailThrottle(
    TimeProvider.System,
    openWishSettings.AccountEmails,
    services.GetRequiredService<ILogger<AccountEmailThrottle>>()));
builder.Services.AddSingleton<AccountEmailOutbox>();
builder.Services.AddHostedService(services => services.GetRequiredService<AccountEmailOutbox>());
builder.Services.Configure<RequestLocalizationOptions>(OpenWishLocalization.Configure);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("guest-access", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // Guest reservation changes get a tighter budget than page views so one visitor cannot claim a whole list at once.
    options.AddPolicy("public-wishlist", context =>
    {
        var isWrite = HttpMethods.IsPost(context.Request.Method);
        return RateLimitPartition.GetFixedWindowLimiter(
            $"{(isWrite ? "write" : "read")}:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isWrite ? 20 : 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
    options.AddPolicy("authentication", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    options.AddPolicy(AccountEmailThrottle.SubmissionPolicy, context =>
    {
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            return RateLimitPartition.GetNoLimiter("account-email-navigation");
        }

        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0
            });
    });
    options.AddPolicy("invitations", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ??
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0
            }));
    // A token bucket lets someone import a handful of links in a row, then settles to a steady pace.
    options.AddPolicy("product-scrape", context =>
        RateLimitPartition.GetTokenBucketLimiter(
            context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ??
                context.Connection.RemoteIpAddress?.ToString() ?? "unauthenticated",
            _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = 10,
                TokensPerPeriod = 2,
                ReplenishmentPeriod = TimeSpan.FromSeconds(15),
                AutoReplenishment = true,
                QueueLimit = 0
            }));
    options.AddPolicy(IntegrationOAuthController.TokenRateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // Assistants register again for each new connection; this still stops a flood of registrations.
    options.AddPolicy(IntegrationOAuthController.RegisterRateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0
            }));
    // Lets an app sync a batch of ideas at once, then settles to a steady pace per connection.
    options.AddPolicy(IntegrationApiController.ApiRateLimitPolicy, context =>
        RateLimitPartition.GetTokenBucketLimiter(
            context.User.FindFirst(IntegrationAuthenticationDefaults.ConnectionPublicIdClaim)?.Value ??
                context.Connection.RemoteIpAddress?.ToString() ?? "unauthenticated",
            _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = 120,
                TokensPerPeriod = 2,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                AutoReplenishment = true,
                QueueLimit = 0
            }));
});

var app = builder.Build();
// Migrations now handled by DatabaseMigrationHostedService.

// Consent redirects back to a connected app follow a form post, so form-action must allow them.
var integrationRedirectOrigins = app.Services.GetRequiredService<IntegrationAppRegistry>().RedirectOrigins;
if (integrationRedirectOrigins.Count > 0)
{
    formActionSources += " " + string.Join(' ', integrationRedirectOrigins);
}

app.MapDefaultEndpoints();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

if (useForwardedHeaders)
{
    app.UseForwardedHeaders();
}

if (certificateLoaded || app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
else
{
    Console.WriteLine("HTTPS redirection disabled. No TLS certificate configured.");
}

app.UseRequestLocalization();

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    if (context.Request.Path.StartsWithSegments("/guest") ||
        context.Request.Path.StartsWithSegments("/shared/wishlists"))
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    }
    context.Response.OnStarting(() =>
    {
        // The consent page adds the validated redirect origin of a self-registered MCP client.
        var formAction = context.Items[IntegrationAuthenticationDefaults.FormActionOriginItem] is string origin
            ? $"{formActionSources} {origin}"
            : formActionSources;
        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; " +
            $"form-action {formAction}; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; " +
            "img-src 'self' data: https: http:; font-src 'self' data:; connect-src 'self' ws: wss:";
        return Task.CompletedTask;
    });
    await next();
});
// Show a friendly page for unknown routes in browser navigations; API and asset 404s stay unchanged.
app.UseWhen(
    context => HttpMethods.IsGet(context.Request.Method) &&
        context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase) &&
        !context.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.UseRateLimiter();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(OpenWish.Web.Client._Imports).Assembly);

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
app.MapOpenWishDevelopmentEndpoints();

app.MapControllers();

if (app.Services.GetRequiredService<IOptions<OpenWishSettings>>().Value.Integrations?.Mcp.Enabled == true)
{
    app.MapMcp(IntegrationAuthenticationDefaults.McpPath)
        .RequireAuthorization(IntegrationAuthenticationDefaults.McpPolicy)
        .RequireRateLimiting(IntegrationApiController.ApiRateLimitPolicy);
}

app.Run();

static bool configureTls(WebApplicationBuilder builder)
{
    var configuration = builder.Configuration;
    var certificatePath = configuration["Tls:CertificatePath"];
    var certificatePassword = configuration["Tls:CertificatePassword"];

    X509Certificate2? certificate = null;

    if (!string.IsNullOrWhiteSpace(certificatePath))
    {
        if (File.Exists(certificatePath))
        {
            try
            {
                certificate = string.IsNullOrWhiteSpace(certificatePassword)
                    ? X509CertificateLoader.LoadPkcs12FromFile(certificatePath, ReadOnlySpan<char>.Empty)
                    : X509CertificateLoader.LoadPkcs12FromFile(certificatePath, certificatePassword.AsSpan());
                Console.WriteLine($"TLS certificate loaded from '{certificatePath}'.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Failed to load the configured TLS certificate from '{certificatePath}'.",
                    ex);
            }
        }
        else
        {
            throw new FileNotFoundException("The configured TLS certificate was not found.", certificatePath);
        }
    }

    var runningInContainer = string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);
    var httpPortSetting = configuration.GetValue<int?>("Tls:HttpPort");
    var httpsPortSetting = configuration.GetValue<int?>("Tls:HttpsPort");

    var httpPort = httpPortSetting ?? (runningInContainer ? 8080 : 5000);
    var httpsPort = httpsPortSetting ?? (runningInContainer ? 8443 : 5001);

    var shouldConfigureKestrel = runningInContainer || certificate is not null || httpPortSetting.HasValue || httpsPortSetting.HasValue;

    if (shouldConfigureKestrel)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(httpPort);

            if (certificate is not null)
            {
                options.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps(certificate));
            }
        });
    }

    return certificate is not null;
}

static bool configureForwardedHeaders(WebApplicationBuilder builder)
{
    var configuration = builder.Configuration;
    var knownProxies = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
    var knownNetworks = configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
    var validProxyCount = knownProxies.Count(proxy => IPAddress.TryParse(proxy, out _));
    var validNetworkCount = knownNetworks.Count(network => System.Net.IPNetwork.TryParse(network, out _));
    if (validProxyCount + validNetworkCount == 0)
    {
        Console.WriteLine("Forwarded headers disabled. Configure trusted proxies or networks to enable them.");
        return false;
    }

    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.ForwardLimit = 1;

        foreach (var proxy in knownProxies)
        {
            if (IPAddress.TryParse(proxy, out var address))
            {
                options.KnownProxies.Add(address);
            }
            else if (!string.IsNullOrWhiteSpace(proxy))
            {
                Console.WriteLine($"Unable to parse forwarded header proxy '{proxy}'.");
            }
        }

        foreach (var network in knownNetworks)
        {
            if (System.Net.IPNetwork.TryParse(network, out var parsedNetwork))
            {
                options.KnownIPNetworks.Add(parsedNetwork);
            }
            else if (!string.IsNullOrWhiteSpace(network))
            {
                Console.WriteLine($"Unable to parse forwarded header network '{network}'. Expected CIDR notation (e.g. 103.21.244.0/22).");
            }
        }
    });

    return true;
}

// Exposes the entry point to WebApplicationFactory in OpenWish.Web.Tests.
public partial class Program;