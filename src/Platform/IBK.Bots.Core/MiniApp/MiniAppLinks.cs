using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MiniApp;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// Builds the links into the Mini App, and refuses to build any when there is nowhere to point them (plan/20 §1). It
/// reads the options through <see cref="IOptionsMonitor{T}"/> rather than once, so a deployment that sets the base
/// address after the fact starts offering the buttons without a restart — which is exactly what part 21's cutover
/// will do.
/// </summary>
internal sealed class MiniAppLinks : IMiniAppLinks
{
    private readonly IOptionsMonitor<MiniAppOptions> _options;

    public MiniAppLinks(IOptionsMonitor<MiniAppOptions> options) => _options = options;

    public bool IsPublished => _options.CurrentValue.IsPublished;

    public string? Page(string route)
    {
        MiniAppOptions options = _options.CurrentValue;
        if (!options.IsPublished)
        {
            return null;
        }

        string trimmed = route.TrimStart('/');
        string separator = trimmed.Length == 0 ? string.Empty : "/";
        return $"{options.BaseUrl.TrimEnd('/')}/app{separator}{trimmed}";
    }

    public ScreenButton? Button(string caption, string route) =>
        Page(route) is { } url ? ScreenButton.WebApp(caption, url) : null;

    public ScreenOption? KeyboardButton(string action, string caption, string route, string? key = null) =>
        Page(route) is { } url ? new ScreenOption(action, caption, key) { WebAppUrl = url } : null;
}
