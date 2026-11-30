using FiapGames.Contracts;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;
using FiapGames.Notifications.Function.Handlers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiapGames.Notifications.Function.Tests;

public class NotificationProcessorTests
{
    private readonly InMemoryNotificationStore _notifications = new();
    private readonly InMemoryUserProjectionStore _users = new();
    private readonly RecordingEmailSender _email = new();
    private readonly NotificationProcessor _sut;

    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _orderId = Guid.NewGuid();

    public NotificationProcessorTests() =>
        _sut = new NotificationProcessor(_notifications, _users, _email, NullLogger<NotificationProcessor>.Instance);

    [Fact]
    public async Task UserCreated_SendsWelcomeAndRecordsIt()
    {
        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "ana@example.com"));

        var sent = Assert.Single(_email.Sent);
        Assert.Equal(("ana@example.com", "Welcome to FIAP Games!", "Hi Ana, your account is ready."), sent);

        var row = _notifications.Rows[$"user-created:{_userId}"];
        Assert.Equal(NotificationType.Welcome, row.Type);
        Assert.Equal(DeliveryStatus.Sent, row.Status);
        Assert.Null(row.OrderId);
    }

    [Fact]
    public async Task UserCreated_PopulatesTheProjectionPaymentEventsRelyOn()
    {
        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "ana@example.com"));

        Assert.Equal(new UserProjection(_userId, "Ana", "ana@example.com"), _users.Rows[_userId]);
    }

    [Fact]
    public async Task UserCreated_Redelivered_SendsExactlyOneEmail()
    {
        var message = new UserCreatedEvent(_userId, "Ana", "ana@example.com");

        await _sut.HandleAsync(message);
        await _sut.HandleAsync(message);
        await _sut.HandleAsync(message);

        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task UserCreated_Redelivered_StillRefreshesTheProjection()
    {
        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "old@example.com"));
        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "new@example.com"));

        Assert.Equal("new@example.com", _users.Rows[_userId].Email);
        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task PaymentApproved_SendsConfirmationToTheProjectedAddress()
    {
        await _users.UpsertAsync(new UserProjection(_userId, "Ana", "ana@example.com"));

        await _sut.HandleAsync(new PaymentProcessedEvent(_orderId, _userId, PaymentStatus.Approved));

        var sent = Assert.Single(_email.Sent);
        Assert.Equal("ana@example.com", sent.To);
        Assert.Equal("Your purchase is confirmed!", sent.Subject);
        Assert.Contains(_orderId.ToString(), sent.Body);

        var row = _notifications.Rows[$"payment-processed:{_orderId}"];
        Assert.Equal(NotificationType.PurchaseConfirmation, row.Type);
        Assert.Equal(_orderId, row.OrderId);
    }

    [Fact]
    public async Task PaymentRejected_SendsFailureNotice()
    {
        await _users.UpsertAsync(new UserProjection(_userId, "Ana", "ana@example.com"));

        await _sut.HandleAsync(new PaymentProcessedEvent(_orderId, _userId, PaymentStatus.Rejected));

        Assert.Equal("Payment failed", Assert.Single(_email.Sent).Subject);
        Assert.Equal(NotificationType.PaymentFailed, _notifications.Rows[$"payment-processed:{_orderId}"].Type);
    }

    [Fact]
    public async Task PaymentProcessed_Redelivered_SendsExactlyOneEmail()
    {
        await _users.UpsertAsync(new UserProjection(_userId, "Ana", "ana@example.com"));
        var message = new PaymentProcessedEvent(_orderId, _userId, PaymentStatus.Approved);

        await _sut.HandleAsync(message);
        await _sut.HandleAsync(message);

        Assert.Single(_email.Sent);
    }

    [Fact]
    public async Task PaymentProcessed_WithoutProjection_Throws_SoSqsRetriesInsteadOfDroppingIt()
    {
        // UserCreated and PaymentProcessed travel on separate queues with no ordering between
        // them. Throwing (retry, then DLQ) is what makes that race recoverable.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.HandleAsync(new PaymentProcessedEvent(_orderId, _userId, PaymentStatus.Approved)));

        Assert.Empty(_email.Sent);
        Assert.Empty(_notifications.Rows);
    }

    [Fact]
    public async Task ProviderReportsFailure_IsRecordedAsFailed()
    {
        _email.Result = () => new EmailSendResult(false, "req", "boom");

        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "ana@example.com"));

        var row = _notifications.Rows[$"user-created:{_userId}"];
        Assert.Equal(DeliveryStatus.Failed, row.Status);
        Assert.Equal("boom", row.ProviderResponsePayload);
    }

    [Fact]
    public async Task ProviderThrows_IsRecordedAsFailedAndNotRethrown()
    {
        // Rethrowing would make SQS retry into an already-claimed key, which skips it:
        // the failure must be recorded now, not lost.
        _email.Throws = new HttpRequestException("network down");

        await _sut.HandleAsync(new UserCreatedEvent(_userId, "Ana", "ana@example.com"));

        var row = _notifications.Rows[$"user-created:{_userId}"];
        Assert.Equal(DeliveryStatus.Failed, row.Status);
        Assert.Equal("network down", row.ProviderResponsePayload);
    }
}
