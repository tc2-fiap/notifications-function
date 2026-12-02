using Amazon.Runtime;
using Amazon.SQS;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// An SQS-compatible emulator (ElasticMQ) started once for the collection, or the one named by SQS_ENDPOINT. Without Docker the
/// tests are skipped with the reason, never silently passed. Real SQS is covered by the AWS smoke run (notes.md 104).
/// </summary>
public sealed class ElasticMqFixture : IAsyncLifetime
{
    private IContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Endpoint { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("SQS_ENDPOINT");
        if (!string.IsNullOrWhiteSpace(external))
        {
            Endpoint = external.TrimEnd('/');
            return;
        }

        try
        {
            _container = new ContainerBuilder()
                .WithImage("softwaremill/elasticmq-native:latest")
                .WithPortBinding(9324, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(9324))
                .Build();
            await _container.StartAsync();
            Endpoint = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(9324)}";
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/ElasticMQ is not available for the integration tests: " + ex.Message;
        }
    }

    public AmazonSQSClient NewClient() =>
        new(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig { ServiceURL = Endpoint, AuthenticationRegion = "us-east-1" });

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}
