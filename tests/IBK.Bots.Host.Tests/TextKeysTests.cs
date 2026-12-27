using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Ui;
using IBK.Bots.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// <c>Texts.Resolve</c> answers a key nobody translated with the key itself, on purpose: a missing sentence is a bug,
/// and a conversation that crashes over it would be a worse one. The price is that nothing fails. Part 21's review
/// found 25 keys that had never been written — the office's «Поставка вручну» button and every screen behind it, the
/// hand-over failure hint, the monitoring-group invitation whose link would have been dropped — and an end-to-end
/// test had walked through the flow and passed, because the key on the screen and the key in the assertion matched.
/// Then 54 more: no setting had a description, while plan/18 and the settings screen's own comment said the edited
/// ones did. These three tests are the guard: the code names no key the resource files lack, the registries declare
/// none, and the three languages agree with each other.
/// </summary>
public sealed partial class TextKeysTests
{
    /// <summary>
    /// Every key a source file names where a key can only be a text key — <c>Text("…")</c>, <c>Resolve("…")</c>,
    /// <c>Option(action, "…")</c>, a step's title or question, a <c>…Key = "…"</c> member — and every constant those
    /// same calls are handed, exists in the neutral (Ukrainian) file of the module that owns it. Dynamic keys
    /// (<c>"event." + code</c>) are the registries' business, in the next test, and the harness's at run time.
    /// </summary>
    [Fact]
    public async Task EveryTextKeyNamedInTheCodeHasAUkrainianTextAsync()
    {
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(["--urls", "http://127.0.0.1:0"]));
        app.Services.ActivateModules();
        ITexts texts = app.Services.GetRequiredService<ITexts>();

        string root = RepositoryRoot.Find();
        Dictionary<string, string> named = new(StringComparer.Ordinal);
        HashSet<string> constantsUsed = new(StringComparer.Ordinal);
        List<(string Name, string Key, string File)> constants = [];

        foreach (string path in SourceFiles(root))
        {
            string source = File.ReadAllText(path);
            string file = Path.GetRelativePath(root, path);
            foreach (Regex pattern in LiteralPatterns)
            {
                foreach (Match match in pattern.Matches(source))
                {
                    named.TryAdd(match.Groups[1].Value, file);
                }
            }

            foreach (Match match in ConstantAtCallSite().Matches(source))
            {
                constantsUsed.Add(match.Groups[1].Value);
            }

            foreach (Match match in ConstantDefinition().Matches(source))
            {
                constants.Add((match.Groups[1].Value, match.Groups[2].Value, file));
            }
        }

        // A constant is a key only when something passes it to Text or Resolve; a same-named constant that holds
        // something else would show up here by name, which is why the failure line says where it was defined.
        foreach ((string name, string key, string file) in constants.Where(constant => constantsUsed.Contains(constant.Name)))
        {
            named.TryAdd(key, file);
        }

        Assert.True(named.Count > 500, $"The scan found only {named.Count} keys — the patterns no longer match the code.");

