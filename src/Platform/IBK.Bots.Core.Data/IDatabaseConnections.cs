using Npgsql;

namespace IBK.Bots.Core.Data;

/// <summary>
/// The three roles' connections (SECURITY §2, ARCHITECTURE §4): the application pool (<c>ibk_runtime</c>) lives as long as the
/// process; the owner (<c>ibk_owner</c>) and report (<c>ibk_reports_ro</c>) data sources are created for a job and disposed with it,
/// so no owner connection idles in a pool while the bot serves users.
/// </summary>
public interface IDatabaseConnections
{
    /// <summary><c>Database:App</c> — every runtime <see cref="Microsoft.EntityFrameworkCore.DbContext"/> and the readiness probe.</summary>
    NpgsqlDataSource Runtime { get; }

    /// <summary><c>Database:Migrations</c> — migrations, seeders, maintenance; dispose after the job.</summary>
    NpgsqlDataSource CreateOwner();

    /// <summary><c>Database:ReportsReadOnly</c> — report execution (part 19); dispose after the run.</summary>
    NpgsqlDataSource CreateReportsReadOnly();

    /// <summary>Host, port and database of a connection string, for messages (never the password).</summary>
    string Describe(string connectionString);
}
