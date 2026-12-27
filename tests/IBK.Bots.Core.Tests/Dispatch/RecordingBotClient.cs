using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;
using TelegramUser = Telegram.Bot.Types.User;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// A bot client that answers what the transport asks before and during polling — getMe, the webhook check and its
/// removal, the command menu, the menu button, and an empty getUpdates — and remembers every request in order.
/// </summary>
internal sealed class RecordingBotClient : ITelegramBotClient
{
    public List<object> Requests { get; } = [];

    public string WebhookUrl { get; init; } = string.Empty;

    public bool WebhookInfoFails { get; init; }

    /// <summary>Called after each getUpdates is recorded — how a test ends the polling loop after one poll.</summary>
    public Action? OnPoll { get; set; }

    public bool LocalBotServer => false;

    public long BotId => 7123456789;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public IExceptionParser ExceptionsParser { get; set; } = new DefaultExceptionParser();

#pragma warning disable CS0067 // The interface declares the events; nothing here raises them.
    public event AsyncEventHandler<ApiRequestEventArgs>? OnMakingApiRequest;

    public event AsyncEventHandler<ApiResponseEventArgs>? OnApiResponseReceived;
#pragma warning restore CS0067

    public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        object response = request switch
        {
            GetMeRequest => new TelegramUser { Id = BotId, IsBot = true, FirstName = "IBK", Username = "ibk_test_bot" },
            GetWebhookInfoRequest when WebhookInfoFails => throw new ApiRequestException("Bad Request: test", 400),
            GetWebhookInfoRequest => new WebhookInfo { Url = WebhookUrl, HasCustomCertificate = false, PendingUpdateCount = 3 },
            DeleteWebhookRequest or DeleteMyCommandsRequest or SetChatMenuButtonRequest => true,
            GetUpdatesRequest => Poll(),
            _ => throw new InvalidOperationException($"The transport was not expected to send {request.GetType().Name}."),
        };

        return Task.FromResult((TResponse)response);
    }

    public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    private Update[] Poll()
    {
        OnPoll?.Invoke();
        return [];
    }
}
