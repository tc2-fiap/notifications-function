using System.Text.Json;
using Amazon.Lambda.SQSEvents;
using FiapGames.Contracts;
using FiapGames.Notifications.Function.Domain;
using FiapGames.Notifications.Function.Handlers;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiapGames.Notifications.Function.Tests;

public class FunctionTests
{
    private readonly InMemoryNotificationStore _notifications = new();
    private readonly InMemoryUserProjectionStore _users = new();
    private readonly RecordingEmailSender _email = new();
    private readonly Function _sut;

    public FunctionTests() =>
        _sut = new Function(new NotificationProcessor(_notifications, _users, _email, NullLogger<NotificationProcessor>.Instance));

    private static SQSEvent.SQSMessage Message(string id, string body) => new() { MessageId = id, Body = body };

    private static string UserCreated(Guid userId, string name, string email) =>
        JsonSerializer.Serialize(new { type = "UserCreatedEvent", payload = new { userId, name, email } });

    private static string PaymentProcessed(Guid orderId, Guid userId, string status) =>
        JsonSerializer.Serialize(new { type = "PaymentProcessedEvent", payload = new { orderId, userId, status } });

    [Fact]
    public async Task ValidBatch_ProcessesEveryRecordAndReportsNoFailures()
    {
        var userId = Guid.NewGuid();
        var batch = new SQSEvent
        {
            Records =
            [
                Message("m1", UserCreated(userId, "Ana", "ana@example.com")),
                Message("m2", PaymentProcessed(Guid.NewGuid(), userId, "Approved"))
            ]
        };

        var response = await _sut.HandleAsync(batch);

        Assert.Empty(response.BatchItemFailures);
        Assert.Equal(2, _email.Sent.Count);
    }

    [Fact]
    public async Task OneBadRecord_FailsOnlyThatRecord()
    {
        // The reason for ReportBatchItemFailures: without it one poison message would make
        // SQS redeliver — and the function re-process — the whole batch of up to 10.
        var userId = Guid.NewGuid();
        var batch = new SQSEvent
        {
            Records =
            [
                Message("good-1", UserCreated(userId, "Ana", "ana@example.com")),
                Message("bad", "this is not json"),
                Message("good-2", PaymentProcessed(Guid.NewGuid(), userId, "Rejected"))
            ]
        };

        var response = await _sut.HandleAsync(batch);

        var failure = Assert.Single(response.BatchItemFailures);
        Assert.Equal("bad", failure.ItemIdentifier);
        Assert.Equal(2, _email.Sent.Count);
    }

    [Fact]
    public async Task UnknownMessageType_IsReportedAsAFailure()
    {
        var batch = new SQSEvent { Records = [Message("x", JsonSerializer.Serialize(new { type = "SomethingElse", payload = new { } }))] };

        var response = await _sut.HandleAsync(batch);

        Assert.Equal("x", Assert.Single(response.BatchItemFailures).ItemIdentifier);
    }

    [Fact]
    public async Task PaymentBeforeItsUserProjection_IsRetriedThenSucceeds()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var payment = Message("pay", PaymentProcessed(orderId, userId, "Approved"));

        var first = await _sut.HandleAsync(new SQSEvent { Records = [payment] });
        Assert.Equal("pay", Assert.Single(first.BatchItemFailures).ItemIdentifier);

        await _sut.HandleAsync(new SQSEvent { Records = [Message("u", UserCreated(userId, "Ana", "ana@example.com"))] });

        var retry = await _sut.HandleAsync(new SQSEvent { Records = [payment] });
        Assert.Empty(retry.BatchItemFailures);
        Assert.Equal(DeliveryStatus.Sent, _notifications.Rows[$"payment-processed:{orderId}"].Status);
    }

    [Fact]
    public async Task EnumArrivesAsString_AsTheBridgeSendsIt()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await _users.UpsertAsync(new UserProjection(userId, "Ana", "ana@example.com"));

        var response = await _sut.HandleAsync(new SQSEvent { Records = [Message("p", PaymentProcessed(orderId, userId, "Rejected"))] });

        Assert.Empty(response.BatchItemFailures);
        Assert.Equal(NotificationType.PaymentFailed, _notifications.Rows[$"payment-processed:{orderId}"].Type);
    }

    // These literal bodies are pinned identically in sqs-bridge's BridgeMessageContractTests:
    // that repo asserts it PRODUCES exactly this, this one asserts it CONSUMES exactly this.
    private const string BridgeUserCreatedBody =
        """{"type":"UserCreatedEvent","payload":{"userId":"7b0d1c7e-5f1a-4a54-9a64-0c3b3c6f0001","name":"Ana","email":"ana@example.com"}}""";

    private const string BridgePaymentProcessedBody =
        """{"type":"PaymentProcessedEvent","payload":{"orderId":"9c1f6b2a-3d4e-4f50-8a61-7b8c9d0e0002","userId":"7b0d1c7e-5f1a-4a54-9a64-0c3b3c6f0001","status":"Approved"}}""";

    [Fact]
    public async Task TheExactBodiesTheBridgeProduces_AreProcessedEndToEnd()
    {
        var response = await _sut.HandleAsync(new SQSEvent
        {
            Records = [Message("u", BridgeUserCreatedBody), Message("p", BridgePaymentProcessedBody)]
        });

        Assert.Empty(response.BatchItemFailures);
        Assert.Equal(2, _email.Sent.Count);
        Assert.Equal("Hi Ana, your account is ready.", _email.Sent[0].Body);
        Assert.Equal("Your purchase is confirmed!", _email.Sent[1].Subject);
        Assert.Equal("ana@example.com", _email.Sent[1].To);
    }
}
