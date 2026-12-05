namespace OpenWish.Web.Services;

public sealed class AccountEmailThrottle(TimeProvider timeProvider)
{
    public const string SubmissionPolicy = "account-email-submissions";
    private const int RecipientLimit = 3;
    private const int InstanceLimit = 30;
    private static readonly TimeSpan _window = TimeSpan.FromHours(1);
    private readonly Queue<(long SentAt, string Recipient)> _attempts = new();
    private readonly object _lock = new();

    public bool TryAcquire(string email)
    {
        var recipient = email.Trim().Normalize().ToUpperInvariant();
        lock (_lock)
        {
            var now = timeProvider.GetTimestamp();
            while (_attempts.TryPeek(out var oldest) && timeProvider.GetElapsedTime(oldest.SentAt, now) >= _window)
            {
                _attempts.Dequeue();
            }

            if (_attempts.Count >= InstanceLimit || _attempts.Count(attempt => attempt.Recipient == recipient) >= RecipientLimit)
            {
                return false;
            }

            _attempts.Enqueue((now, recipient));
            return true;
        }
    }
}