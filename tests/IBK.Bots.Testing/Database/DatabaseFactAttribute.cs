using Xunit;

namespace IBK.Bots.Testing.Database;

/// <summary>
/// A test that needs PostgreSQL. It runs when Docker is available (Testcontainers) or <c>IBK_TEST_DATABASE</c> names a server,
/// and is skipped with the reason otherwise (plan/04 §8: never silently passing).
/// </summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (!PostgresTestServer.IsAvailable)
        {
            Skip = PostgresTestServer.UnavailableReason;
        }
    }
}

/// <summary>Data-driven variant of <see cref="DatabaseFactAttribute"/>.</summary>
public sealed class DatabaseTheoryAttribute : TheoryAttribute
{
    public DatabaseTheoryAttribute()
    {
        if (!PostgresTestServer.IsAvailable)
        {
            Skip = PostgresTestServer.UnavailableReason;
        }
    }
}
