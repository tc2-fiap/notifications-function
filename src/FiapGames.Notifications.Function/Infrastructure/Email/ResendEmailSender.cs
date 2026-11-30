using System.Net.Http.Json;
using System.Text.Json;
using FiapGames.Notifications.Function.Abstractions;
using FiapGames.Notifications.Function.Domain;

namespace FiapGames.Notifications.Function.Infrastructure.Email;

/// <summary>Real delivery via Resend's REST API — a plain HttpClient POST, same as the container version.</summary>
public sealed class ResendEmailSender : IEmailSender
{
    private readonly HttpClient _httpClient;
    private readonly string _fromAddress;

    public ResendEmailSender(HttpClient httpClient, string fromAddress)
    {
        _httpClient = httpClient;
        _fromAddress = fromAddress;
    }

    public DeliveryChannel Channel => DeliveryChannel.Resend;

    public async Task<EmailSendResult> SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        var request = new { from = _fromAddress, to = new[] { to }, subject, html = body };
        var requestPayload = JsonSerializer.Serialize(request);

        using var response = await _httpClient.PostAsJsonAsync("emails", request, cancellationToken);
        var responsePayload = await response.Content.ReadAsStringAsync(cancellationToken);

        return new EmailSendResult(response.IsSuccessStatusCode, requestPayload, responsePayload);
    }
}
