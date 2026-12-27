using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace IBK.Bots.Ai.Tests.Runtime;

/// <summary>
/// A05 (plan/11 §7): one real call through the real CLI, run only where <c>CLAUDE_CODE_OAUTH_TOKEN</c> is set — the
/// owner's machine or a CI secret — and never in the ordinary suite, because it costs money and needs a login. When
/// the variable is absent the test prints why it did not run and asserts nothing (xUnit 2 has no runtime skip).
/// <code>CLAUDE_CODE_OAUTH_TOKEN=… dotnet test tests/IBK.Bots.Ai.Tests --filter RealClaudeSmokeTest</code>
/// </summary>
public sealed class RealClaudeSmokeTest(ITestOutputHelper output)
{
    [Fact]
    public async Task TheRealCliAnswersWithStructuredOutputAndACostAsync()
    {
        string? token = Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
        {
            output.WriteLine("[skipped] CLAUDE_CODE_OAUTH_TOKEN is not set; the live Claude Code call did not run.");
            return;
        }

        ClaudeCodeRuntime runtime = new(
            Options.Create(new AiOptions { Model = "haiku", OAuthToken = token, TimeoutSeconds = 180 }),
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<ClaudeCodeRuntime>.Instance);

        AiRunResult result = await runtime.RunAsync(
            new AiRunRequest(
                "Поверни JSON з полем city — назвою столиці України, і полем ok = true. Нічого більше.",
                """{"type":"object","additionalProperties":false,"properties":{"city":{"type":"string"},"ok":{"type":"boolean"}},"required":["city","ok"]}""",
                []),
            CancellationToken.None);

        output.WriteLine($"[report] {result.Model}: {result.InputTokens}/{result.OutputTokens} tokens, ${result.CostUsd:0.####}, {result.DurationMs} ms → {result.PayloadJson ?? result.ErrorCode + ": " + result.ErrorDetail}");

        Assert.True(result.IsSuccess, $"{result.ErrorCode}: {result.ErrorDetail}");
        Assert.Contains("Ки", result.PayloadJson, StringComparison.Ordinal); // Київ, in whatever declension it chose
        Assert.True(result.CostUsd > 0, "the envelope carries total_cost_usd");
        Assert.True(result.InputTokens > 0 && result.OutputTokens > 0, "the envelope carries usage");
        Assert.NotNull(result.Model);
        Assert.False(AiErrors.IsUnavailability(result.ErrorCode));
    }
}
