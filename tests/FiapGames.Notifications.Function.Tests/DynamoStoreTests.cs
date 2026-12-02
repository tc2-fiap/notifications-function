using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Function.Domain;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;
using Amazon.Runtime;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// Runs against DynamoDB Local (the real DynamoDB API, in a container) when
/// DYNAMODB_ENDPOINT is set, e.g. <c>docker run -p 8000:8000 amazon/dynamodb-local</c> and
/// <c>DYNAMODB_ENDPOINT=http://localhost:8000</c>. Without it these are skipped — every other
/// suite here is service-layer with no live dependency, and CI doesn't start one.
/// The conditional-put claim is the idempotency guarantee, so it is worth proving for real.
/// </summary>
public class DynamoStoreTests : IAsyncLifetime
{
    private static readonly string? Endpoint = Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");

    private readonly DynamoTables _tables = new($"notifications-{Guid.NewGuid():N}", $"users-{Guid.NewGuid():N}");
    private AmazonDynamoDBClient? _client;

    public async Task InitializeAsync()
    {
        if (Endpoint is null)
            return;

        _client = new AmazonDynamoDBClient(
            new BasicAWSCredentials("test", "test"),
            new AmazonDynamoDBConfig { ServiceURL = Endpoint, AuthenticationRegion = "us-east-1" });

        // Mirrors template.yaml's two tables. Keep in step with it by hand.
        await _client.CreateTableAsync(new CreateTableRequest
        {
            TableName = _tables.Notifications,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions =
            [
                new("DedupeKey", ScalarAttributeType.S),
                new("ListKey", ScalarAttributeType.S),
                new("CreatedAtUtc", ScalarAttributeType.S),
                new("OrderId", ScalarAttributeType.S)
            ],
            KeySchema = [new("DedupeKey", KeyType.HASH)],
            GlobalSecondaryIndexes =
            [
                new GlobalSecondaryIndex
                {
                    IndexName = DynamoTables.ByCreatedIndex,
                    KeySchema = [new("ListKey", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                },
                new GlobalSecondaryIndex
                {
                    IndexName = DynamoTables.ByOrderIndex,
                    KeySchema = [new("OrderId", KeyType.HASH), new("CreatedAtUtc", KeyType.RANGE)],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                }
            ]
        });

        await _client.CreateTableAsync(new CreateTableRequest
        {
            TableName = _tables.UserProjections,
            BillingMode = BillingMode.PAY_PER_REQUEST,
            AttributeDefinitions = [new("UserId", ScalarAttributeType.S)],
            KeySchema = [new("UserId", KeyType.HASH)]
        });
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        return Task.CompletedTask;
    }

    private DynamoNotificationStore Notifications() => new(_client!, _tables);

    [LiveDynamoFact]
    public async Task TryClaim_SucceedsOnlyOnceForTheSameKey()
    {
        var store = Notifications();
        var userId = Guid.NewGuid();

        var first = await store.TryClaimAsync(Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c"));
        var second = await store.TryClaimAsync(Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c"));

        Assert.True(first);
        Assert.False(second);
    }

    [LiveDynamoFact]
    public async Task TryClaim_UnderConcurrency_HasExactlyOneWinner()
    {
        var store = Notifications();
        var key = $"payment-processed:{Guid.NewGuid()}";

        var attempts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            store.TryClaimAsync(Notification.Claim(key, NotificationType.PurchaseConfirmation, Guid.NewGuid(), Guid.NewGuid(), "a@b.c"))));

        Assert.Equal(1, attempts.Count(won => won));
    }

    [LiveDynamoFact]
    public async Task Save_CompletesTheClaimedRowAndIsReadableByOrderAndByNewest()
    {
        var store = Notifications();
        var orderId = Guid.NewGuid();
        var notification = Notification.Claim($"payment-processed:{orderId}", NotificationType.PurchaseConfirmation, Guid.NewGuid(), orderId, "ana@example.com");
        await store.TryClaimAsync(notification);

        notification.Complete("Your purchase is confirmed!", "body", DeliveryChannel.Resend, DeliveryStatus.Sent, "req", "res");
        await store.SaveAsync(notification);

        var byOrder = await _client!.QueryAsync(new QueryRequest
        {
            TableName = _tables.Notifications,
            IndexName = DynamoTables.ByOrderIndex,
            KeyConditionExpression = "OrderId = :o",
            ExpressionAttributeValues = new() { [":o"] = new(orderId.ToString()) }
        });

        var item = Assert.Single(byOrder.Items);
        Assert.Equal("Sent", item["Status"].S);
        Assert.Equal("lambda", item["Source"].S);
        Assert.Equal("Resend", item["Channel"].S);
        Assert.Equal("req", item["ProviderRequestPayload"].S);

        var all = await _client.QueryAsync(new QueryRequest
        {
            TableName = _tables.Notifications,
            IndexName = DynamoTables.ByCreatedIndex,
            KeyConditionExpression = "ListKey = :k",
            ExpressionAttributeValues = new() { [":k"] = new(DynamoTables.ListPartition) },
            ScanIndexForward = false
        });
        Assert.Contains(all.Items, i => i["DedupeKey"].S == $"payment-processed:{orderId}");
    }

    [LiveDynamoFact]
    public async Task Welcome_WithNoOrder_IsAbsentFromTheByOrderIndex()
    {
        var store = Notifications();
        var userId = Guid.NewGuid();
        var welcome = Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c");

        Assert.True(await store.TryClaimAsync(welcome));

        var item = (await _client!.GetItemAsync(_tables.Notifications, new() { ["DedupeKey"] = new(welcome.DedupeKey) })).Item;
        Assert.False(item.ContainsKey("OrderId"));
    }

    [LiveDynamoFact]
    public async Task Save_WithoutAClaim_IsRefused()
    {
        var store = Notifications();
        var orphan = Notification.Claim($"user-created:{Guid.NewGuid()}", NotificationType.Welcome, Guid.NewGuid(), null, "a@b.c");

        await Assert.ThrowsAsync<ConditionalCheckFailedException>(() => store.SaveAsync(orphan));
    }

    [LiveDynamoFact]
    public async Task UserProjection_UpsertThenGet_RoundTripsAndLastWriteWins()
    {
        var store = new DynamoUserProjectionStore(_client!, _tables);
        var userId = Guid.NewGuid();

        Assert.Null(await store.GetAsync(userId));

        await store.UpsertAsync(new UserProjection(userId, "Ana", "old@example.com"));
        await store.UpsertAsync(new UserProjection(userId, "Ana", "new@example.com"));

        Assert.Equal(new UserProjection(userId, "Ana", "new@example.com"), await store.GetAsync(userId));
    }
}

/// <summary>A [Fact] that reports "skipped" instead of failing when no DynamoDB Local is configured.</summary>
public sealed class LiveDynamoFactAttribute : FactAttribute
{
    public LiveDynamoFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT") is null)
            Skip = "Set DYNAMODB_ENDPOINT (e.g. http://localhost:8000, DynamoDB Local) to run.";
    }
}
