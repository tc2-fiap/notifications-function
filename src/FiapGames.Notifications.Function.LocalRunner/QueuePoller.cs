using Amazon.Lambda.SQSEvents;
using Amazon.SQS;
using Amazon.SQS.Model;

namespace FiapGames.Notifications.Function.LocalRunner;

/// <summary>
/// What AWS does between SQS and a Lambda (the "event source mapping"), reduced to its essence: receive up to 10 messages,
/// hand them to the function as one <see cref="SQSEvent"/>, delete the ones it reports as handled and leave the rest on the
/// queue. A message left behind becomes visible again after the visibility timeout; after maxReceiveCount deliveries the queue's
/// redrive policy moves it to the dead-letter queue. The function code is the real one, unchanged.
/// </summary>
public sealed class QueuePoller(IAmazonSQS sqs, Function function, string queueUrl)
{
    /// <summary>One receive-and-handle cycle. Returns how many messages were received.</summary>
    public async Task<int> PollOnceAsync(int waitSeconds, CancellationToken cancellationToken)
    {
        var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
        {
            QueueUrl = queueUrl,
            MaxNumberOfMessages = 10,
            WaitTimeSeconds = waitSeconds
        }, cancellationToken);

        var messages = received.Messages ?? [];
        if (messages.Count == 0)
            return 0;

        var batch = new SQSEvent
        {
            Records = messages.Select(m => new SQSEvent.SQSMessage
            {
                MessageId = m.MessageId,
                ReceiptHandle = m.ReceiptHandle,
                Body = m.Body,
                EventSource = "aws:sqs"
            }).ToList()
        };

        var response = await function.HandleAsync(batch);
        var failed = response.BatchItemFailures.Select(f => f.ItemIdentifier).ToHashSet();

        foreach (var message in messages.Where(m => !failed.Contains(m.MessageId)))
            await sqs.DeleteMessageAsync(queueUrl, message.ReceiptHandle, cancellationToken);

        return messages.Count;
    }
}
