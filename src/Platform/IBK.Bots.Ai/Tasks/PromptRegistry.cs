using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Ai.Tasks;

/// <summary>
/// Finds a task's prompt template (plan/11 §4): the embedded resource <c>Prompts/&lt;module&gt;/&lt;task&gt;.v&lt;N&gt;.md</c>
/// in the assembly that defines the task. A prompt is never edited in place — a change is a new file with the next
/// number and a new <c>PromptVersion</c> on the task, so that <c>ai_runs.prompt_version</c> can be trusted when
/// somebody asks why recognition got worse on the 14th.
/// </summary>
public sealed class PromptRegistry
{
    private readonly ConcurrentDictionary<string, string> _templates = new(StringComparer.Ordinal);

    /// <summary>The template for this task, loaded once; a missing resource is a programming error and says which file it expected.</summary>
    public string Template(IAiTaskDescriptor task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return _templates.GetOrAdd(task.Code + ".v" + task.PromptVersion.ToString(CultureInfo.InvariantCulture), _ => Load(task));
    }

    /// <summary>The resource name suffix a task's template must have: <c>.Prompts.&lt;module&gt;.&lt;task&gt;.v&lt;N&gt;.md</c>.</summary>
    public static string ResourceSuffix(IAiTaskDescriptor task)
    {
        ArgumentNullException.ThrowIfNull(task);
        int dot = task.Code.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == task.Code.Length - 1)
        {
            throw new InvalidOperationException($"AI task code \"{task.Code}\" must be <module>.<task>.");
        }

        return $".Prompts.{task.Code[..dot]}.{task.Code[(dot + 1)..]}.v{task.PromptVersion.ToString(CultureInfo.InvariantCulture)}.md";
    }

    /// <summary>Whether the template exists, for the startup check — every registered task must have one before the first call.</summary>
    public static bool Exists(IAiTaskDescriptor task) => Find(task) is not null;

    private static string Load(IAiTaskDescriptor task)
    {
        (Assembly assembly, string name) = Find(task)
            ?? throw new InvalidOperationException(
                $"AI task {task.Code} v{task.PromptVersion.ToString(CultureInfo.InvariantCulture)} has no prompt: embed a resource ending in \"{ResourceSuffix(task)}\" in {task.GetType().Assembly.GetName().Name}.");

        using Stream stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Prompt resource {name} could not be opened.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
    }

    private static (Assembly Assembly, string Name)? Find(IAiTaskDescriptor task)
    {
        Assembly assembly = task.GetType().Assembly;
        string suffix = ResourceSuffix(task);
        string? name = assembly.GetManifestResourceNames().FirstOrDefault(candidate => candidate.EndsWith(suffix, StringComparison.Ordinal));
        return name is null ? null : (assembly, name);
    }
}
