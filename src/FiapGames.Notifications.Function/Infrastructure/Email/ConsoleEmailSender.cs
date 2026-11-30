using System.Text.Json;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;
using Microsoft.Extensions.Logging;

namespace FiapGames.Notifications.Function.Infrastructure.Email;

/// <summary>Default. Simulates outbound email by logging — it lands in CloudWatch Logs.</summary>
public sealed class ConsoleEmailSender : IEmailSender
{
    private readonly ILogger<ConsoleEmailSender> _logger;

    public ConsoleEmailSender(ILogger<ConsoleEmailSender> logger) => _logger = logger;

    public DeliveryChannel Channel => DeliveryChannel.Console;

    public Task<EmailSendResult> SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Simulated email to {Recipient}: {Subject}", to, subject);

        var payload = JsonSerializer.Serialize(new { channel = "console", to, subject, body });
        return Task.FromResult(new EmailSendResult(true, payload, payload));
    }
}
