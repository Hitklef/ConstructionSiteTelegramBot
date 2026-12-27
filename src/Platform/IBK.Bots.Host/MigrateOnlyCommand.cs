using System.Diagnostics;
using IBK.Bots.Core.Data.Startup;
using Microsoft.Extensions.Options;
using Serilog;

namespace IBK.Bots.Host;

/// <summary>
/// <c>--migrate-only</c> (plan/04 §5): run the migrations, roles, grants and seeders without starting Kestrel, the workers or
/// any bot, then exit 0. Used by the deploy runbook before every switch to a new image (§5), and by a second process that
/// waits on the advisory lock while the application migrates (then finds nothing pending).
/// </summary>
internal static class MigrateOnlyCommand
{
    public const string Argument = "--migrate-only";

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        List<string> migrateArgs = [.. args.Where(static a => !a.Equals(Argument, StringComparison.OrdinalIgnoreCase))];
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(migrateArgs));

        // Same first step as the start sequence: a missing key is a configuration failure (exit 1), not a database one.
        app.Services.GetService<IStartupValidator>()?.Validate();
        MigrationRunResult result = await app.Services.GetRequiredService<DatabaseMigrator>().RunAsync(CancellationToken.None);
        foreach (ContextMigrationResult context in result.Contexts)
        {
            Log.Information("{Context:l} (schema {Schema:l}): {Applied} applied now, {Total} in total", context.Name, context.Schema, context.Applied.Count, context.Total);
        }

        if (result.NothingPending)
        {
            Log.Information("Migrate-only finished: nothing pending ({Total} migration(s) already applied), {ElapsedMs} ms", result.TotalCount, stopwatch.ElapsedMilliseconds);
        }
        else
        {
            Log.Information("Migrate-only finished: {Applied} migration(s) applied, {ElapsedMs} ms", result.AppliedCount, stopwatch.ElapsedMilliseconds);
        }

        return 0;
    }
}
