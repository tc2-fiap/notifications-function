using Amazon.DynamoDBv2;
using Amazon.Lambda.Core;
using Amazon.Lambda.SQSEvents;
using FiapGames.Contracts;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Contracts;
using FiapGames.Notifications.Function.Handlers;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;
using FiapGames.Notifications.Function.Infrastructure.Email;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Text.Json;

[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.SystemTextJson.DefaultLambdaJsonSerializer))]

namespace FiapGames.Notifications.Function;

public sealed class Function
{
    private readonly NotificationProcessor _processor;
    private readonly ILogger<Function> _logger;

    /// <summary>Lambda's entry point: one cold-start composition, reused across warm invocations.</summary>
    public Function() : this(Composition.Build()) { }

    public Function(NotificationProcessor processor, ILogger<Function>? logger = null)
    {
        _processor = processor;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<Function>.Instance;
    }

    private Function((NotificationProcessor Processor, ILogger<Function> Logger) composed) : this(composed.Processor, composed.Logger) { }

    /// <summary>
    /// SQS-triggered handler with partial batch response: a failing record is reported by
    /// MessageId and retried on its own (then dead-lettered), instead of failing — and
    /// re-sending — the whole batch of up to 10 messages.
    /// </summary>
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext? context = null)
    {
        var failures = new List<SQSBatchResponse.BatchItemFailure>();
        using var cts = new CancellationTokenSource();
        if (context is not null && context.RemainingTime > TimeSpan.FromSeconds(2))
            cts.CancelAfter(context.RemainingTime - TimeSpan.FromSeconds(2));

        foreach (var record in sqsEvent.Records)
        {
            try
            {
                await ProcessRecordAsync(record, cts.Token);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Record {MessageId} failed and will be retried", record.MessageId);
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = record.MessageId });
            }
        }

        return new SQSBatchResponse { BatchItemFailures = failures };
    }

    private async Task ProcessRecordAsync(SQSEvent.SQSMessage record, CancellationToken cancellationToken)
    {
        var message = JsonSerializer.Deserialize<BridgeMessage>(record.Body, BridgeMessage.Json)
            ?? throw new InvalidOperationException("Empty SQS body.");

        switch (message.Type)
        {
            case BridgeMessage.UserCreated:
                var user = message.Payload.Deserialize<UserCreatedEvent>(BridgeMessage.Json)
                    ?? throw new InvalidOperationException("UserCreatedEvent payload was null.");
                await _processor.HandleAsync(user, cancellationToken);
                break;

            case BridgeMessage.PaymentProcessed:
                var payment = message.Payload.Deserialize<PaymentProcessedEvent>(BridgeMessage.Json)
                    ?? throw new InvalidOperationException("PaymentProcessedEvent payload was null.");
                await _processor.HandleAsync(payment, cancellationToken);
                break;

            default:
                // A type this function doesn't know is a bridge/function version skew, not a
                // transient fault: failing it routes it to the DLQ where it can be inspected.
                throw new InvalidOperationException($"Unknown message type '{message.Type}'.");
        }
    }
}

/// <summary>Cold-start wiring from environment variables set by the SAM template.</summary>
internal static class Composition
{
    public static (NotificationProcessor, ILogger<Function>) Build()
    {
        // Not disposed on purpose: the handlers log through it for the process lifetime.
        var factory = LoggerFactory.Create(b => b.AddJsonConsole().SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Information));

        var tables = new DynamoTables(
            Required("NOTIFICATIONS_TABLE"),
            Required("USER_PROJECTIONS_TABLE"));

        // DYNAMODB_ENDPOINT points at DynamoDB Local when the function runs outside AWS (the local runner); unset on Lambda.
        var dynamoEndpoint = Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");
        var dynamo = string.IsNullOrWhiteSpace(dynamoEndpoint)
            ? new AmazonDynamoDBClient()
            : new AmazonDynamoDBClient(
                // The emulator ignores credentials, but the SDK refuses to call without any (there is no IAM role off AWS).
                new Amazon.Runtime.BasicAWSCredentials(
                    Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID") ?? "local",
                    Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY") ?? "local"),
                new AmazonDynamoDBConfig
            {
                ServiceURL = dynamoEndpoint,
                AuthenticationRegion = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-2"
            });

        IEmailSender email = (Environment.GetEnvironmentVariable("EMAIL_PROVIDER") ?? "console").ToLowerInvariant() switch
        {
            "resend" => CreateResend(),
            _ => new ConsoleEmailSender(factory.CreateLogger<ConsoleEmailSender>())
        };

        var processor = new NotificationProcessor(
            new DynamoNotificationStore(dynamo, tables, Environment.GetEnvironmentVariable("NOTIFICATION_SOURCE") is { Length: > 0 } source ? source : DynamoNotificationStore.LambdaSource),
            new DynamoUserProjectionStore(dynamo, tables),
            email,
            factory.CreateLogger<NotificationProcessor>());

        return (processor, factory.CreateLogger<Function>());
    }

    private static ResendEmailSender CreateResend()
    {
        var http = new HttpClient { BaseAddress = new Uri("https://api.resend.com/"), Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Required("RESEND_API_KEY"));
        return new ResendEmailSender(http, Environment.GetEnvironmentVariable("RESEND_FROM_ADDRESS") ?? "onboarding@resend.dev");
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Environment variable {name} is required.");
}
