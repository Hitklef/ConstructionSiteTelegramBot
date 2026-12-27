using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IBK.Bots.Core.Data;

/// <summary>Builds the Npgsql data sources from <see cref="DatabaseOptions"/>; the runtime pool is created on first use.</summary>
internal sealed class DatabaseConnections(IOptions<DatabaseOptions> options, ILoggerFactory loggerFactory) : IDatabaseConnections, IDisposable
{
    private readonly Lock _gate = new();
    private NpgsqlDataSource? _runtime;

    public NpgsqlDataSource Runtime
    {
        get
        {
            lock (_gate)
            {
                return _runtime ??= Build(options.Value.App);
            }
        }
    }

    public NpgsqlDataSource CreateOwner() => Build(options.Value.Migrations);

    public NpgsqlDataSource CreateReportsReadOnly() => Build(options.Value.ReportsReadOnly);

    public string Describe(string connectionString) => Describe(new NpgsqlConnectionStringBuilder(connectionString));

    public static string Describe(NpgsqlConnectionStringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return $"{builder.Host}:{builder.Port}/{builder.Database} as {builder.Username}";
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _runtime?.Dispose();
            _runtime = null;
        }
    }

    private NpgsqlDataSource Build(string connectionString)
    {
        NpgsqlDataSourceBuilder builder = new(connectionString);
        builder.UseLoggerFactory(loggerFactory);
        return builder.Build();
    }
}
