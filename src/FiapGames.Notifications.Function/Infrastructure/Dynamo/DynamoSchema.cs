using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace FiapGames.Notifications.Function.Infrastructure.Dynamo;

/// <summary>
/// The two tables of template.yaml as code, for DynamoDB Local: the local runner and the integration tests create them from
/// here. On AWS, CloudFormation creates them; keep this in step with template.yaml by hand.
/// </summary>
public static class DynamoSchema
{
    /// <summary>Creates the tables that do not exist yet. Safe to call repeatedly.</summary>
    public static async Task EnsureAsync(IAmazonDynamoDB client, DynamoTables tables, CancellationToken cancellationToken = default)
    {
        var existing = (await client.ListTablesAsync(cancellationToken)).TableNames;

        if (!existing.Contains(tables.Notifications))
        {
            await client.CreateTableAsync(new CreateTableRequest
            {
                TableName = tables.Notifications,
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
            }, cancellationToken);
        }

        if (!existing.Contains(tables.UserProjections))
        {
            await client.CreateTableAsync(new CreateTableRequest
            {
                TableName = tables.UserProjections,
                BillingMode = BillingMode.PAY_PER_REQUEST,
                AttributeDefinitions = [new("UserId", ScalarAttributeType.S)],
                KeySchema = [new("UserId", KeyType.HASH)]
            }, cancellationToken);
        }
    }
}
