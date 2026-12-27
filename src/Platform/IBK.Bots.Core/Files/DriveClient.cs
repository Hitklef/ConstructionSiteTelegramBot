using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Apis.Auth.OAuth2;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Files;

/// <summary>
/// Google Drive API v3 over one <see cref="HttpClient"/> (plan/12 §4; AGENT_GUIDE §4 2026-09-18 on why not the SDK).
/// The service-account key from <c>Drive:CredentialsPath</c> becomes a bearer token through <c>Google.Apis.Auth</c>
/// (cached and refreshed by it); every call goes with <c>supportsAllDrives</c> so that the root may be on a Shared
/// Drive without a code change (plan/12 §4, the quota question). Small files go up in one multipart request; a file
/// above <see cref="ResumableThreshold"/> opens a resumable session and, when the transfer breaks, asks Drive how far
/// it got and continues from there — up to <see cref="MaxResumeRounds"/> times inside one call.
/// </summary>
public sealed partial class DriveClient : IDrive, IDisposable
{
    /// <summary>Above this a resumable session is used (plan/12 §4: "resumable for &gt; 5 MB").</summary>
    public const long ResumableThreshold = 5L * 1024 * 1024;

    /// <summary>SECURITY §4: the Drive upload budget is 120 seconds.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(120);

    internal const int MaxResumeRounds = 3;

    private const string Scope = "https://www.googleapis.com/auth/drive";

    private const string FolderMimeType = "application/vnd.google-apps.folder";

    private const string CommonQuery = "supportsAllDrives=true";

    private static readonly Uri BaseAddress = new("https://www.googleapis.com/");

    // Drive reads UTF-8: a folder called "Витрати" goes as itself, not as \u escapes.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly DriveOptions _options;
    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly ILogger _logger;
    private readonly Lock _credentialGate = new();
    private GoogleCredential? _credential;

