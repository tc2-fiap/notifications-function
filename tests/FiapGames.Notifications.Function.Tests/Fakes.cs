using System.Collections.Concurrent;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Tests;

internal sealed class InMemoryNotificationStore : INotificationStore
{
    public ConcurrentDictionary<string, Notification> Rows { get; } = new();

    public Task<bool> TryClaimAsync(Notification notification, CancellationToken cancellationToken = default) =>
        Task.FromResult(Rows.TryAdd(notification.DedupeKey, notification));

    public Task SaveAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        Rows[notification.DedupeKey] = notification;
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryUserProjectionStore : IUserProjectionStore
{
    public ConcurrentDictionary<Guid, UserProjection> Rows { get; } = new();

    public Task UpsertAsync(UserProjection user, CancellationToken cancellationToken = default)
    {
        Rows[user.UserId] = user;
        return Task.CompletedTask;
    }

    public Task<UserProjection?> GetAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Rows.TryGetValue(userId, out var user) ? user : null);
}

internal sealed class RecordingEmailSender : IEmailSender
{
    public List<(string To, string Subject, string Body)> Sent { get; } = [];

    public Func<EmailSendResult>? Result { get; set; }

    public Exception? Throws { get; set; }

    public DeliveryChannel Channel => DeliveryChannel.Console;

    public Task<EmailSendResult> SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        if (Throws is not null)
            throw Throws;

        Sent.Add((to, subject, body));
        return Task.FromResult(Result?.Invoke() ?? new EmailSendResult(true, "req", "res"));
    }
}
