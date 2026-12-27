using System.Globalization;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Ai.Runtime;

/// <summary>
/// The Claude Code CLI as the model (plan/11 §4, owner decision: the subscription, not an API key). One call is one
/// process: <c>claude -p &lt;prompt&gt; --output-format json --json-schema &lt;schema&gt; --model &lt;alias&gt; --max-turns N
/// --no-session-persistence --tools Read --allowedTools Read --permission-mode … --add-dir &lt;folder&gt;…</c>.
/// <para>
/// What the sandbox is (SECURITY §4): the only tool is <c>Read</c>, and the only folders it may read are the ones the
/// attachments are in — a receipt photo, a prepared tile — never the application, never the data root. The login
/// comes from <c>CLAUDE_CONFIG_DIR</c> (the <c>/claude</c> volume) or <c>CLAUDE_CODE_OAUTH_TOKEN</c>; the process gets
/// nothing else from the environment that it does not need, and it is killed with its children when its time is up.
/// </para>
/// </summary>
public sealed partial class ClaudeCodeRuntime(
    IOptions<AiOptions> options,
    IProcessRunner processes,
    ILogger<ClaudeCodeRuntime> logger) : IAiRuntime
{
    /// <summary>The value of <c>ai_runs.runtime</c>.</summary>
    public const string RuntimeName = "claude-code";

    public string Name => RuntimeName;

    public bool Enabled => options.Value.Enabled;

    public string Model => options.Value.Model;

    public async Task<AiRunResult> RunAsync(AiRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiOptions settings = options.Value;
        if (!settings.Enabled)
        {
            return AiRunResult.Failed(AiErrors.Disabled, "AI is switched off (Ai:ExecutablePath is empty)", settings.Model);
        }

        ProcessResult result = await processes.RunAsync(BuildRequest(settings, request), cancellationToken);
        long elapsed = (long)result.Elapsed.TotalMilliseconds;
        if (result.CouldNotStart)
        {
            LogUnavailable(logger, settings.ExecutablePath, result.StandardError);
            return AiRunResult.Failed(AiErrors.Unavailable, $"\"{settings.ExecutablePath}\" could not be started: {ClaudeEnvelope.Truncate(result.StandardError)}", settings.Model, elapsed);
        }

        if (result.TimedOut)
        {
            LogTimedOut(logger, settings.TimeoutSeconds);
            return AiRunResult.Failed(AiErrors.Timeout, $"claude did not answer within {settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture)} s", settings.Model, elapsed);
        }

        AiRunResult parsed = ClaudeEnvelope.Parse(result.StandardOutput, result.StandardError, result.ExitCode, settings.Model, elapsed);
        if (!parsed.IsSuccess)
        {
            LogFailed(logger, parsed.ErrorCode!, result.ExitCode, parsed.ErrorDetail ?? string.Empty);
        }

        return parsed;
    }

    /// <summary>The argument list, exactly; internal so a test can read it back without starting anything.</summary>
    internal static ProcessRequest BuildRequest(AiOptions settings, AiRunRequest request)
    {
        List<string> arguments =
        [
            "-p",
            request.Prompt,
            "--output-format",
            "json",
            "--json-schema",
            request.Schema,
            "--model",
            settings.Model,
            "--max-turns",
            settings.MaxTurns.ToString(CultureInfo.InvariantCulture),
            "--no-session-persistence",
            "--tools",
            "Read",
            "--allowedTools",
            "Read",
        ];

        if (!string.IsNullOrWhiteSpace(settings.PermissionMode))
        {
            arguments.AddRange(["--permission-mode", settings.PermissionMode.Trim()]);
        }

        foreach (string directory in request.Attachments
            .Select(Path.GetDirectoryName)
            .Where(static directory => !string.IsNullOrEmpty(directory))
            .Select(static directory => Path.GetFullPath(directory!))
            .Distinct(StringComparer.Ordinal))
        {
            arguments.AddRange(["--add-dir", directory]);
        }

        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            // No update checks, no telemetry: the process exists for one answer.
            ["DISABLE_AUTOUPDATER"] = "1",
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
        };

        if (!string.IsNullOrWhiteSpace(settings.ConfigDirectory))
        {
            environment["CLAUDE_CONFIG_DIR"] = Path.GetFullPath(settings.ConfigDirectory);
        }

        if (!string.IsNullOrWhiteSpace(settings.OAuthToken))
        {
            environment["CLAUDE_CODE_OAUTH_TOKEN"] = settings.OAuthToken;
        }

        return new ProcessRequest(
            settings.ExecutablePath,
            arguments,
            TimeSpan.FromSeconds(settings.TimeoutSeconds),
            WorkingDirectory(settings),
            environment);
    }

    /// <summary>Where the process starts: the configured folder, or a folder of our own under the temp root — never the application's.</summary>
    private static string WorkingDirectory(AiOptions settings) =>
        string.IsNullOrWhiteSpace(settings.WorkingDirectory)
            ? Path.Combine(Path.GetTempPath(), "ibk-claude")
            : Path.GetFullPath(settings.WorkingDirectory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Claude Code (\"{Executable}\") could not be started: {Detail}. Recognition is unavailable on this machine (the image installs claude; locally: npm i -g @anthropic-ai/claude-code)")]
    private static partial void LogUnavailable(ILogger logger, string executable, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Claude Code did not answer within {Seconds} s and was killed")]
    private static partial void LogTimedOut(ILogger logger, int seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Claude Code failed ({Code}, exit code {ExitCode}): {Detail}")]
    private static partial void LogFailed(ILogger logger, string code, int exitCode, string detail);
}
