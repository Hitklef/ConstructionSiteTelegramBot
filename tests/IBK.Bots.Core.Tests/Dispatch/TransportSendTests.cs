using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// What a Telegram error becomes on the way out (plan/07 §4): the four outcomes the outbox reasons about, driven
/// through the real transport with a client that answers as Telegram does. Until 2026-10-02 nothing drove this path,
/// and a second 429 in a row was classified as refused — the outbox then marked the notification an error for good.
/// </summary>
public sealed class TransportSendTests
{
    [Fact]
    public async Task ASecondTooManyRequestsInARowIsUnavailableNotRefusedAsync()
    {
        AnsweringBotClient client = new(_ => throw new ApiRequestException("Too Many Requests: retry after 1", 429, new ResponseParameters { RetryAfter = 1 }));
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        SendResult result = await transport.SendAsync(1, new OutgoingMessage("hello"));

        Assert.Equal(SendOutcome.Unavailable, result.Outcome);
        Assert.Equal(2, client.Sends);
    }

    [Fact]
    public async Task OneTooManyRequestsIsRetriedAndTheRetrySendsAsync()
    {
        int calls = 0;
        AnsweringBotClient client = new(_ => ++calls == 1
            ? throw new ApiRequestException("Too Many Requests: retry after 1", 429, new ResponseParameters { RetryAfter = 1 })
            : new Message { Id = 77 });
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        SendResult result = await transport.SendAsync(1, new OutgoingMessage("hello"));

        Assert.Equal(SendOutcome.Sent, result.Outcome);
        Assert.Equal(77, result.MessageId);
        Assert.Equal(2, client.Sends);
    }

    [Theory]
    [InlineData(403, "Forbidden: bot was blocked by the user", SendOutcome.Blocked)]
    [InlineData(400, "Bad Request: chat not found", SendOutcome.Blocked)]
    [InlineData(502, "Bad Gateway", SendOutcome.Unavailable)]
    [InlineData(400, "Bad Request: message is too long", SendOutcome.Refused)]
    public async Task TelegramsAnswerBecomesTheOutcomeTheOutboxReasonsAboutAsync(int code, string message, SendOutcome expected)
    {
        AnsweringBotClient client = new(_ => throw new ApiRequestException(message, code));
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        SendResult result = await transport.SendAsync(1, new OutgoingMessage("hello"));

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(1, client.Sends);
    }

    /// <summary>A bot client that answers every send with what the test says — a message, or Telegram's exception.</summary>
    private sealed class AnsweringBotClient(Func<SendMessageRequest, object> answer) : ITelegramBotClient
    {
        public int Sends { get; private set; }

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
            if (request is not SendMessageRequest send)
            {
                throw new InvalidOperationException($"The transport was not expected to send {request.GetType().Name}.");
            }

            Sends++;
            return Task.FromResult((TResponse)answer(send));
        }

        public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
