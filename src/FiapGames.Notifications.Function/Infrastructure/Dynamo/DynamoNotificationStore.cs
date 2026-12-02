using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Infrastructure.Dynamo;

public sealed class DynamoNotificationStore : INotificationStore
{
    /// <summary>Processed by the function on AWS (Lambda, SQS and DynamoDB in the account).</summary>
    public const string LambdaSource = "lambda";

    /// <summary>Processed by the same function on the local stand-in (the runner, with ElasticMQ and DynamoDB Local).</summary>
    public const string LambdaLocalSource = "lambda-local";

    private readonly IAmazonDynamoDB _dynamo;
    private readonly string _table;
    private readonly string _source;

    /// <param name="source">Which processor wrote the row. notifications-api shows it next to every notification, so an
    /// operator can tell a Lambda on AWS from the local one, and both from the cluster's own processing.</param>
    public DynamoNotificationStore(IAmazonDynamoDB dynamo, DynamoTables tables, string source = LambdaSource)
    {
        _dynamo = dynamo;
        _table = tables.Notifications;
        _source = source is LambdaSource or LambdaLocalSource
            ? source
            : throw new ArgumentException($"source must be '{LambdaSource}' or '{LambdaLocalSource}' (got '{source}').", nameof(source));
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
    internal Dictionary<string, AttributeValue> ToItem(Notification n)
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
            ["Source"] = new(_source),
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