    public DriveClient(IOptions<DriveOptions> options, ILogger<DriveClient> logger)
        : this(
            options?.Value ?? throw new ArgumentNullException(nameof(options)),
            new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) },
            tokenSource: null,
            logger)
    {
    }

    /// <summary>For tests: a handler that plays Drive, and a token that is not fetched from Google.</summary>
    internal DriveClient(DriveOptions options, HttpMessageHandler handler, Func<CancellationToken, Task<string>>? tokenSource, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(handler);
        _options = options;
        _http = new HttpClient(handler) { BaseAddress = BaseAddress, Timeout = RequestTimeout };
        _token = tokenSource ?? TokenAsync;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;

    public string RootFolderId => _options.RootFolderId;

    public async Task<Result<string?>> FindFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string query = $"name = '{EscapeQuery(name)}' and '{EscapeQuery(parentId)}' in parents and mimeType = '{FolderMimeType}' and trashed = false";
        string path = $"drive/v3/files?q={Uri.EscapeDataString(query)}&fields=files(id,name)&pageSize=10&{CommonQuery}&includeItemsFromAllDrives=true";
        Result<string> response = await SendAsync(HttpMethod.Get, path, content: null, "files.list", cancellationToken);
        if (!response.IsSuccess)
        {
            return response.Error!;
        }

        FileList? list = Deserialize<FileList>(response.Value);
        DriveFile? match = list?.Files?.FirstOrDefault(file => string.Equals(file.Name, name, StringComparison.Ordinal))
            ?? list?.Files?.FirstOrDefault();
        return match?.Id;
    }

    public async Task<Result<string>> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        using StringContent body = JsonBody(new DriveFile { Name = name, MimeType = FolderMimeType, Parents = [parentId] });
        Result<string> response = await SendAsync(HttpMethod.Post, $"drive/v3/files?{CommonQuery}&fields=id", body, "files.create(folder)", cancellationToken);
        if (!response.IsSuccess)
        {
            return response.Error!;
        }

        DriveFile? created = Deserialize<DriveFile>(response.Value);
        return created is { Id.Length: > 0 }
            ? created.Id
            : Rejected("files.create(folder)", HttpStatusCode.OK, "the response carries no id");
    }

    public Task<Result<DriveUploadResult>> UploadAsync(DriveUploadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Length > ResumableThreshold
            ? UploadResumableAsync(request, cancellationToken)
            : UploadMultipartAsync(request, cancellationToken);
    }

    public async Task<Result> RenameAsync(string fileId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        using StringContent body = JsonBody(new DriveFile { Name = name });
        Result<string> response = await SendAsync(HttpMethod.Patch, $"drive/v3/files/{Uri.EscapeDataString(fileId)}?{CommonQuery}&fields=id", body, "files.update(name)", cancellationToken);
        return response.IsSuccess ? Result.Ok() : Result.Fail(response.Error!);
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The Drive query language escapes a backslash and a quote with a backslash.</summary>
    internal static string EscapeQuery(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    private async Task<Result<DriveUploadResult>> UploadMultipartAsync(DriveUploadRequest request, CancellationToken cancellationToken)
    {
        // multipart/related: the metadata as the first part, the bytes as the second.
        using MultipartContent body = new("related");
        body.Add(JsonBody(new DriveFile { Name = request.Name, Parents = [request.ParentId] }));
        StreamContent bytes = new(new LeaveOpenStream(request.Content));
        bytes.Headers.ContentType = new MediaTypeHeaderValue(request.Mime);
        body.Add(bytes);

        Result<string> response = await SendAsync(HttpMethod.Post, $"upload/drive/v3/files?uploadType=multipart&{CommonQuery}&fields=id,webViewLink", body, "files.create(upload)", cancellationToken);
        return response.IsSuccess ? Uploaded(response.Value, "files.create(upload)") : response.Error!;
    }

    private async Task<Result<DriveUploadResult>> UploadResumableAsync(DriveUploadRequest request, CancellationToken cancellationToken)
    {
        const string operation = "files.create(resumable)";
        Uri? session;
        using (StringContent metadata = JsonBody(new DriveFile { Name = request.Name, Parents = [request.ParentId] }))
        {
            using HttpRequestMessage open = new(HttpMethod.Post, $"upload/drive/v3/files?uploadType=resumable&{CommonQuery}&fields=id,webViewLink") { Content = metadata };
            open.Headers.Add("X-Upload-Content-Type", request.Mime);
            open.Headers.Add("X-Upload-Content-Length", request.Length.ToString(CultureInfo.InvariantCulture));
            Result<HttpResponseMessage> opened = await SendRawAsync(open, operation, cancellationToken);
            if (!opened.IsSuccess)
            {
                return opened.Error!;
            }

            using HttpResponseMessage response = opened.Value;
            session = response.Headers.Location;
            if (session is null)
            {
                return Rejected(operation, response.StatusCode, "the session was opened without a Location header");
            }
        }

        long sent = 0;
        for (int round = 0; round <= MaxResumeRounds; round++)
        {
            request.Content.Position = sent;
            using HttpRequestMessage put = new(HttpMethod.Put, session);
            put.Content = new StreamContent(new LeaveOpenStream(request.Content));
            put.Content.Headers.ContentType = new MediaTypeHeaderValue(request.Mime);
            put.Content.Headers.ContentLength = request.Length - sent;
            if (sent > 0)
            {
                put.Content.Headers.ContentRange = new ContentRangeHeaderValue(sent, request.Length - 1, request.Length);
            }

            Result<HttpResponseMessage> putResult = await SendRawAsync(put, operation, cancellationToken, allowIncomplete: true);
            if (putResult.IsSuccess)
            {
                using HttpResponseMessage response = putResult.Value;
                if ((int)response.StatusCode == 308)
                {
                    // Resume Incomplete: Drive tells how much it has; the next round sends the rest.
                    sent = ReceivedUpTo(response) ?? sent;
                    continue;
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                return Uploaded(body, operation);
            }

            if (!FileCodes.IsTransient(putResult.Error!.Code) || round == MaxResumeRounds)
            {
                return putResult.Error!;
            }

            // The transfer broke; ask the session how far it got before sending again.
            long? received = await QuerySessionAsync(session, request.Length, operation, cancellationToken);
            if (received is null)
            {
                return putResult.Error!;
            }

            sent = received.Value;
            LogResuming(_logger, request.Name, sent, request.Length);
        }

        return Unavailable(operation, "the upload could not be completed");
    }

    /// <summary><c>PUT</c> with <c>Content-Range: bytes */total</c> asks a session what it already holds.</summary>
    private async Task<long?> QuerySessionAsync(Uri session, long total, string operation, CancellationToken cancellationToken)
    {
        using HttpRequestMessage query = new(HttpMethod.Put, session) { Content = new ByteArrayContent([]) };
        query.Content.Headers.ContentRange = new ContentRangeHeaderValue(total);
        query.Content.Headers.ContentLength = 0;
        Result<HttpResponseMessage> answer = await SendRawAsync(query, operation, cancellationToken, allowIncomplete: true);
        if (!answer.IsSuccess)
        {
            return null;
        }

        using HttpResponseMessage response = answer.Value;
        return (int)response.StatusCode == 308 ? ReceivedUpTo(response) ?? 0 : null;
    }

    /// <summary>The bytes a session holds, from its <c>Range: bytes=0-N</c>; none of the header means none of the bytes.</summary>
    private static long? ReceivedUpTo(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Range", out IEnumerable<string>? values))
        {
            return 0;
        }

        string? range = values.FirstOrDefault();
        int dash = range?.LastIndexOf('-') ?? -1;
        return range is not null && dash >= 0 && long.TryParse(range.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long last)
            ? last + 1
            : null;
    }

    private static Result<DriveUploadResult> Uploaded(string body, string operation)
    {
        DriveFile? file = Deserialize<DriveFile>(body);
        return file is { Id.Length: > 0 }
            ? new DriveUploadResult(file.Id, string.IsNullOrWhiteSpace(file.WebViewLink) ? DriveUploadResult.LinkFor(file.Id) : file.WebViewLink)
            : Rejected(operation, HttpStatusCode.OK, "the response carries no id");
    }

    private async Task<Result<string>> SendAsync(HttpMethod method, string path, HttpContent? content, string operation, CancellationToken cancellationToken)
    {
        using HttpRequestMessage message = new(method, new Uri(path, UriKind.Relative)) { Content = content };
        Result<HttpResponseMessage> sent = await SendRawAsync(message, operation, cancellationToken);
        if (!sent.IsSuccess)
        {
            return sent.Error!;
        }

        using HttpResponseMessage response = sent.Value;
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    /// <summary>
    /// One request with the bearer token, mapped to the two failure codes: no answer, a timeout, 5xx and 429 are
    /// "unavailable" (the scheduler will try again); any other non-success is "rejected" (somebody has to look).
    /// With <paramref name="allowIncomplete"/> a 308 is handed back as a success for the resumable protocol.
    /// </summary>
    private async Task<Result<HttpResponseMessage>> SendRawAsync(HttpRequestMessage message, string operation, CancellationToken cancellationToken, bool allowIncomplete = false)
    {
        string token;
        try
        {
            token = await _token(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A key that does not parse, a token endpoint that does not answer — every way this fails is one honest Result.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // A key that is missing or wrong is a configuration to fix; a token endpoint that does not answer is a moment to wait.
            return exception is InvalidOperationException or Google.Apis.Auth.OAuth2.Responses.TokenResponseException
                ? Rejected("oauth2.token", HttpStatusCode.Unauthorized, exception.Message)
                : Unavailable("oauth2.token", exception.Message);
        }

        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage? response = null;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (response.IsSuccessStatusCode || (allowIncomplete && (int)response.StatusCode == 308))
            {
                return response;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            Result<HttpResponseMessage> failure = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests
                ? Unavailable(operation, $"HTTP {(int)response.StatusCode}: {Truncate(body)}")
                : Rejected(operation, response.StatusCode, Truncate(body));
            LogRefused(_logger, operation, (int)response.StatusCode, failure.Error!.Code);
            response.Dispose();
            return failure;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            response?.Dispose();
            LogUnreachable(_logger, exception, operation);
            return Unavailable(operation, exception.Message);
        }
    }

    /// <summary>The bearer token for the service account, cached and refreshed by the Google library.</summary>
    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        GoogleCredential credential = Credential();
        return await ((ITokenAccess)credential).GetAccessTokenForRequestAsync(null, cancellationToken)
            ?? throw new InvalidOperationException("Google returned no access token for the service account.");
    }

    private GoogleCredential Credential()
    {
        lock (_credentialGate)
        {
            if (_credential is not null)
            {
                return _credential;
            }

            string path = _options.CredentialsPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException("Drive:CredentialsPath is empty — the Google service-account key is needed to reach Drive.");
            }

            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"The Google service-account key {path} (Drive:CredentialsPath) does not exist.");
            }

            ServiceAccountCredential serviceAccount;
            try
            {
                // The same reading part 05's import uses: the specific factory refuses a key of another kind by itself.
                serviceAccount = CredentialFactory.FromJson<ServiceAccountCredential>(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{path} (Drive:CredentialsPath) is not a Google service-account key: copy the JSON the Google console produced without editing it.", exception);
            }

            _credential = serviceAccount.ToGoogleCredential().CreateScoped(Scope);
            return _credential;
        }
    }

    private static StringContent JsonBody<T>(T value) => new(JsonSerializer.Serialize(value, Json), Encoding.UTF8, "application/json");

    private static T? Deserialize<T>(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, Json);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static AppError Unavailable(string operation, string detail) =>
        new(FileCodes.DriveUnavailable, ErrorLevel.Error, $"Drive {operation}: {detail}");

    private static AppError Rejected(string operation, HttpStatusCode status, string detail) =>
        new(FileCodes.DriveRejected, ErrorLevel.Error, $"Drive {operation} refused with HTTP {(int)status}: {detail}");

    private static string Truncate(string value) => value.Length <= 300 ? value : value[..300];

    [LoggerMessage(Level = LogLevel.Warning, Message = "Drive {Operation} answered HTTP {Status} ({Code})")]
    private static partial void LogRefused(ILogger logger, string operation, int status, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Drive {Operation} could not be reached")]
    private static partial void LogUnreachable(ILogger logger, Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive upload of {Name} resumes at byte {Sent} of {Total}")]
    private static partial void LogResuming(ILogger logger, string name, long sent, long total);

    private sealed class DriveFile
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? MimeType { get; set; }

        public string[]? Parents { get; set; }

        public string? WebViewLink { get; set; }
    }

    private sealed class FileList
    {
        public DriveFile[]? Files { get; set; }
    }

    /// <summary>
    /// <see cref="StreamContent"/> disposes the stream it was given; the caller's file has to survive that — a
    /// resumable upload reads it again from the byte Drive stopped at — so the content gets this instead.
    /// </summary>
    private sealed class LeaveOpenStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => inner.Read(buffer);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            // Deliberately not disposing the inner stream; only the wrapper's own (empty) state goes.
            base.Dispose(disposing);
        }
    }
}
