using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Amazon.SQS;
using FiapGames.Notifications.Function;
using FiapGames.Notifications.Function.Infrastructure.Dynamo;
using FiapGames.Notifications.Function.LocalRunner;

// notifications-function outside AWS: ElasticMQ plays SQS, DynamoDB Local plays DynamoDB, and this process plays the Lambda
// service by feeding the queue's messages to the real Function. Everything comes from environment variables:
//   SQS_ENDPOINT, DYNAMODB_ENDPOINT          the local emulators (required)
//   NOTIFICATIONS_TABLE, USER_PROJECTIONS_TABLE, EMAIL_PROVIDER   read by the function itself, as on Lambda
//   SQS_QUEUE_NAME, SQS_DLQ_NAME, SQS_VISIBILITY_TIMEOUT, NOTIFICATION_SOURCE (default lambda-local), READY_FILE   optional (READY_FILE: touched once the queues and tables exist)
static string Required(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"Environment variable {name} is required.");

var sqsEndpoint = Required("SQS_ENDPOINT");
var dynamoEndpoint = Required("DYNAMODB_ENDPOINT");
var region = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-2";
var credentials = new BasicAWSCredentials(
    Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID") ?? "local",
    Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY") ?? "local");

using var sqs = new AmazonSQSClient(credentials, new AmazonSQSConfig { ServiceURL = sqsEndpoint, AuthenticationRegion = region });
using var dynamo = new AmazonDynamoDBClient(credentials, new AmazonDynamoDBConfig { ServiceURL = dynamoEndpoint, AuthenticationRegion = region });

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();

var tables = new DynamoTables(Required("NOTIFICATIONS_TABLE"), Required("USER_PROJECTIONS_TABLE"));

// The emulators may still be starting: retry until both answer, then create what template.yaml would have created.
string queueUrl;
while (true)
{
    try
    {
        await DynamoSchema.EnsureAsync(dynamo, tables, stop.Token);
        queueUrl = await LocalQueues.EnsureAsync(
            sqs,
            Environment.GetEnvironmentVariable("SQS_QUEUE_NAME") ?? "fiap-notifications",
            Environment.GetEnvironmentVariable("SQS_DLQ_NAME") ?? "fiap-notifications-dlq",
            int.TryParse(Environment.GetEnvironmentVariable("SQS_VISIBILITY_TIMEOUT"), out var vt) ? vt : 10,
            stop.Token);
        break;
    }
    catch (Exception ex) when (!stop.IsCancellationRequested)
    {
        Console.WriteLine($"waiting for the local SQS / DynamoDB: {ex.Message}");
        await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
    }
}

// Readiness signal for Kubernetes: the pod is only "ready" once the queue and the tables exist, so nothing is sent before.
File.WriteAllText(Environment.GetEnvironmentVariable("READY_FILE") ?? "/tmp/ready", "ok");
Console.WriteLine($"local notifications-function ready: queue {queueUrl}, tables {tables.Notifications} / {tables.UserProjections}");

// What the function writes in each row's Source: the local stand-in is told apart from the Lambda on AWS.
Environment.SetEnvironmentVariable("NOTIFICATION_SOURCE", Environment.GetEnvironmentVariable("NOTIFICATION_SOURCE") ?? DynamoNotificationStore.LambdaLocalSource);

var poller = new QueuePoller(sqs, new Function(), queueUrl);
while (!stop.IsCancellationRequested)
{
    try
    {
        await poller.PollOnceAsync(waitSeconds: 5, stop.Token);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested)
    {
        break;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"poll failed, retrying: {ex.Message}");
        await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
    }
}
