using System.Net;
using FiapGames.Notifications.Function.Domain;
using FiapGames.Notifications.Function.Infrastructure.Email;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiapGames.Notifications.Function.Tests;

public class EmailSenderTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    [Fact]
    public async Task Console_sender_reports_success_with_the_message_in_the_payload()
    {
        var sender = new ConsoleEmailSender(NullLogger<ConsoleEmailSender>.Instance);

        var result = await sender.SendAsync("ana@example.com", "Hello", "<p>hi</p>");

        Assert.Equal(DeliveryChannel.Console, sender.Channel);
        Assert.True(result.Success);
        Assert.Contains("ana@example.com", result.RequestPayload);
        Assert.Contains("Hello", result.ResponsePayload);
    }

    [Fact]
    public async Task Resend_sender_posts_the_email_and_reports_success()
    {
        var handler = new StubHandler(HttpStatusCode.OK, "{\"id\":\"abc\"}");
        var sender = new ResendEmailSender(new HttpClient(handler) { BaseAddress = new Uri("https://api.resend.com/") }, "from@example.com");

        var result = await sender.SendAsync("to@example.com", "Subject", "<b>body</b>");

        Assert.Equal(DeliveryChannel.Resend, sender.Channel);
        Assert.True(result.Success);
        Assert.Equal("https://api.resend.com/emails", handler.Request!.RequestUri!.ToString());
        Assert.Contains("\"to\":[\"to@example.com\"]", handler.RequestBody);
        Assert.Contains("from@example.com", result.RequestPayload);
        Assert.Equal("{\"id\":\"abc\"}", result.ResponsePayload);
    }

    [Fact]
    public async Task Resend_sender_reports_a_rejected_email_as_a_failure_with_the_provider_body()
    {
        var handler = new StubHandler(HttpStatusCode.UnprocessableEntity, "{\"message\":\"invalid\"}");
        var sender = new ResendEmailSender(new HttpClient(handler) { BaseAddress = new Uri("https://api.resend.com/") }, "from@example.com");

        var result = await sender.SendAsync("bad", "s", "b");

        Assert.False(result.Success);
        Assert.Contains("invalid", result.ResponsePayload);
    }
}
