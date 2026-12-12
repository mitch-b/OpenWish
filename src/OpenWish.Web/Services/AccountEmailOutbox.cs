using System.Globalization;
using System.Net;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using OpenWish.Data.Entities;

namespace OpenWish.Web.Services;

/// <summary>
/// Sends account confirmation and password reset emails after the request completes, so response
/// timing does not reveal whether an address belongs to an account.
/// </summary>
public sealed class AccountEmailOutbox(
    IServiceScopeFactory scopeFactory,
    AccountEmailThrottle throttle,
    ILogger<AccountEmailOutbox> logger) : BackgroundService
{
    public const int Capacity = 100;
    private readonly Channel<QueuedEmail> _emails = Channel.CreateUnbounded<QueuedEmail>(
        new UnboundedChannelOptions { SingleReader = true });
    private static readonly TimeSpan _deliveryTimeout = TimeSpan.FromMinutes(1);
    private int _pending;

    /// <summary>Emails waiting to be sent, plus queue space held by requests still in progress.</summary>
    public int PendingCount => Volatile.Read(ref _pending);

    /// <summary>
    /// Reserves the hourly quota and queue space for one account email request before any account lookup,
    /// or returns null when the request must be refused with a retryable error. Dispose the ticket when
    /// the request ends; a ticket that did not send frees its queue space but keeps the quota.
    /// </summary>
    public AccountEmailTicket? TryAdmit(string email, IPAddress? source)
    {
        var reservation = throttle.TryReserve(email, source);
        if (reservation is null)
        {
            return null;
        }

        if (!TryReserveSlot())
        {
            reservation.Release();
            logger.LogWarning("The account email queue is full; an account email request was refused.");
            return null;
        }

        return new AccountEmailTicket(this, reservation);
    }

    internal void Write(Func<IEmailSender<ApplicationUser>, Task> send)
    {
        // The slot was reserved on admission, and an unbounded channel only refuses writes after shutdown.
        if (!_emails.Writer.TryWrite(new QueuedEmail(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, send)))
        {
            ReleaseSlot();
            logger.LogWarning("The account email queue has stopped; an account email was not sent.");
        }
    }

    internal void ReleaseSlot() => Interlocked.Decrement(ref _pending);

    private bool TryReserveSlot()
    {
        var pending = Volatile.Read(ref _pending);
        while (pending < Capacity)
        {
            var observed = Interlocked.CompareExchange(ref _pending, pending + 1, pending);
            if (observed == pending)
            {
                return true;
            }

            pending = observed;
        }

        return false;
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
                ReleaseSlot();
            }
        }
    }

    private sealed record QueuedEmail(CultureInfo Culture, CultureInfo UiCulture, Func<IEmailSender<ApplicationUser>, Task> Send);
}

/// <summary>One admitted account email request, holding its quota and queue space.</summary>
public sealed class AccountEmailTicket : IDisposable
{
    private readonly AccountEmailOutbox _outbox;
    private AccountEmailThrottle.Reservation? _reservation;
    private bool _holdsSlot = true;

    internal AccountEmailTicket(AccountEmailOutbox outbox, AccountEmailThrottle.Reservation reservation) =>
        (_outbox, _reservation) = (outbox, reservation);

    /// <summary>Queues the email in the space this ticket holds.</summary>
    public void Send(Func<IEmailSender<ApplicationUser>, Task> send)
    {
        if (!_holdsSlot)
        {
            throw new InvalidOperationException("This account email ticket has already been used.");
        }

        _holdsSlot = false;
        _reservation = null;
        _outbox.Write(send);
    }

    /// <summary>Returns the quota for a request that asked for nothing, such as a registration that failed validation.</summary>
    public void Cancel()
    {
        _reservation?.Release();
        _reservation = null;
        Dispose();
    }

    /// <summary>Frees unused queue space. The quota stays used, so a request without an email counts like one with an email.</summary>
    public void Dispose()
    {
        if (_holdsSlot)
        {
            _holdsSlot = false;
            _outbox.ReleaseSlot();
        }
    }
}