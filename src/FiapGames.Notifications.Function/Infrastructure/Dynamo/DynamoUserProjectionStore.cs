using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Infrastructure.Dynamo;

public sealed class DynamoUserProjectionStore : IUserProjectionStore
{
    private readonly IAmazonDynamoDB _dynamo;
    private readonly string _table;

    public DynamoUserProjectionStore(IAmazonDynamoDB dynamo, DynamoTables tables)
    {
        _dynamo = dynamo;
        _table = tables.UserProjections;
    }

    public async Task UpsertAsync(UserProjection user, CancellationToken cancellationToken = default)
    {
        await _dynamo.PutItemAsync(new PutItemRequest
        {
            TableName = _table,
            Item = new Dictionary<string, AttributeValue>
            {
                ["UserId"] = new(user.UserId.ToString()),
                ["Name"] = new(user.Name),
                ["Email"] = new(user.Email),
                ["UpdatedAtUtc"] = new(DateTime.UtcNow.ToString("O"))
            }
        }, cancellationToken);
    }

    public async Task<UserProjection?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var response = await _dynamo.GetItemAsync(new GetItemRequest
        {
            TableName = _table,
            Key = new Dictionary<string, AttributeValue> { ["UserId"] = new(userId.ToString()) },
            // The one read in the payment path: strongly consistent so a payment event
            // right behind its UserCreatedEvent never misses the projection it just wrote.
            ConsistentRead = true
        }, cancellationToken);

        if (response.Item is null || response.Item.Count == 0)
            return null;

        return new UserProjection(userId, response.Item["Name"].S, response.Item["Email"].S);
    }
}
