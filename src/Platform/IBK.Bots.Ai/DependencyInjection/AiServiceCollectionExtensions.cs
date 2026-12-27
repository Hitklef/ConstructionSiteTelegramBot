using IBK.Bots.Ai.Budget;
using IBK.Bots.Ai.Invoices;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Ai.Tasks;
using IBK.Bots.Ai.Vision;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Data.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace IBK.Bots.Ai.DependencyInjection;

/// <summary>
/// The AI module in the container (plan/11): one runtime, one executor behind <see cref="IAi"/>, one pipeline behind
/// <see cref="IVision"/>, the ledger and its budget, the vision job, and the platform's own task (invoices). A module
/// adds a task with two lines — <c>AddSingleton&lt;MyTask&gt;()</c> and <c>AddSingleton&lt;IAiTaskDescriptor&gt;(…)</c> —
/// and the startup check then insists on its prompt file.
/// </summary>
public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddBotsAi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<AiRunStore>();
        services.TryAddSingleton<AiBudget>();
        services.TryAddSingleton<PromptRegistry>();
        services.TryAddSingleton<IAiRuntime, ClaudeCodeRuntime>();
        services.TryAddSingleton<IAi, AiTaskExecutor>();

        services.TryAddSingleton<PhotoQualityGate>();
        services.TryAddSingleton<ImagePreprocessor>();
        services.TryAddSingleton<TesseractOcr>();
        services.TryAddSingleton<IVision, VisionPipeline>();
        services.AddSingleton<IJobHandler, VisionJobHandler>();

        // Several photographs, several papers, one answer (plan/16 §10): what the materials module reads with since 2026-10-07.
        services.TryAddSingleton<ExtractInvoicesTask>();
        services.AddSingleton<IAiTaskDescriptor>(static provider => provider.GetRequiredService<ExtractInvoicesTask>());

        services.AddSingleton<IHostedService, AiStartupProbe>();
        return services;
    }

    /// <summary>
    /// The startup check (PROMPT_START_PART §5, plan/11 §4): every registered task has its versioned prompt, before the
    /// first photo arrives rather than when it does. Run from the Host's start sequence, next to the job-kind check.
    /// </summary>
    public static void VerifyAiTasks(this IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        List<string> missing = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (IAiTaskDescriptor task in provider.GetServices<IAiTaskDescriptor>())
        {
            if (!seen.Add(task.Code))
            {
                missing.Add($"{task.Code}: registered twice");
                continue;
            }

            if (!ModuleCodes.IsKnown(task.ModuleCode))
            {
                missing.Add($"{task.Code}: module \"{task.ModuleCode}\" is not one of {string.Join(", ", ModuleCodes.All)}");
            }

            if (!PromptRegistry.Exists(task))
            {
                missing.Add($"{task.Code}: no embedded resource ending in \"{PromptRegistry.ResourceSuffix(task)}\" in {task.GetType().Assembly.GetName().Name}");
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException("AI tasks are not ready: " + string.Join("; ", missing));
        }
    }
}
