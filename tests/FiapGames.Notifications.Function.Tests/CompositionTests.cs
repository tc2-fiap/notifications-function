namespace FiapGames.Notifications.Function.Tests;

/// <summary>The cold-start wiring reads environment variables; these tests set and restore them, so they run serially.</summary>
[Collection("environment")]
public class CompositionTests
{
    private static void WithEnvironment(Dictionary<string, string?> values, Action act)
    {
        var saved = values.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (k, v) in values) Environment.SetEnvironmentVariable(k, v);
            act();
        }
        finally
        {
            foreach (var (k, v) in saved) Environment.SetEnvironmentVariable(k, v);
        }
    }

    private static Dictionary<string, string?> Base() => new()
    {
        ["NOTIFICATIONS_TABLE"] = "notifications", ["USER_PROJECTIONS_TABLE"] = "users",
        ["AWS_REGION"] = "us-east-2", ["EMAIL_PROVIDER"] = null, ["RESEND_API_KEY"] = null
    };

    [Fact]
    public void The_default_constructor_builds_with_the_console_email_provider()
    {
        WithEnvironment(Base(), () => Assert.NotNull(new Function()));
    }

    [Fact]
    public void The_resend_provider_needs_an_api_key()
    {
        var env = Base(); env["EMAIL_PROVIDER"] = "resend";

        WithEnvironment(env, () => Assert.Throws<InvalidOperationException>(() => new Function()));
    }

    [Fact]
    public void The_resend_provider_builds_when_the_key_is_set()
    {
        var env = Base(); env["EMAIL_PROVIDER"] = "Resend"; env["RESEND_API_KEY"] = "re_test";

        WithEnvironment(env, () => Assert.NotNull(new Function()));
    }

    [Fact]
    public void A_missing_table_name_fails_at_cold_start_with_its_name()
    {
        var env = Base(); env["NOTIFICATIONS_TABLE"] = null;

        WithEnvironment(env, () =>
        {
            var ex = Assert.Throws<InvalidOperationException>(() => new Function());
            Assert.Contains("NOTIFICATIONS_TABLE", ex.Message);
        });
    }
}
