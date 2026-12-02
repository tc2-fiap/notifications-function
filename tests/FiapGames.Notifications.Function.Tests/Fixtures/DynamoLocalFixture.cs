using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace FiapGames.Notifications.Function.Tests;

/// <summary>
/// DynamoDB Local (the real DynamoDB API, in memory) started once for the collection. If DYNAMODB_ENDPOINT is set, that one
/// is used instead (CI, or a developer's own). Without Docker the tests are skipped with the reason, never silently passed.
/// </summary>
public sealed class DynamoLocalFixture : IAsyncLifetime
{
    private IContainer? _container;

    public string? UnavailableReason { get; private set; }

    public string Endpoint { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("DYNAMODB_ENDPOINT");
        if (!string.IsNullOrWhiteSpace(external))
        {
            Endpoint = external;
            return;
        }

        try
        {
            _container = new ContainerBuilder()
                .WithImage("amazon/dynamodb-local:latest")
                .WithPortBinding(8000, true)
                .WithCommand("-jar", "DynamoDBLocal.jar", "-inMemory", "-sharedDb")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(8000))
                .Build();
            await _container.StartAsync();
            Endpoint = $"http://{_container.Hostname}:{_container.GetMappedPublicPort(8000)}";
        }
        catch (Exception ex)
        {
            UnavailableReason = "Docker/DynamoDB Local is not available for the integration tests: " + ex.Message;
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public void SkipIfUnavailable() => Skip.If(UnavailableReason is not null, UnavailableReason);
}

[CollectionDefinition(Name)]
public sealed class DynamoLocalCollection : ICollectionFixture<DynamoLocalFixture>
{
    public const string Name = "dynamodb-local";
}
