namespace FiapGames.Notifications.Function.Infrastructure.Dynamo;

/// <summary>Table and index names. Values come from the SAM template via environment variables.</summary>
public sealed record DynamoTables(string Notifications, string UserProjections)
{
    public const string ByCreatedIndex = "by-created";
    public const string ByOrderIndex = "by-order";

    /// <summary>
    /// Constant partition value for the by-created index: it lets "all notifications,
    /// newest first" be one Query. A single hot partition is fine at this system's
    /// volume and is the price of listing without a Scan (notes.md, Phase 3).
    /// </summary>
    public const string ListPartition = "ALL";
}
