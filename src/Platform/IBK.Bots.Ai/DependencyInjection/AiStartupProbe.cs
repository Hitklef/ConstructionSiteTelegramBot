using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Ai.DependencyInjection;

/// <summary>
/// One look at the tools when the process starts (plan/11 §4): the versions of Tesseract, ImageMagick and the Claude
/// Code CLI go into the log — so that "recognition stopped working after the deploy" can be answered from the first
/// lines — and a CLI that cannot start marks the AI dependency degraded at once, before the first foreman finds out.
/// It also sweeps the vision work folders an earlier process left behind. It never blocks readiness: a slow
/// <c>claude --version</c> is not a reason to keep the bots from polling.
/// </summary>
internal sealed partial class AiStartupProbe(
    IOptions<AiOptions> options,
    IProcessRunner processes,
    IServiceState services,
    ILogger<AiStartupProbe> logger) : BackgroundService
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A work folder older than this was left by a process that died; nothing is reading it any more.</summary>
    public static readonly TimeSpan StaleWorkFolder = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AiOptions settings = options.Value;
        try
        {
            SweepWorkFolders(settings.Vision);

            if (!string.IsNullOrWhiteSpace(settings.Vision.TesseractPath))
            {
                await ProbeAsync("tesseract", settings.Vision.TesseractPath, ["--version"], stoppingToken);
            }

            if (settings.Vision.Preprocess && !string.IsNullOrWhiteSpace(settings.Vision.ImageMagickPath))
            {
                await ProbeAsync("imagemagick", settings.Vision.ImageMagickPath, ["-version"], stoppingToken);
            }

            if (settings.Enabled)
            {
                bool started = await ProbeAsync("claude", settings.ExecutablePath, ["--version"], stoppingToken);
                if (!started)
                {
                    services.Degrade(Dependencies.Ai, Dependencies.TextKey(Dependencies.Ai));
                }
            }
            else
            {
                // Off by configuration is a dependency that is not there: said in every acknowledgement from the
                // first one, not discovered by the first photo of the day (2026-10-02).
                LogDisabled(logger);
                services.DegradeByConfiguration(Dependencies.Ai, Dependencies.TextKey(Dependencies.Ai));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping before the probe finished: nothing to report.
        }
    }

    /// <summary><see langword="true"/> when the tool started and answered, whatever it said.</summary>
    private async Task<bool> ProbeAsync(string tool, string executable, string[] arguments, CancellationToken cancellationToken)
    {
        ProcessResult result = await processes.RunAsync(new ProcessRequest(executable, arguments, ProbeTimeout), cancellationToken);
        if (result.CouldNotStart)
        {
            LogMissing(logger, tool, executable, result.StandardError.Trim());
            return false;
        }

        string firstLine = (result.StandardOutput.Length > 0 ? result.StandardOutput : result.StandardError)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;
        LogVersion(logger, tool, executable, firstLine);
        return !result.TimedOut;
    }

    private void SweepWorkFolders(VisionOptions vision)
    {
        string root = string.IsNullOrWhiteSpace(vision.WorkDirectory)
            ? Path.Combine(Path.GetTempPath(), "ibk-vision")
            : Path.GetFullPath(vision.WorkDirectory);
        if (!Directory.Exists(root))
        {
            return;
        }

        int swept = 0;
        DateTime cutoff = DateTime.UtcNow - StaleWorkFolder;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(directory) < cutoff)
                {
                    Directory.Delete(directory, recursive: true);
                    swept++;
                }
            }
            catch (IOException)
            {
                // Still in use by another container sharing the volume; it will be swept another day.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (swept > 0)
        {
            LogSwept(logger, swept, root);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Tool} ({Executable}): {Version}")]
    private static partial void LogVersion(ILogger logger, string tool, string executable, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} (\"{Executable}\") could not be started: {Detail}")]
    private static partial void LogMissing(ILogger logger, string tool, string executable, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI is switched off (Ai:ExecutablePath is empty); modules fall back to manual entry")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Swept {Count} stale vision work folder(s) under {Root}")]
    private static partial void LogSwept(ILogger logger, int count, string root);
}
