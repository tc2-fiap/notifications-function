using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Function.Domain;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;
using Amazon.Runtime;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// Runs against DynamoDB Local (the real DynamoDB API) started by <see cref="DynamoLocalFixture"/> through Testcontainers,
/// or against the one named by DYNAMODB_ENDPOINT. Without Docker they are skipped with a message.
/// The conditional-put claim is the idempotency guarantee, so it is worth proving for real.
/// </summary>
[Collection(DynamoLocalCollection.Name)]
[Trait("Category", "Integration")]
public class DynamoStoreTests(DynamoLocalFixture dynamo) : IAsyncLifetime
{

    private readonly DynamoTables _tables = new($"notifications-{Guid.NewGuid():N}", $"users-{Guid.NewGuid():N}");
    private AmazonDynamoDBClient? _client;

    public async Task InitializeAsync()
    {
        if (dynamo.UnavailableReason is not null)
            return;

        _client = new AmazonDynamoDBClient(
            new BasicAWSCredentials("test", "test"),
            new AmazonDynamoDBConfig { ServiceURL = dynamo.Endpoint, AuthenticationRegion = "us-east-1" });

        await DynamoSchema.EnsureAsync(_client, _tables);
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        return Task.CompletedTask;
    }

    private DynamoNotificationStore Notifications() => new(_client!, _tables);

    [SkippableFact]
    public async Task The_source_is_written_as_configured()
    {
        dynamo.SkipIfUnavailable();
        var store = new DynamoNotificationStore(_client!, _tables, DynamoNotificationStore.LambdaLocalSource);
        var userId = Guid.NewGuid();

        await store.TryClaimAsync(Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c"));

        var row = await _client!.GetItemAsync(_tables.Notifications, new() { ["DedupeKey"] = new($"user-created:{userId}") });
        Assert.Equal("lambda-local", row.Item["Source"].S);
    }

    [Fact]
    public void An_unknown_source_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new DynamoNotificationStore(new AmazonDynamoDBClient(new BasicAWSCredentials("a", "b"), new AmazonDynamoDBConfig { ServiceURL = "http://localhost:1" }), _tables, "somewhere"));
    }

    [SkippableFact]
    public async Task TryClaim_SucceedsOnlyOnceForTheSameKey()
    {
        dynamo.SkipIfUnavailable();
        var store = Notifications();
        var userId = Guid.NewGuid();

        var first = await store.TryClaimAsync(Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c"));
        var second = await store.TryClaimAsync(Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c"));

        Assert.True(first);
        Assert.False(second);
    }

    [SkippableFact]
    public async Task TryClaim_UnderConcurrency_HasExactlyOneWinner()
    {
        dynamo.SkipIfUnavailable();
        var store = Notifications();
        var key = $"payment-processed:{Guid.NewGuid()}";

        var attempts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            store.TryClaimAsync(Notification.Claim(key, NotificationType.PurchaseConfirmation, Guid.NewGuid(), Guid.NewGuid(), "a@b.c"))));

        Assert.Equal(1, attempts.Count(won => won));
    }

    [SkippableFact]
    public async Task Save_CompletesTheClaimedRowAndIsReadableByOrderAndByNewest()
    {
        dynamo.SkipIfUnavailable();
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

    [SkippableFact]
    public async Task Welcome_WithNoOrder_IsAbsentFromTheByOrderIndex()
    {
        dynamo.SkipIfUnavailable();
        var store = Notifications();
        var userId = Guid.NewGuid();
        var welcome = Notification.Claim($"user-created:{userId}", NotificationType.Welcome, userId, null, "a@b.c");

        Assert.True(await store.TryClaimAsync(welcome));

        var item = (await _client!.GetItemAsync(_tables.Notifications, new() { ["DedupeKey"] = new(welcome.DedupeKey) })).Item;
        Assert.False(item.ContainsKey("OrderId"));
    }

    [SkippableFact]
    public async Task Save_WithoutAClaim_IsRefused()
    {
        dynamo.SkipIfUnavailable();
        var store = Notifications();
        var orphan = Notification.Claim($"user-created:{Guid.NewGuid()}", NotificationType.Welcome, Guid.NewGuid(), null, "a@b.c");

        await Assert.ThrowsAsync<ConditionalCheckFailedException>(() => store.SaveAsync(orphan));
    }

    [SkippableFact]
    public async Task UserProjection_UpsertThenGet_RoundTripsAndLastWriteWins()
    {
        dynamo.SkipIfUnavailable();
        var store = new DynamoUserProjectionStore(_client!, _tables);
        var userId = Guid.NewGuid();

        Assert.Null(await store.GetAsync(userId));

        await store.UpsertAsync(new UserProjection(userId, "Ana", "old@example.com"));
        await store.UpsertAsync(new UserProjection(userId, "Ana", "new@example.com"));

        Assert.Equal(new UserProjection(userId, "Ana", "new@example.com"), await store.GetAsync(userId));
    }
}