        List<string> missing = [.. named
            .Where(entry => !texts.Has(entry.Key, Languages.Default))
            .Select(entry => $"{entry.Key} ({entry.Value})")
            .Order(StringComparer.Ordinal)];
        Assert.Empty(missing);
    }

    /// <summary>
    /// What the modules and the platform declare through their contracts — a menu caption, a flow's steps, an
    /// operation, a report and its questions, an event, a reminder kind, a Mini App page, a setting, a role, a
    /// dependency — is translated in all three languages. This is the walk over the real registries, so a key built
    /// from a code (<c>setting.&lt;key&gt;.description</c>, <c>service.&lt;code&gt;.degraded</c>) is checked too.
    /// </summary>
    [Fact]
    public async Task EveryKeyTheRegistriesDeclareIsTranslatedInAllThreeLanguagesAsync()
    {
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(["--urls", "http://127.0.0.1:0"]));
        app.Services.ActivateModules();
        ITexts texts = app.Services.GetRequiredService<ITexts>();
        List<string> missing = [];

        void Check(string? key, string owner)
        {
            if (key is null)
            {
                return;
            }

            foreach (string language in Languages.All)
            {
                if (!texts.Has(key, language))
                {
                    missing.Add($"{key} ({language}) — {owner}");
                }
            }
        }

        foreach (IBotModule module in app.Services.GetServices<IBotModule>())
        {
            Check(ModuleCodes.NameKey(module.Code), module.GetType().Name);
            Check(module.MenuEntry.CaptionKey, module.GetType().Name);
            foreach (ReportDefinition report in module.Reports)
            {
                Check(report.NameKey, report.Code);
                Check(report.DescriptionKey, report.Code);
                foreach (ReportParameter parameter in report.Parameters)
                {
                    Check(parameter.HintKey, $"{report.Code}/{parameter.Code}");
                    foreach (ReportOption option in parameter.Options)
                    {
                        Check(option.LabelKey, $"{report.Code}/{parameter.Code}");
                    }
                }
            }
        }

        foreach (EventDefinition definition in app.Services.GetRequiredService<IEventCatalog>().All())
        {
            Check(definition.UserTextKey, definition.Code);
            Check(definition.MonitoringTextKey, definition.Code);
            if (definition.IsUserFacing)
            {
                Check(definition.UserNextKey, definition.Code);
            }
        }

        foreach (IFlow flow in app.Services.GetServices<IFlow>())
        {
            Check(flow.MenuKey, flow.Code);
            foreach (IStep step in flow.Steps)
            {
                string owner = $"{flow.Code}/{step.Code}";
                if (step is UiStep ui)
                {
                    Check(ui.TitleKey, owner);
                }

                switch (step)
                {
                    case TextStep text:
                        CheckQuestion(text.WhatKey, owner);
                        break;
                    case PhotoStep photo:
                        CheckQuestion(photo.WhatKey, owner);
                        break;
                    case ChoiceStep choice:
                        CheckQuestion(choice.WhatKey, owner);
                        foreach ((_, string captionKey) in choice.Choices)
                        {
                            Check(captionKey, owner);
                        }

                        break;
                    case MultiSelectStep multi:
                        CheckQuestion(multi.WhatKey, owner);
                        break;
                    default:
                        break;
                }
            }
        }

        void CheckQuestion(string whatKey, string owner)
        {
            Check(whatKey, owner);
            Check(whatKey + ".next", owner);
            Check(whatKey + ".hint", owner);
        }

        foreach (IModuleOperation operation in app.Services.GetServices<IModuleOperation>())
        {
            Check(operation.CaptionKey, operation.Code);
        }

        foreach (IReminderKind kind in app.Services.GetServices<IReminderKind>())
        {
            Check(kind.TextKey, kind.Code);
        }

        foreach (IMiniAppPageProvider page in app.Services.GetServices<IMiniAppPageProvider>())
        {
            Check(page.TitleKey, page.Route);
        }

        foreach (SettingDefinition setting in SettingsCatalogue.All)
        {
            Check(setting.DescriptionKey, setting.Key);
        }

        foreach (string role in RoleCodes.All)
        {
            Check(RoleCodes.NameKey(role), role);
        }

        foreach (string dependency in Dependencies.All)
        {
            Check(Dependencies.TextKey(dependency), dependency);
        }

        Assert.Empty(missing);
    }

    /// <summary>
    /// The English and Russian files hold exactly the keys the Ukrainian one does, and each text uses the same
    /// placeholders as its Ukrainian original: a <c>{2}</c> that exists in one language only is a
    /// <see cref="FormatException"/> for the people who read that language, and nobody else.
    /// </summary>
    [Fact]
    public async Task TheThreeLanguagesAgreeWithEachOtherAsync()
    {
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(["--urls", "http://127.0.0.1:0"]));
        List<string> problems = [];
        int keys = 0;

        IEnumerable<ResourceManager> managers =
        [
            IBK.Bots.Core.Localization.CoreTexts.Resources,
            .. app.Services.GetServices<IBotModule>().SelectMany(static module => module.Texts),
        ];
        foreach (ResourceManager resources in managers)
        {
            Dictionary<string, string> neutral = Read(resources, CultureInfo.InvariantCulture);
            keys += neutral.Count;
            foreach (string language in Languages.All.Where(static language => language != Languages.Default))
            {
                Dictionary<string, string> translated = Read(resources, CultureInfo.GetCultureInfo(language));
                foreach (string key in neutral.Keys.Where(key => !translated.ContainsKey(key)))
                {
                    problems.Add($"{key}: missing in {language}");
                }

                foreach (string key in translated.Keys.Where(key => !neutral.ContainsKey(key)))
                {
                    problems.Add($"{key}: only in {language}");
                }

                foreach ((string key, string text) in neutral)
                {
                    if (translated.TryGetValue(key, out string? other) && !Placeholders(text).SetEquals(Placeholders(other)))
                    {
                        problems.Add($"{key}: placeholders differ in {language}");
                    }
                }
            }
        }

        Assert.True(keys > 900, $"Only {keys} keys were read — the resource files are not where this test looks.");
        Assert.Empty(problems);
    }

    private static readonly Regex[] LiteralPatterns =
    [
        CallSite(),
        OptionSite(),
        NamedKey(),
        StepTitle(),
        StepQuestion(),
    ];

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static Dictionary<string, string> Read(ResourceManager resources, CultureInfo culture)
    {
        ResourceSet set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"{resources.BaseName} has no resource set for '{culture.Name}'.");
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in set)
        {
            result[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return result;
    }

    private static HashSet<string> Placeholders(string text) =>
        [.. Placeholder().Matches(text).Select(static match => match.Groups[1].Value)];

    // "materials.manual.qty": a lower-case dotted key, which no draft key, callback action or code is.
    private const string Key = @"""([a-z][a-z0-9_]*(?:\.[a-z0-9_]+)+)""";

    [GeneratedRegex(@"\.(?:Text|Resolve|Has)\(\s*" + Key)]
    private static partial Regex CallSite();

    [GeneratedRegex(@"\.Option\(\s*[^,()]+,\s*" + Key)]
    private static partial Regex OptionSite();

    [GeneratedRegex(@"\b(?:CaptionKey|TitleKey|WhatKey|NameKey|DescriptionKey|LabelKey|MenuKey|HintKey|TextKey|UserTextKey|MonitoringTextKey)\s*[=:]\s*" + Key)]
    private static partial Regex NamedKey();

    [GeneratedRegex(@"\bUiStep\(\s*[^,()]+,\s*" + Key)]
    private static partial Regex StepTitle();

    [GeneratedRegex(@"\b(?:TextStep|PhotoStep|ChoiceStep|MultiSelectStep)\(\s*[^,()]+,\s*[^,()]+,\s*" + Key)]
    private static partial Regex StepQuestion();

    // context.Text(OfficeTexts.Menu, …) / texts.Resolve(Cancelled, …): the name handed over, without its type.
    [GeneratedRegex(@"\.(?:Text|Resolve)\(\s*(?:[A-Z][A-Za-z0-9_]*\.)*([A-Z][A-Za-z0-9_]*)\s*[,)]")]
    private static partial Regex ConstantAtCallSite();

    [GeneratedRegex(@"\bconst\s+string\s+([A-Z][A-Za-z0-9_]*)\s*=\s*" + Key)]
    private static partial Regex ConstantDefinition();

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();
}
