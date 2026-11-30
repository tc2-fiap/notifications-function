using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Abstractions;

public interface INotificationStore
{
    /// <summary>
    /// Atomically claims the notification's dedupe key. True the first time a key
    /// is seen — the caller should now send. False on any redelivery — it must not.
    /// </summary>
    Task<bool> TryClaimAsync(Notification notification, CancellationToken cancellationToken = default);

    /// <summary>Persists the outcome of a claimed notification (subject, body, status, provider payloads).</summary>
    Task SaveAsync(Notification notification, CancellationToken cancellationToken = default);
}

public interface IUserProjectionStore
{
    Task UpsertAsync(UserProjection user, CancellationToken cancellationToken = default);

    Task<UserProjection?> GetAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed record EmailSendResult(bool Success, string? RequestPayload, string? ResponsePayload);

/// <summary>Strategy selected by EMAIL_PROVIDER: console is the reliable demo signal, Resend is opt-in.</summary>
public interface IEmailSender
{
    DeliveryChannel Channel { get; }

    Task<EmailSendResult> SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default);
}
