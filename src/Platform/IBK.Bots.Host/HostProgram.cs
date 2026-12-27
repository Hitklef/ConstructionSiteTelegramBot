using System.Net.Sockets;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Host.Logging;
using Microsoft.Extensions.Options;
using Serilog;

namespace IBK.Bots.Host;

/// <summary>
/// Process entry: bootstrap logging, build the host, run it (or one of the commands).
/// Kept out of <c>Program.cs</c> so the same sequence is testable.
/// Exit codes: 0 success, 1 configuration or environment, 2 database (plan/04 §5).
/// </summary>
internal static class HostProgram
{
    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        Log.Logger = HostLogging.CreateBootstrapLogger();
        try
        {
            if (StartupCheck.IsRequested(args))
            {
                return await StartupCheck.RunAsync(args);
            }

            if (MigrateOnlyCommand.IsRequested(args))
            {
                return await MigrateOnlyCommand.RunAsync(args);
            }

            // Restoring needs no database and no configuration beyond the key, so it runs before the host is built:
            // the day this is used is the day the database is the thing that is broken.
            if (DecryptBackupCommand.IsRequested(args))
            {
                return await DecryptBackupCommand.RunAsync(args, Console.Out, Console.Error);
            }

            await using WebApplication app = HostApplication.Build(new HostApplicationOptions(args));
            await HostApplication.StartAsync(app, CancellationToken.None);
            StartupCheck.ReportStart(app);
            await app.WaitForShutdownAsync();
            return 0;
        }
        catch (DatabaseStartupException exception)
        {
            // The database is unreachable, cannot be migrated, or its grants are wrong: one plain sentence, exit 2,
            // so that `docker compose logs` explains the failed start and the orchestrator restarts the container.
            Log.Fatal("The host did not start. {Failure}", exception.Message);
            return DatabaseStartupException.ExitCode;
        }
        catch (Exception exception) when (IsExpectedStartupFailure(exception))
        {
            // Configuration incomplete or environment unusable: explain in plain words, no stack trace, exit 1.
            foreach (string failure in DescribeFailures(exception))
            {
                Log.Fatal("The host did not start. {Failure}", failure);
            }

            return 1;
        }
        catch (Exception exception)
        {
            // A programming error: the stack trace is what the developer needs here.
            Log.Fatal(exception, "The host crashed during startup.");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    /// <summary>The startup validator throws one <see cref="AggregateException"/> when several options fail; every inner failure must be an expected one.</summary>
    private static bool IsExpectedStartupFailure(Exception exception) =>
        exception switch
        {
            AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsExpectedStartupFailure),
            _ => exception is OptionsValidationException or StartupException or IOException or SocketException or OperationCanceledException,
        };

    private static IEnumerable<string> DescribeFailures(Exception exception) =>
        exception switch
        {
            AggregateException aggregate => aggregate.InnerExceptions.SelectMany(DescribeFailures),
            OptionsValidationException options => options.Failures,
            OperationCanceledException => ["The start sequence exceeded its time budget."],
            _ => [exception.Message],
        };
}
