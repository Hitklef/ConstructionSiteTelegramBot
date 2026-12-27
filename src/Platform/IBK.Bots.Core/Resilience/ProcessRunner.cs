using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Resilience;

/// <summary>One external command to run, described so that nothing about it is a string a shell would read.</summary>
/// <param name="FileName">The executable, as configured (<c>tesseract</c>, <c>convert</c>, <c>claude</c>) — resolved on PATH, never through a shell.</param>
/// <param name="Arguments">The arguments, one per element; the runner quotes nothing because nothing is ever joined.</param>
/// <param name="Timeout">How long the whole process may live; the tree is killed when it runs out.</param>
/// <param name="WorkingDirectory">The per-job folder the process starts in; created if missing. <see langword="null"/> = the current one.</param>
/// <param name="Environment">Variables added to the child's environment.</param>
/// <param name="MaxOutputBytes">How much of each stream is kept; the rest is read and dropped so the child never blocks on a full pipe.</param>
public sealed record ProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    TimeSpan Timeout,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null,
    int MaxOutputBytes = ProcessRunner.DefaultMaxOutputBytes);

/// <summary>What came back.</summary>
/// <param name="ExitCode">The process's exit code; -1 when it never ran to an exit.</param>
/// <param name="StandardOutput">Standard output, up to the cap.</param>
/// <param name="StandardError">Standard error, up to the cap.</param>
/// <param name="TimedOut">It was killed for running too long.</param>
/// <param name="CouldNotStart">The executable was not found or could not be started.</param>
/// <param name="OutputTruncated">One of the streams hit the cap.</param>
/// <param name="Elapsed">Wall time.</param>
public sealed record ProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool CouldNotStart,
    bool OutputTruncated,
    TimeSpan Elapsed)
{
    public bool Succeeded => !TimedOut && !CouldNotStart && ExitCode == 0;

    /// <summary>Whatever the process had to say about its failure, for a log line — never for a person.</summary>
    public string FailureDetail =>
        CouldNotStart ? StandardError
        : TimedOut ? "timed out"
        : StandardError.Length > 0 ? StandardError : StandardOutput;
}

/// <summary>The one way the platform starts another program (SECURITY §4); a fake serves the tests.</summary>
public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs Tesseract, ImageMagick, the Claude Code CLI and — in part 21 — <c>pg_dump</c>, with the four properties every
/// one of them needs and none of them should have to remember (SECURITY §4):
/// <list type="bullet">
/// <item><b>argument arrays</b> — <see cref="ProcessStartInfo.ArgumentList"/> and <c>UseShellExecute = false</c>, so a
/// file name with a quote in it is a file name, not a command;</item>
/// <item><b>a working directory per job</b> — the process starts in the folder it may write to;</item>
/// <item><b>kill on timeout</b> — the whole process tree, because <c>claude</c> starts children of its own;</item>
/// <item><b>an output cap</b> — both streams are drained to the end but only the first <see cref="ProcessRequest.MaxOutputBytes"/>
/// are kept, so a tool that prints a megabyte a second neither fills memory nor deadlocks on a full pipe.</item>
/// </list>
/// A failure to start is a result, not an exception: "tesseract is not installed" is a condition the pipeline
/// degrades on, not a crash. Cancellation of the caller's token still throws, and still kills the child first.
/// </summary>
public sealed partial class ProcessRunner(ILogger<ProcessRunner> logger) : IProcessRunner
{
    /// <summary>Four megabytes per stream — a Tesseract TSV of a long receipt is well under one.</summary>
    public const int DefaultMaxOutputBytes = 4 * 1024 * 1024;

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);

        if (request.Timeout <= TimeSpan.Zero)
        {
            // A budget that is already spent — the later pages of a slow document — is a timeout before the start,
            // not an ArgumentOutOfRangeException from CancelAfter (which until 2026-10-02 failed the whole job).
            LogTimedOut(logger, request.FileName, request.Timeout.TotalSeconds);
            return new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true, CouldNotStart: false, OutputTruncated: false, TimeSpan.Zero);
        }

        ProcessStartInfo startInfo = new()
        {
            FileName = request.FileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (string argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (request.WorkingDirectory is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            startInfo.WorkingDirectory = directory;
        }

        foreach ((string key, string value) in request.Environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[key] = value;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);

        using Process process = new() { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            LogCouldNotStart(logger, request.FileName, exception.Message);
            return new ProcessResult(-1, string.Empty, exception.Message, TimedOut: false, CouldNotStart: true, OutputTruncated: false, stopwatch.Elapsed);
        }

        try
        {
            Task<(string Text, bool Truncated)> stdout = ReadAsync(process.StandardOutput, request.MaxOutputBytes, timeout.Token);
            Task<(string Text, bool Truncated)> stderr = ReadAsync(process.StandardError, request.MaxOutputBytes, timeout.Token);

            await process.WaitForExitAsync(timeout.Token);
            (string outText, bool outTruncated) = await stdout;
            (string errText, bool errTruncated) = await stderr;

            if (outTruncated || errTruncated)
            {
                LogTruncated(logger, request.FileName, request.MaxOutputBytes);
            }

            return new ProcessResult(process.ExitCode, outText, errText, TimedOut: false, CouldNotStart: false, outTruncated || errTruncated, stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            LogTimedOut(logger, request.FileName, request.Timeout.TotalSeconds);
            return new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true, CouldNotStart: false, OutputTruncated: false, stopwatch.Elapsed);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    /// <summary>Reads a stream to its end, keeping the first <paramref name="cap"/> bytes' worth of characters.</summary>
    private static async Task<(string Text, bool Truncated)> ReadAsync(StreamReader reader, int cap, CancellationToken cancellationToken)
    {
        StringBuilder kept = new();
        bool truncated = false;
        char[] buffer = new char[16 * 1024];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            if (kept.Length >= cap)
            {
                truncated = true;
                continue; // drained, not kept: a full pipe would block the child
            }

            int take = Math.Min(read, cap - kept.Length);
            kept.Append(buffer, 0, take);
            truncated |= take < read;
        }

        return (kept.ToString(), truncated);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Exited between HasExited and Kill.
        }
        catch (Win32Exception)
        {
            // Already gone, or not ours to kill any more.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{FileName} could not be started: {Detail}")]
    private static partial void LogCouldNotStart(ILogger logger, string fileName, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{FileName} did not finish within {Seconds:0} s and was killed")]
    private static partial void LogTimedOut(ILogger logger, string fileName, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{FileName} produced more than {Cap} bytes on a stream; the rest was dropped")]
    private static partial void LogTruncated(ILogger logger, string fileName, int cap);
}
