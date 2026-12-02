using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.Lambda.SQSEvents;
using Amazon.Runtime;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// The default constructor (what Lambda calls) against DynamoDB Local, with no AWS credentials in the environment: the way the
/// local runner starts it. It catches wiring the injected-client tests cannot, such as the client having no credentials.
/// </summary>
[Collection("environment")]
[Trait("Category", "Integration")]
public class CompositionLocalTests(DynamoLocalFixture dynamo) : IClassFixture<DynamoLocalFixture>
{
    [SkippableTheory]
    [InlineData(null, "lambda")]
    [InlineData("lambda-local", "lambda-local")]
    public async Task The_default_constructor_writes_to_DynamoDB_Local_without_AWS_credentials(string? configuredSource, string expectedSource)
    {
        dynamo.SkipIfUnavailable();
        var tables = new DynamoTables($"n-{Guid.NewGuid():N}", $"u-{Guid.NewGuid():N}");
        using var admin = new AmazonDynamoDBClient(new BasicAWSCredentials("local", "local"), // same identity and region as the function: without -sharedDb (the CI service container) DynamoDB Local keeps one database per access key and region
            new AmazonDynamoDBConfig { ServiceURL = dynamo.Endpoint, AuthenticationRegion = "us-east-2" });
        await DynamoSchema.EnsureAsync(admin, tables);

        var names = new[] { "NOTIFICATIONS_TABLE", "USER_PROJECTIONS_TABLE", "DYNAMODB_ENDPOINT", "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_REGION", "NOTIFICATION_SOURCE" };
        var saved = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("NOTIFICATIONS_TABLE", tables.Notifications);
            Environment.SetEnvironmentVariable("USER_PROJECTIONS_TABLE", tables.UserProjections);
            Environment.SetEnvironmentVariable("DYNAMODB_ENDPOINT", dynamo.Endpoint);
            Environment.SetEnvironmentVariable("AWS_ACCESS_KEY_ID", null);
            Environment.SetEnvironmentVariable("AWS_SECRET_ACCESS_KEY", null);
            Environment.SetEnvironmentVariable("AWS_REGION", "us-east-2");
            Environment.SetEnvironmentVariable("NOTIFICATION_SOURCE", configuredSource);

            var userId = Guid.NewGuid();
            var response = await new Function().HandleAsync(new SQSEvent
            {
                Records =
                [
                    new SQSEvent.SQSMessage
                    {
                        MessageId = "m1",
                        Body = JsonSerializer.Serialize(new { type = "UserCreatedEvent", payload = new { userId, name = "Ana", email = "ana@example.com" } })
                    }
                ]
            });

            Assert.Empty(response.BatchItemFailures);
            var row = await admin.GetItemAsync(tables.Notifications, new() { ["DedupeKey"] = new() { S = $"user-created:{userId}" } });
            Assert.True(row.IsItemSet);
            Assert.Equal(expectedSource, row.Item["Source"].S);
        }
        finally
        {
            foreach (var (n, v) in saved) Environment.SetEnvironmentVariable(n, v);
        }
    }
}
