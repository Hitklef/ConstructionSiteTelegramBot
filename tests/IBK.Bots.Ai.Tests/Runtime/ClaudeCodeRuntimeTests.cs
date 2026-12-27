using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Ai.Tests.Runtime;

/// <summary>The CLI's envelope and how it is read (plan/11 §6).</summary>
public sealed class ClaudeEnvelopeTests
{
    [Fact]
    public void AStructuredAnswerCarriesItsCostAndTokens()
    {
        AiRunResult ok = ClaudeEnvelope.Parse(
            """{"is_error":false,"total_cost_usd":0.5,"usage":{"input_tokens":10,"cache_creation_input_tokens":5,"output_tokens":7},"modelUsage":{"claude-x":{}},"result":"{}","structured_output":{"a":1}}""",
            string.Empty,
            exitCode: 0,
            "sonnet",
            durationMs: 100);

        Assert.True(ok.IsSuccess);
        Assert.Equal(("""{"a":1}""", 15L, 7L, 0.5m, "claude-x"), (ok.PayloadJson, ok.InputTokens, ok.OutputTokens, ok.CostUsd, ok.Model));
    }

    [Fact]
    public void AnAnswerWrappedInProseOrAFenceStillCounts()
    {
        AiRunResult fenced = ClaudeEnvelope.Parse("""{"is_error":false,"result":"Ось:\n```json\n{\"b\":2}\n```"}""", string.Empty, 0, "sonnet", 1);

        Assert.Equal("""{"b":2}""", fenced.PayloadJson);
        Assert.Equal("sonnet", fenced.Model);
    }

    [Fact]
    public void TheCliOwnFailureIsACliErrorWithItsReason()
    {
        AiRunResult error = ClaudeEnvelope.Parse("""{"is_error":true,"result":"Not logged in · run claude auth login"}""", string.Empty, 1, "sonnet", 1);

        Assert.Equal((AiErrors.CliError, "Not logged in · run claude auth login"), (error.ErrorCode, error.ErrorDetail));
    }

    [Fact]
    public void GarbageIsNoJsonAndKeepsWhatStderrSaid()
    {
        AiRunResult garbage = ClaudeEnvelope.Parse(string.Empty, "command not found", 127, "sonnet", 1);

        Assert.Equal(AiErrors.NoJson, garbage.ErrorCode);
        Assert.Contains("command not found", garbage.ErrorDetail, StringComparison.Ordinal);

        AiRunResult noOutput = ClaudeEnvelope.Parse("""{"is_error":false,"result":"I could not read the file."}""", string.Empty, 0, "sonnet", 1);
        Assert.Equal(AiErrors.NoJson, noOutput.ErrorCode);
    }
}

/// <summary>What the process is asked to run — read back without running anything (SECURITY §4).</summary>
public sealed class ClaudeCodeRuntimeTests
{
    [Fact]
    public void TheArgumentListRestrictsTheModelToReadingTheAttachmentsFolders()
    {
        AiOptions options = new()
        {
            Model = "haiku",
            MaxTurns = 2,
            PermissionMode = "plan",
            ConfigDirectory = "/claude",
            OAuthToken = "sk-ant-test",
            WorkingDirectory = "/data/claude-workdir",
            TimeoutSeconds = 120,
        };
        string folder = Path.Combine(Path.GetTempPath(), "ibk-vision", "run1");

        ProcessRequest request = ClaudeCodeRuntime.BuildRequest(
            options,
            new AiRunRequest("PROMPT", "{\"type\":\"object\"}", [Path.Combine(folder, "p0.model.jpg"), Path.Combine(folder, "p0.model-2.jpg")]));

        Assert.Equal("claude", request.FileName);
        Assert.Equal(
            [
                "-p", "PROMPT", "--output-format", "json", "--json-schema", "{\"type\":\"object\"}", "--model", "haiku", "--max-turns", "2",
                "--no-session-persistence", "--tools", "Read", "--allowedTools", "Read", "--permission-mode", "plan", "--add-dir", Path.GetFullPath(folder),
            ],
            request.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(120), request.Timeout);
        Assert.Equal(Path.GetFullPath("/data/claude-workdir"), request.WorkingDirectory);
        Assert.Equal(Path.GetFullPath("/claude"), request.Environment!["CLAUDE_CONFIG_DIR"]);
        Assert.Equal("sk-ant-test", request.Environment["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal("1", request.Environment["DISABLE_AUTOUPDATER"]);
        Assert.DoesNotContain("--add-dir", request.Arguments.Take(request.Arguments.Count - 2)); // exactly one folder, once
    }

    [Fact]
    public async Task AMissingCliIsUnavailableNotAnExceptionAsync()
    {
        ClaudeCodeRuntime runtime = new(
            Options.Create(new AiOptions { ExecutablePath = "definitely-not-claude-" + Guid.NewGuid().ToString("N") }),
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<ClaudeCodeRuntime>.Instance);

        AiRunResult result = await runtime.RunAsync(new AiRunRequest("p", "{}", []), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(AiErrors.Unavailable, result.ErrorCode);
        Assert.True(AiErrors.IsUnavailability(result.ErrorCode));
    }

    [Fact]
    public async Task AnEmptyExecutablePathIsDisabledAndStartsNothingAsync()
    {
        ClaudeCodeRuntime runtime = new(
            Options.Create(new AiOptions { ExecutablePath = string.Empty }),
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<ClaudeCodeRuntime>.Instance);

        Assert.False(runtime.Enabled);
        Assert.Equal(AiErrors.Disabled, (await runtime.RunAsync(new AiRunRequest("p", "{}", []), CancellationToken.None)).ErrorCode);
    }
}

/// <summary>The runner behind every tool (SECURITY §4): timeouts kill, output is capped, a missing program is a result.</summary>
public sealed class ProcessRunnerTests
{
    [Fact]
    public async Task AMissingProgramIsAResultNotAnExceptionAsync()
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);

        ProcessResult result = await runner.RunAsync(new ProcessRequest("definitely-missing-" + Guid.NewGuid().ToString("N"), [], TimeSpan.FromSeconds(5)), CancellationToken.None);

        Assert.True(result.CouldNotStart);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ATimeoutKillsTheProcessAndSaysSoAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return; // `sleep` is the portable slow program on POSIX only
        }

        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);

        ProcessResult result = await runner.RunAsync(new ProcessRequest("sleep", ["30"], TimeSpan.FromMilliseconds(300)), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(10), $"took {result.Elapsed}");
    }

    [Fact]
    public async Task OutputBeyondTheCapIsDroppedWithoutBlockingTheChildAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            return;
        }

        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);

        // 200 KB of 'y' against a 1 KB cap: the child must still run to its end (yes exits when its pipe closes; head bounds it).
        ProcessResult result = await runner.RunAsync(
            new ProcessRequest("sh", ["-c", "head -c 200000 /dev/zero | tr '\\0' 'y'"], TimeSpan.FromSeconds(20), MaxOutputBytes: 1024),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.FailureDetail);
        Assert.True(result.OutputTruncated);
        Assert.Equal(1024, result.StandardOutput.Length);
    }
}
