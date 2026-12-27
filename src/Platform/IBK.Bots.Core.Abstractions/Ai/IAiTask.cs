namespace IBK.Bots.Core.Abstractions.Ai;

/// <summary>
/// What every AI task is, before its types: enough for the prompt registry to find its template and for the
/// accounting to name it. The code is <c>&lt;module&gt;.&lt;task&gt;</c> (<c>expenses.extract_receipt</c>), and the
/// prompt lives in the task's own assembly as the embedded resource <c>Prompts/&lt;module&gt;/&lt;task&gt;.v&lt;N&gt;.md</c>
/// — changing a prompt means a new file with the next number, and <c>ai_runs.prompt_version</c> records which one ran.
/// </summary>
public interface IAiTaskDescriptor
{
    /// <summary><c>&lt;module&gt;.&lt;task&gt;</c>; the value of <c>ai_runs.task_code</c>.</summary>
    string Code { get; }

    /// <summary>Whose budget the call is charged to (<see cref="ModuleCodes"/>).</summary>
    string ModuleCode { get; }

    /// <summary>The <c>N</c> of <c>Prompts/&lt;module&gt;/&lt;task&gt;.v&lt;N&gt;.md</c>.</summary>
    int PromptVersion { get; }
}

/// <summary>
/// A typed contract with the model (plan/11 §4): the prompt it is given, the JSON schema its answer must satisfy, and
/// the code that turns that answer into something the module can trust. The last part is the point — the model
/// never decides the object, the person, the write or any policy (SECURITY §4); <see cref="Parse"/> and
/// <see cref="Validate"/> do, field by field, and a payload that does not pass them is a failure with a reason, not
/// a record.
/// </summary>
/// <typeparam name="TInput">What the module has: the submission, the OCR pages, the context.</typeparam>
/// <typeparam name="TOutput">What the module gets back when everything held.</typeparam>
public interface IAiTask<in TInput, TOutput> : IAiTaskDescriptor
{
    /// <summary>The JSON schema passed to the runtime (<c>--json-schema</c>); the model's answer is validated against it.</summary>
    string Schema { get; }

    /// <summary>The prompt for this input, built on the versioned template the registry loaded for this task.</summary>
    string BuildPrompt(string promptTemplate, TInput input);

    /// <summary>
    /// Files the model may read (photos, prepared images). Their directories — and nothing else on the disk — are
    /// what the runtime opens to the model.
    /// </summary>
    IReadOnlyList<string> Attachments(TInput input) => [];

    /// <summary>The model's JSON as the module's type, or the reason it cannot be one.</summary>
    Result<TOutput> Parse(string json, TInput input);

    /// <summary>The place for every rule the schema cannot express: sums that must add up, names that must exist.</summary>
    Result<TOutput> Validate(TOutput output, TInput input) => output;
}
