using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiapGames.Notifications.Function.Contracts;

/// <summary>
/// What the cluster's sqs-bridge puts in each SQS message body: the original
/// event's type name plus its JSON. Not MassTransit's envelope — the function
/// has no MassTransit, and the bridge owns the translation.
/// </summary>
public sealed record BridgeMessage(string Type, JsonElement Payload)
{
    public const string UserCreated = "UserCreatedEvent";
    public const string PaymentProcessed = "PaymentProcessedEvent";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}
