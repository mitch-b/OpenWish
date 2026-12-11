using System.Globalization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using OpenWish.Data.Entities;

namespace OpenWish.Web.Services;

/// <summary>
/// Sends account confirmation and password reset emails after the request completes, so response
/// timing does not reveal whether an address belongs to an account.
/// </summary>
public sealed class AccountEmailOutbox(IServiceScopeFactory scopeFactory, ILogger<AccountEmailOutbox> logger) : BackgroundService
{
    private readonly Channel<QueuedEmail> _emails = Channel.CreateBounded<QueuedEmail>(
        new BoundedChannelOptions(100) { SingleReader = true });
    private static readonly TimeSpan _deliveryTimeout = TimeSpan.FromMinutes(1);
    private int _pending;

    public int PendingCount => Volatile.Read(ref _pending);

    public void Enqueue(Func<IEmailSender<ApplicationUser>, Task> send)
    {
        Interlocked.Increment(ref _pending);
        if (!_emails.Writer.TryWrite(new QueuedEmail(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, send)))
        {
            Interlocked.Decrement(ref _pending);
            logger.LogWarning("The account email queue is full; an account email was not sent.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in _emails.Reader.ReadAllAsync(stoppingToken))
        {
            var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            try
            {
                // Account emails use the requester's language.
                CultureInfo.CurrentCulture = email.Culture;
                CultureInfo.CurrentUICulture = email.UiCulture;
                await using var scope = scopeFactory.CreateAsyncScope();
                // A stalled SMTP send must not hold up every later account email.
                await email.Send(scope.ServiceProvider.GetRequiredService<IEmailSender<ApplicationUser>>())
                    .WaitAsync(_deliveryTimeout, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "An account email could not be sent.");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = uiCulture;
                Interlocked.Decrement(ref _pending);
            }
        }
    }

    private sealed record QueuedEmail(CultureInfo Culture, CultureInfo UiCulture, Func<IEmailSender<ApplicationUser>, Task> Send);
}