using System.Diagnostics;
using System.Net.Sockets;
using IBK.Bots.Core.Data.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// The start-sequence step "migrate" (ARCHITECTURE §2, plan/04 §5): open the owner connection → <c>pg_advisory_lock</c> →
/// every registered context in <see cref="IMigratableContext.Order"/> (pending migrations logged, then applied) → missing roles
/// created → grants (re)applied → seeders → lock released. One process migrates at a time; a second one (another replica, or
/// <c>--migrate-only</c>) waits on the lock and then finds nothing pending. Any failure surfaces as
/// <see cref="DatabaseStartupException"/> (exit code 2); EF applies each migration in its own transaction, so an interrupted run
/// leaves the database consistent and the next start completes it.
/// </summary>
public sealed partial class DatabaseMigrator(
    IServiceProvider services,
    IDatabaseConnections connections,
    IEnumerable<MigratableContextRegistration> contexts,
    IEnumerable<IDataSeeder> seeders,
    MigrationState state,
    ILogger<DatabaseMigrator> logger)
{
    /// <summary>The advisory lock key: <c>hashtext('ibk_migrations')</c>, session-scoped, held on one dedicated connection.</summary>
    public const string LockName = "ibk_migrations";

    private readonly MigratableContextRegistration[] _contexts = [.. contexts.OrderBy(static context => context.Order)];

    private readonly IDataSeeder[] _seeders = [.. seeders.OrderBy(static seeder => seeder.Order)];

    /// <summary>Migrations, roles, grants and seeders under the lock; the normal start path.</summary>
    public async Task<MigrationRunResult> RunAsync(CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        await using NpgsqlDataSource owner = connections.CreateOwner();
        try
        {
            await using NpgsqlConnection lockConnection = await OpenAsync(owner, cancellationToken);
            bool waited = await AcquireLockAsync(lockConnection, cancellationToken);
            try
            {
                List<ContextMigrationResult> results = [];
                foreach (MigratableContextRegistration registration in _contexts)
                {
                    results.Add(await MigrateAsync(registration, owner, cancellationToken));
                }

                IReadOnlyList<string> rolesCreated = await DatabaseRoles.EnsureAsync(owner, logger, cancellationToken);
                await DatabaseGrants.ApplyAsync(owner, _contexts, cancellationToken);
                await SeedAsync(owner, cancellationToken);

                MigrationRunResult result = new(results, rolesCreated, stopwatch.Elapsed, waited);
                state.MarkCompleted(result);
                LogCompleted(logger, result.AppliedCount, result.TotalCount, result.Elapsed.TotalMilliseconds);
                return result;
            }
            finally
            {
                await ReleaseLockAsync(lockConnection);
            }
        }
        catch (Exception exception) when (exception is DatabaseStartupException or OperationCanceledException or OptionsValidationException)
        {
            // A configuration problem (a seeder resolving options) stays a configuration problem: exit code 1, not 2.
            throw;
        }
        catch (Exception exception)
        {
            throw new DatabaseStartupException($"Database migration failed ({connections.Describe(owner.ConnectionString)}): {exception.Message}", exception);
        }
    }

    /// <summary>Seeders only, on a fresh owner connection — the test fixture resets a database with it.</summary>
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlDataSource owner = connections.CreateOwner();
        await SeedAsync(owner, cancellationToken);
    }

    private static async Task<NpgsqlConnection> OpenAsync(NpgsqlDataSource owner, CancellationToken cancellationToken)
    {
        try
        {
            return await owner.OpenConnectionAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or SocketException or TimeoutException)
        {
            throw new DatabaseStartupException(
                $"Cannot connect to PostgreSQL ({DatabaseConnections.Describe(new NpgsqlConnectionStringBuilder(owner.ConnectionString))}): {exception.Message} — check Database:Migrations and that the db container is healthy.",
                exception);
        }
    }

    private async Task<bool> AcquireLockAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using (NpgsqlCommand tryLock = new($"SELECT pg_try_advisory_lock(hashtext('{LockName}'))", connection))
        {
            if (await tryLock.ExecuteScalarAsync(cancellationToken) is true)
            {
                return false;
            }
        }

        LogWaitingForLock(logger);
        await using NpgsqlCommand blockingLock = new($"SELECT pg_advisory_lock(hashtext('{LockName}'))", connection);
        blockingLock.CommandTimeout = 0;
        await blockingLock.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    private static async Task ReleaseLockAsync(NpgsqlConnection connection)
    {
        if (connection.State != System.Data.ConnectionState.Open)
        {
            return;
        }

        await using NpgsqlCommand unlock = new($"SELECT pg_advisory_unlock(hashtext('{LockName}'))", connection);
        await unlock.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<ContextMigrationResult> MigrateAsync(MigratableContextRegistration registration, NpgsqlDataSource owner, CancellationToken cancellationToken)
    {
        await using DbContext context = registration.Factory(services, owner);
        string[] pending = [.. await context.Database.GetPendingMigrationsAsync(cancellationToken)];
        if (pending.Length == 0)
        {
            LogNothingPending(logger, registration.Name, registration.Schema);
        }
        else
        {
            string names = string.Join(", ", pending);
            LogApplying(logger, pending.Length, registration.Name, registration.Schema, names);
            await context.Database.MigrateAsync(cancellationToken);
        }

        int total = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Count();
        return new ContextMigrationResult(registration.Name, registration.Schema, pending, total);
    }

    private async Task SeedAsync(NpgsqlDataSource owner, CancellationToken cancellationToken)
    {
        await using SeedingSession session = new(services, owner, _contexts);
        foreach (IDataSeeder seeder in _seeders)
        {
            await seeder.SeedAsync(session, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Another process holds the migration lock — waiting for it to finish")]
    private static partial void LogWaitingForLock(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Context} (schema {Schema}): no pending migrations")]
    private static partial void LogNothingPending(ILogger logger, string context, string schema);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Context} (schema {Schema}): applying {Count} migration(s): {Migrations}")]
    private static partial void LogApplying(ILogger logger, int count, string context, string schema, string migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database ready: {Applied} migration(s) applied now, {Total} in total, roles and grants verified, seeders done in {ElapsedMs:F0} ms")]
    private static partial void LogCompleted(ILogger logger, int applied, int total, double elapsedMs);

    /// <summary>Owner-bound contexts for the seeders, one per type, disposed with the session.</summary>
    private sealed class SeedingSession(IServiceProvider services, NpgsqlDataSource owner, MigratableContextRegistration[] registrations) : ISeedingSession, IAsyncDisposable
    {
        private readonly Dictionary<Type, DbContext> _contexts = [];

        public TContext Context<TContext>()
            where TContext : DbContext
        {
            if (_contexts.TryGetValue(typeof(TContext), out DbContext? existing))
            {
                return (TContext)existing;
            }

            MigratableContextRegistration registration = registrations.FirstOrDefault(registration => registration.ContextType == typeof(TContext))
                ?? throw new InvalidOperationException($"{typeof(TContext).Name} is not registered with AddMigratableContext, so a seeder cannot use it.");
            DbContext created = registration.Factory(services, owner);
            _contexts[typeof(TContext)] = created;
            return (TContext)created;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (DbContext context in _contexts.Values)
            {
                await context.DisposeAsync();
            }

            _contexts.Clear();
        }
    }
}
