using Xunit;

namespace FlowPilot.Tests.Support;

internal static class PostgresTestEnvironment
{
    public const string ConnectionStringVariable = "FLOWPILOT_TEST_POSTGRES";

    public static string? SkipReason =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringVariable))
            ? $"{ConnectionStringVariable} is required."
            : null;

    public static string RequireConnectionString()
    {
        var value = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"{ConnectionStringVariable} is required.")
            : value;
    }
}

internal sealed class PostgresRequiredFactAttribute : FactAttribute
{
    public PostgresRequiredFactAttribute()
    {
        Skip = PostgresTestEnvironment.SkipReason;
    }
}

internal sealed class PostgresRequiredTheoryAttribute : TheoryAttribute
{
    public PostgresRequiredTheoryAttribute()
    {
        Skip = PostgresTestEnvironment.SkipReason;
    }
}
