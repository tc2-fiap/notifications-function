using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Infrastructure.Dynamo;

public sealed class DynamoNotificationStore : INotificationStore
{
    /// <summary>Which processor wrote the row. notifications-api shows it next to every notification, so an operator can tell a Lambda-processed one from one the cluster processed itself.</summary>
    public const string NotificationSource = "lambda";

    private readonly IAmazonDynamoDB _dynamo;
    private readonly string _table;

    public DynamoNotificationStore(IAmazonDynamoDB dynamo, DynamoTables tables)
    {
        _dynamo = dynamo;
        _table = tables.Notifications;
    }

    public async Task<bool> TryClaimAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        try
        {
            await _dynamo.PutItemAsync(new PutItemRequest
            {
                TableName = _table,
                Item = ToItem(notification),
                // The claim: succeeds for exactly one writer per DedupeKey, no matter
                // how many times SQS redelivers or how many Lambda instances race.
                ConditionExpression = "attribute_not_exists(DedupeKey)"
            }, cancellationToken);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public async Task SaveAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        await _dynamo.PutItemAsync(new PutItemRequest
        {
            TableName = _table,
            Item = ToItem(notification),
            // Only ever completes a row this invocation claimed.
            ConditionExpression = "attribute_exists(DedupeKey)"
        }, cancellationToken);
    }

    /// <summary>
    /// The on-disk shape notifications-api's read-only API depends on — change it in
    /// both repos or in neither. CreatedAtUtc is ISO-8601 UTC so it sorts lexicographically.
    /// </summary>
    internal static Dictionary<string, AttributeValue> ToItem(Notification n)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["DedupeKey"] = new(n.DedupeKey),
            ["Id"] = new(n.Id.ToString()),
            ["Type"] = new(n.Type.ToString()),
            ["UserId"] = new(n.UserId.ToString()),
            ["Recipient"] = new(n.Recipient),
            ["Subject"] = new(n.Subject),
            ["Body"] = new(n.Body),
            ["Channel"] = new(n.Channel.ToString()),
            ["Status"] = new(n.Status.ToString()),
            ["Source"] = new(NotificationSource),
            ["CreatedAtUtc"] = new(n.CreatedAtUtc.ToString("O")),
            ["ListKey"] = new(DynamoTables.ListPartition)
        };

        // DynamoDB rejects empty-string key attributes and cannot index a missing one:
        // OrderId is simply absent for Welcome, which also keeps it out of by-order.
        if (n.OrderId is { } orderId)
            item["OrderId"] = new(orderId.ToString());
        if (n.ProviderRequestPayload is not null)
            item["ProviderRequestPayload"] = new(n.ProviderRequestPayload);
        if (n.ProviderResponsePayload is not null)
            item["ProviderResponsePayload"] = new(n.ProviderResponsePayload);

        return item;
    }
}
