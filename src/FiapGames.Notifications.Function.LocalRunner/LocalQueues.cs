using Amazon.SQS;
using Amazon.SQS.Model;

namespace FiapGames.Notifications.Function.LocalRunner;

/// <summary>The two queues of template.yaml (work queue + dead-letter queue with a redrive policy), created on the local SQS.</summary>
public static class LocalQueues
{
    public const int MaxReceiveCount = 5;

    /// <summary>Creates both queues if they are missing and returns the work queue's URL.</summary>
    public static async Task<string> EnsureAsync(IAmazonSQS sqs, string queueName, string deadLetterName, int visibilityTimeoutSeconds, CancellationToken cancellationToken = default)
    {
        var dlqUrl = (await sqs.CreateQueueAsync(deadLetterName, cancellationToken)).QueueUrl;
        var dlqArn = (await sqs.GetQueueAttributesAsync(dlqUrl, ["QueueArn"], cancellationToken)).Attributes["QueueArn"];

        var created = await sqs.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = queueName,
            Attributes = new Dictionary<string, string>
            {
                ["VisibilityTimeout"] = visibilityTimeoutSeconds.ToString(),
                ["RedrivePolicy"] = $"{{\"deadLetterTargetArn\":\"{dlqArn}\",\"maxReceiveCount\":\"{MaxReceiveCount}\"}}"
            }
        }, cancellationToken);

        return created.QueueUrl;
    }
}
