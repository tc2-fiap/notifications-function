namespace FiapGames.Notifications.Function.Domain;

public enum NotificationType
{
    Welcome,
    PurchaseConfirmation,
    PaymentFailed
}

public enum DeliveryChannel
{
    Console,
    Resend
}

public enum DeliveryStatus
{
    Pending,
    Sent,
    Failed
}

/// <summary>
/// A durable, idempotent record of one notification. The row is claimed
/// (conditional put on DedupeKey) <b>before</b> any send is attempted, so a
/// redelivered SQS message can never trigger a second real send — SQS standard
/// queues are at-least-once, which makes this the whole point of the key.
/// Same shape as the Postgres row notifications-api used to own.
/// </summary>
public sealed class Notification
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string DedupeKey { get; init; } = string.Empty;

    public NotificationType Type { get; init; }

    public Guid UserId { get; init; }

    /// <summary>Null for Welcome — registration isn't tied to an order.</summary>
    public Guid? OrderId { get; init; }

    public string Recipient { get; init; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    public DeliveryChannel Channel { get; set; }

    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;

    /// <summary>The actual request/response exchanged with the email provider.</summary>
    public string? ProviderRequestPayload { get; set; }

    public string? ProviderResponsePayload { get; set; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public static Notification Claim(string dedupeKey, NotificationType type, Guid userId, Guid? orderId, string recipient) =>
        new() { DedupeKey = dedupeKey, Type = type, UserId = userId, OrderId = orderId, Recipient = recipient };

    public void Complete(string subject, string body, DeliveryChannel channel, DeliveryStatus status, string? requestPayload, string? responsePayload)
    {
        Subject = subject;
        Body = body;
        Channel = channel;
        Status = status;
        ProviderRequestPayload = requestPayload;
        ProviderResponsePayload = responsePayload;
    }
}

/// <summary>
/// The one thing PaymentProcessedEvent cannot carry: where to send. Kept current
/// from UserCreatedEvent (see notes.md 30) — now in DynamoDB, since the
/// function cannot reach the cluster's Postgres.
/// </summary>
public sealed record UserProjection(Guid UserId, string Name, string Email);
