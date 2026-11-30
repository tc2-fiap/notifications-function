using FiapGames.Contracts;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;
using Microsoft.Extensions.Logging;

namespace FiapGames.Notifications.Function.Handlers;

/// <summary>
/// The business logic notifications-api's two consumers used to hold, unchanged in
/// behaviour: same dedupe keys, same subjects and bodies, same claim-before-send rule.
/// What changed is only the trigger (an SQS record, not a RabbitMQ delivery) and the store.
/// </summary>
public sealed class NotificationProcessor
{
    private readonly INotificationStore _notifications;
    private readonly IUserProjectionStore _users;
    private readonly IEmailSender _email;
    private readonly ILogger<NotificationProcessor> _logger;

    public NotificationProcessor(
        INotificationStore notifications,
        IUserProjectionStore users,
        IEmailSender email,
        ILogger<NotificationProcessor> logger)
    {
        _notifications = notifications;
        _users = users;
        _email = email;
        _logger = logger;
    }

    public async Task HandleAsync(UserCreatedEvent message, CancellationToken cancellationToken = default)
    {
        // Refreshed regardless of dedupe outcome: a redelivered UserCreatedEvent should
        // still update the projection PaymentProcessedEvent later reads an address from.
        await _users.UpsertAsync(new UserProjection(message.UserId, message.Name, message.Email), cancellationToken);

        var notification = Notification.Claim($"user-created:{message.UserId}", NotificationType.Welcome, message.UserId, null, message.Email);
        if (!await _notifications.TryClaimAsync(notification, cancellationToken))
        {
            _logger.LogInformation("Skipping duplicate welcome email for user {UserId} — already sent", message.UserId);
            return;
        }

        await SendAndRecordAsync(notification, message.Email, "Welcome to FIAP Games!", $"Hi {message.Name}, your account is ready.", cancellationToken);
        _logger.LogInformation("Welcome notification for user {UserId} finished with status {Status}", message.UserId, notification.Status);
    }

    public async Task HandleAsync(PaymentProcessedEvent message, CancellationToken cancellationToken = default)
    {
        var user = await _users.GetAsync(message.UserId, cancellationToken);
        if (user is null)
        {
            // Throws so SQS retries: the UserCreatedEvent that populates the projection
            // may simply not have been processed yet (two queues, no ordering between them).
            // After the redrive limit it lands in the DLQ instead of vanishing — the
            // container version logged and dropped it.
            throw new InvalidOperationException(
                $"No user projection for {message.UserId} — cannot address the payment notification for order {message.OrderId}");
        }

        var approved = message.Status == PaymentStatus.Approved;
        var type = approved ? NotificationType.PurchaseConfirmation : NotificationType.PaymentFailed;
        var notification = Notification.Claim($"payment-processed:{message.OrderId}", type, message.UserId, message.OrderId, user.Email);

        if (!await _notifications.TryClaimAsync(notification, cancellationToken))
        {
            _logger.LogInformation("Skipping duplicate payment notification for order {OrderId} — already sent", message.OrderId);
            return;
        }

        var (subject, body) = approved
            ? ("Your purchase is confirmed!", $"Hi {user.Name}, your order {message.OrderId} was approved. Enjoy your game!")
            : ("Payment failed", $"Hi {user.Name}, the payment for order {message.OrderId} was declined.");

        await SendAndRecordAsync(notification, user.Email, subject, body, cancellationToken);
        _logger.LogInformation("{Type} notification for order {OrderId} finished with status {Status}", type, message.OrderId, notification.Status);
    }

    private async Task SendAndRecordAsync(Notification notification, string to, string subject, string body, CancellationToken cancellationToken)
    {
        EmailSendResult result;
        try
        {
            result = await _email.SendAsync(to, subject, body, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The key is already claimed, so retrying could only skip it: record the failure
            // instead of throwing, or the notification would be silently lost AND look pending.
            _logger.LogError(ex, "Email provider call threw for {DedupeKey}; recording Failed", notification.DedupeKey);
            result = new EmailSendResult(false, null, ex.Message);
        }

        notification.Complete(subject, body, _email.Channel, result.Success ? DeliveryStatus.Sent : DeliveryStatus.Failed, result.RequestPayload, result.ResponsePayload);
        await _notifications.SaveAsync(notification, cancellationToken);
    }
}
