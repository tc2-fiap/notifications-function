using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using FiapGames.Notifications.Function.Handlers;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;
using FiapGames.Notifications.Function.LocalRunner;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// The local runner against ElasticMQ (SQS) and DynamoDB Local, both started through Testcontainers: a good message becomes
/// a row in DynamoDB and leaves the queue; a message the function cannot handle goes back to the queue and, after the
/// redrive limit, lands in the dead-letter queue, which is what the SQS event source mapping does on AWS.
/// </summary>
[Collection("local-aws")]
[Trait("Category", "Integration")]
public class LocalRunnerTests(DynamoLocalFixture dynamo, ElasticMqFixture elasticMq) : IAsyncLifetime
{
    private readonly DynamoTables _tables = new($"notifications-{Guid.NewGuid():N}", $"users-{Guid.NewGuid():N}");
    private AmazonDynamoDBClient? _dynamo;
    private AmazonSQSClient? _sqs;
    private string _queueUrl = string.Empty;
    private string _dlqUrl = string.Empty;
    private QueuePoller? _poller;

    public async Task InitializeAsync()
    {
        if (dynamo.UnavailableReason is not null || elasticMq.UnavailableReason is not null)
            return;

        var credentials = new BasicAWSCredentials("test", "test");
        _dynamo = new AmazonDynamoDBClient(credentials, new AmazonDynamoDBConfig { ServiceURL = dynamo.Endpoint, AuthenticationRegion = "us-east-1" });
        _sqs = elasticMq.NewClient();

        await DynamoSchema.EnsureAsync(_dynamo, _tables);
        var name = $"queue-{Guid.NewGuid():N}";
        _queueUrl = await LocalQueues.EnsureAsync(_sqs, name, name + "-dlq", visibilityTimeoutSeconds: 1);
        _dlqUrl = (await _sqs.GetQueueUrlAsync(name + "-dlq")).QueueUrl;

        var processor = new NotificationProcessor(
            new DynamoNotificationStore(_dynamo, _tables),
            new DynamoUserProjectionStore(_dynamo, _tables),
            new RecordingEmailSender(),
            NullLogger<NotificationProcessor>.Instance);
        _poller = new QueuePoller(_sqs, new Function(processor), _queueUrl);
    }

    public Task DisposeAsync()
    {
        _dynamo?.Dispose();
        _sqs?.Dispose();
        return Task.CompletedTask;
    }

    private void SkipIfUnavailable()
    {
        dynamo.SkipIfUnavailable();
        elasticMq.SkipIfUnavailable();
    }

    private async Task<int> CountAsync(string queueUrl)
    {
        var a = await _sqs!.GetQueueAttributesAsync(queueUrl, ["ApproximateNumberOfMessages", "ApproximateNumberOfMessagesNotVisible"]);
        return a.ApproximateNumberOfMessages + a.ApproximateNumberOfMessagesNotVisible;
    }

    [SkippableFact]
    public async Task A_good_message_is_handled_and_removed_from_the_queue()
    {
        SkipIfUnavailable();
        var userId = Guid.NewGuid();
        await _sqs!.SendMessageAsync(_queueUrl, JsonSerializer.Serialize(new
        {
            type = "UserCreatedEvent",
            payload = new { userId, name = "Ana", email = "ana@example.com" }
        }));

        var received = await _poller!.PollOnceAsync(waitSeconds: 2, CancellationToken.None);

        Assert.Equal(1, received);
        Assert.Equal(0, await CountAsync(_queueUrl));
        var row = await _dynamo!.GetItemAsync(_tables.Notifications, new() { ["DedupeKey"] = new() { S = $"user-created:{userId}" } });
        Assert.True(row.IsItemSet);
    }

    [SkippableFact]
    public async Task A_message_the_function_cannot_handle_ends_in_the_dead_letter_queue()
    {
        SkipIfUnavailable();
        await _sqs!.SendMessageAsync(_queueUrl, JsonSerializer.Serialize(new { type = "SomethingElse", payload = new { } }));

        for (var i = 0; i < LocalQueues.MaxReceiveCount + 2; i++)
        {
            await _poller!.PollOnceAsync(waitSeconds: 1, CancellationToken.None);
            await Task.Delay(1200); // wait out the 1 s visibility timeout so the message comes back
        }

        Assert.Equal(1, await CountAsync(_dlqUrl));
        Assert.Equal(0, await CountAsync(_queueUrl));
    }

    [SkippableFact]
    public async Task An_empty_queue_receives_nothing()
    {
        SkipIfUnavailable();

        Assert.Equal(0, await _poller!.PollOnceAsync(waitSeconds: 1, CancellationToken.None));
    }

    [SkippableFact]
    public async Task The_queues_are_created_idempotently()
    {
        SkipIfUnavailable();
        var name = $"again-{Guid.NewGuid():N}";

        var first = await LocalQueues.EnsureAsync(_sqs!, name, name + "-dlq", 5);
        var second = await LocalQueues.EnsureAsync(_sqs!, name, name + "-dlq", 5);

        Assert.Equal(first, second);
    }
}

[CollectionDefinition("local-aws")]
public sealed class LocalAwsCollection : ICollectionFixture<DynamoLocalFixture>, ICollectionFixture<ElasticMqFixture>;
