using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWish.Application.Models.Configuration;

namespace OpenWish.Web.Services;

public sealed class AccountEmailThrottle
{
    public const string SubmissionPolicy = "account-email-submissions";
    private const int RecipientLimit = 3;
    private static readonly TimeSpan _window = TimeSpan.FromHours(1);
    private readonly Queue<(long SentAt, string Recipient, string Source)> _attempts = new();
    private readonly object _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly int _instanceLimit;
    private readonly int _sourceLimit;
    private readonly ILogger _logger;
    private bool _instanceLimitReported;

    public AccountEmailThrottle(TimeProvider timeProvider, AccountEmailSettings? settings = null, ILogger<AccountEmailThrottle>? logger = null)
    {
        settings ??= new();
        if (settings.HourlyLimit < 1 || settings.HourlyLimitPerSource < 1)
        {
            throw new InvalidOperationException("OpenWishSettings:AccountEmails limits must be at least 1.");
        }

        _timeProvider = timeProvider;
        _instanceLimit = settings.HourlyLimit;
        _sourceLimit = settings.HourlyLimitPerSource;
        _logger = logger ?? NullLogger<AccountEmailThrottle>.Instance;
    }

    /// <summary>Reports whether an email to this recipient from this source would currently be allowed, without using the quota.</summary>
    public bool CanAcquire(string email, IPAddress? source) => Check(email, source, reserve: false);

    /// <summary>Uses one email from the hourly quotas, or returns false when a limit has been reached.</summary>
    public bool TryAcquire(string email, IPAddress? source) => Check(email, source, reserve: true);

    private bool Check(string email, IPAddress? source, bool reserve)
    {
        // Count the mailbox that SMTP delivers to, so display-name variants share one quota.
        var mailbox = MailAddress.TryCreate(email.Trim(), out var address) ? address.Address : email.Trim();
        var recipient = mailbox.Normalize().ToUpperInvariant();
        var sourceKey = SourceKey(source);
        lock (_lock)
        {
            var now = _timeProvider.GetTimestamp();
            while (_attempts.TryPeek(out var oldest) && _timeProvider.GetElapsedTime(oldest.SentAt, now) >= _window)
            {
                _attempts.Dequeue();
            }

            if (_attempts.Count < _instanceLimit)
            {
                _instanceLimitReported = false;
            }

            // Check the source first, so one client cannot use the whole instance limit.
            if (_attempts.Count(attempt => attempt.Source == sourceKey) >= _sourceLimit ||
                _attempts.Count(attempt => attempt.Recipient == recipient) >= RecipientLimit)
            {
                return false;
            }

            if (_attempts.Count >= _instanceLimit)
            {
                if (!_instanceLimitReported)
                {
                    _instanceLimitReported = true;
                    _logger.LogWarning(
                        "The hourly account email limit of {Limit} was reached; confirmation and password reset requests are being refused until it recovers. Raise OpenWishSettings:AccountEmails:HourlyLimit if this traffic is expected.",
                        _instanceLimit);
                }

                return false;
            }

            if (reserve)
            {
                _attempts.Enqueue((now, recipient, sourceKey));
            }

            return true;
        }
    }

    // IPv6 clients usually control a whole /64, so count the network rather than each address.
    private static string SourceKey(IPAddress? source)
    {
        if (source is null)
        {
            return "unknown";
        }

        if (source.IsIPv4MappedToIPv6)
        {
            source = source.MapToIPv4();
        }

        if (source.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return source.ToString();
        }

        var bytes = source.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}