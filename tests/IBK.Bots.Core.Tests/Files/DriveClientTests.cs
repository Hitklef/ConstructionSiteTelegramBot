using System.Net;
using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>
/// The five Drive calls as HTTP (plan/12 §4), against a handler that plays Google: the request shapes the API
/// documents, the two failure codes, and the resumable protocol's "how far did you get?" round.
/// </summary>
public sealed class DriveClientTests
{
    private static readonly DriveOptions Options = new() { RootFolderId = "root-1", CredentialsPath = "unused" };

    [Fact]
    public async Task AFolderIsLookedUpByNameUnderItsParentAsync()
    {
        using StubHandler google = new();
        google.Enqueue(HttpStatusCode.OK, """{"files":[{"id":"f-9","name":"Витрати"}]}""");
        using DriveClient drive = Client(google);

        Result<string?> found = await drive.FindFolderAsync("root-1", "Витрати", CancellationToken.None);

        Assert.True(found.IsSuccess);
        Assert.Equal("f-9", found.Value);
        HttpRequestMessage request = Assert.Single(google.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("Bearer test-token", request.Headers.Authorization!.ToString());
        Assert.StartsWith("https://www.googleapis.com/drive/v3/files?q=", request.RequestUri!.ToString(), StringComparison.Ordinal);
        string query = Uri.UnescapeDataString(request.RequestUri.Query);
        Assert.Contains("name = 'Витрати' and 'root-1' in parents and mimeType = 'application/vnd.google-apps.folder' and trashed = false", query, StringComparison.Ordinal);
        Assert.Contains("supportsAllDrives=true", query, StringComparison.Ordinal);
        Assert.Contains("includeItemsFromAllDrives=true", query, StringComparison.Ordinal);

        google.Enqueue(HttpStatusCode.OK, """{"files":[]}""");
        Result<string?> missing = await drive.FindFolderAsync("root-1", "Немає", CancellationToken.None);
        Assert.True(missing.IsSuccess);
        Assert.Null(missing.Value);
    }

    [Fact]
    public async Task AFolderIsCreatedWithItsParentAndTheFolderMimeTypeAsync()
    {
        using StubHandler google = new();
        google.Enqueue(HttpStatusCode.OK, """{"id":"f-10"}""");
        using DriveClient drive = Client(google);

        Result<string> created = await drive.CreateFolderAsync("f-9", "SON — Сонячний", CancellationToken.None);

        Assert.Equal("f-10", created.Value);
        HttpRequestMessage request = Assert.Single(google.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://www.googleapis.com/drive/v3/files?supportsAllDrives=true&fields=id", request.RequestUri!.ToString());
        Assert.Equal("""{"name":"SON — Сонячний","mimeType":"application/vnd.google-apps.folder","parents":["f-9"]}""", google.Bodies[0]);
    }

    [Fact]
    public async Task ASmallFileGoesUpInOneMultipartRequestAsync()
    {
        using StubHandler google = new();
        google.Enqueue(HttpStatusCode.OK, """{"id":"d-1","webViewLink":"https://drive.google.com/file/d/d-1/view?usp=drivesdk"}""");
        using DriveClient drive = Client(google);
        using MemoryStream content = new(Encoding.ASCII.GetBytes("hello receipt"));

        Result<DriveUploadResult> uploaded = await drive.UploadAsync(new DriveUploadRequest(content, content.Length, "2026-09-18_exp-1_p1.jpg", "image/jpeg", "f-11"), CancellationToken.None);

        Assert.True(uploaded.IsSuccess, uploaded.Error?.ToString());
        Assert.Equal("d-1", uploaded.Value.FileId);
        Assert.Equal("https://drive.google.com/file/d/d-1/view?usp=drivesdk", uploaded.Value.Url);
        HttpRequestMessage request = Assert.Single(google.Requests);
        Assert.Equal("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&supportsAllDrives=true&fields=id,webViewLink", request.RequestUri!.ToString());
        Assert.Equal("multipart/related", google.ContentTypes[0]);
        Assert.Contains("""{"name":"2026-09-18_exp-1_p1.jpg","parents":["f-11"]}""", google.Bodies[0], StringComparison.Ordinal);
        Assert.Contains("Content-Type: image/jpeg", google.Bodies[0], StringComparison.Ordinal);
        Assert.Contains("hello receipt", google.Bodies[0], StringComparison.Ordinal);
        // The caller's stream is still the caller's.
        Assert.True(content.CanRead);
    }

    [Fact]
    public async Task ALargeFileOpensAResumableSessionAndContinuesWhereDriveStoppedAsync()
    {
        using StubHandler google = new();
        google.Enqueue(HttpStatusCode.OK, string.Empty, response => response.Headers.Location = new Uri("https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id=abc"));
        google.Enqueue(HttpStatusCode.ServiceUnavailable, "boom");                                  // the first PUT breaks
        google.Enqueue((HttpStatusCode)308, string.Empty, response => response.Headers.Add("Range", "bytes=0-999")); // "I have 1000 bytes"
        google.Enqueue(HttpStatusCode.OK, """{"id":"d-2"}""");                                        // the rest goes through
        using DriveClient drive = Client(google);
        byte[] bytes = new byte[DriveClient.ResumableThreshold + 1];
        using MemoryStream content = new(bytes);

        Result<DriveUploadResult> uploaded = await drive.UploadAsync(new DriveUploadRequest(content, bytes.Length, "big.jpg", "image/jpeg", "f-11"), CancellationToken.None);

        Assert.True(uploaded.IsSuccess, uploaded.Error?.ToString());
        Assert.Equal("d-2", uploaded.Value.FileId);
        Assert.Equal("https://drive.google.com/file/d/d-2/view", uploaded.Value.Url);
        Assert.Equal(4, google.Requests.Count);

        HttpRequestMessage open = google.Requests[0];
        Assert.Equal(HttpMethod.Post, open.Method);
        Assert.Contains("uploadType=resumable", open.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Equal("image/jpeg", open.Headers.GetValues("X-Upload-Content-Type").Single());
        Assert.Equal(bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), open.Headers.GetValues("X-Upload-Content-Length").Single());

        Assert.Equal(HttpMethod.Put, google.Requests[1].Method);
        Assert.Equal("upload_id=abc", google.Requests[1].RequestUri!.Query.Split('&').Last());
        Assert.Equal(bytes.Length, google.ContentLengths[1]);

        // The status query carries "bytes */total", the continuation carries the rest of the range.
        Assert.Equal($"bytes */{bytes.Length}", google.ContentRanges[2]);
        Assert.Equal($"bytes 1000-{bytes.Length - 1}/{bytes.Length}", google.ContentRanges[3]);
        Assert.Equal(bytes.Length - 1000, google.ContentLengths[3]);
    }

    [Fact]
    public async Task ARenameIsAPatchOfTheNameAsync()
    {
        using StubHandler google = new();
        google.Enqueue(HttpStatusCode.OK, """{"id":"d-1"}""");
        using DriveClient drive = Client(google);

        Result renamed = await drive.RenameAsync("d-1", "2026-09-18_РН-4512_p1.jpg", CancellationToken.None);

        Assert.True(renamed.IsSuccess);
        HttpRequestMessage request = Assert.Single(google.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("https://www.googleapis.com/drive/v3/files/d-1?supportsAllDrives=true&fields=id", request.RequestUri!.ToString());
        Assert.Equal("""{"name":"2026-09-18_РН-4512_p1.jpg"}""", google.Bodies[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, FileCodes.DriveUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, FileCodes.DriveUnavailable)]
    [InlineData(HttpStatusCode.NotFound, FileCodes.DriveRejected)]
    [InlineData(HttpStatusCode.Forbidden, FileCodes.DriveRejected)]
    public async Task AFailureIsEitherTryLaterOrFixTheConfigurationAsync(HttpStatusCode status, string expectedCode)
    {
        using StubHandler google = new();
        google.Enqueue(status, """{"error":{"message":"File not found: root-1."}}""");
        using DriveClient drive = Client(google);

        Result<string?> answer = await drive.FindFolderAsync("root-1", "x", CancellationToken.None);

        Assert.False(answer.IsSuccess);
        Assert.Equal(expectedCode, answer.Error!.Code);
        Assert.Contains(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), answer.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("File not found", answer.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoAnswerAtAllIsUnavailableAsync()
    {
        using StubHandler google = new();
        google.Throw(new HttpRequestException("connection refused"));
        using DriveClient drive = Client(google);

        Result<string> created = await drive.CreateFolderAsync("root-1", "x", CancellationToken.None);

        Assert.Equal(FileCodes.DriveUnavailable, created.Error!.Code);
        Assert.Contains("connection refused", created.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AKeyThatCannotBeReadIsRejectedNotRetriedAsync()
    {
        using StubHandler google = new();
        using DriveClient drive = new(new DriveOptions { RootFolderId = "root-1", CredentialsPath = Path.Combine(Path.GetTempPath(), "does-not-exist.json") }, google, tokenSource: null, NullLogger.Instance);

        Result<string?> answer = await drive.FindFolderAsync("root-1", "x", CancellationToken.None);

        Assert.Equal(FileCodes.DriveRejected, answer.Error!.Code);
        Assert.Contains("does not exist", answer.Error.Detail, StringComparison.Ordinal);
        Assert.Empty(google.Requests);
    }

    [Fact]
    public void TheQueryLanguageEscapesQuotesAndBackslashes() =>
        Assert.Equal("O\\'Brien \\\\ Co", DriveClient.EscapeQuery("O'Brien \\ Co"));

    private static DriveClient Client(StubHandler handler) =>
        new(Options, handler, static _ => Task.FromResult("test-token"), NullLogger.Instance);

    /// <summary>Plays Google: answers in the order they were queued and keeps what was asked.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _answers = new();

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public List<string?> ContentTypes { get; } = [];

        public List<long?> ContentLengths { get; } = [];

        public List<string?> ContentRanges { get; } = [];

        public void Enqueue(HttpStatusCode status, string body, Action<HttpResponseMessage>? configure = null) =>
            _answers.Enqueue(() =>
            {
                HttpResponseMessage response = new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                configure?.Invoke(response);
                return response;
            });

        public void Throw(Exception exception) => _answers.Enqueue(() => throw exception);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            ContentTypes.Add(request.Content?.Headers.ContentType?.MediaType);
            ContentLengths.Add(request.Content?.Headers.ContentLength);
            ContentRanges.Add(request.Content?.Headers.ContentRange?.ToString());
            if (_answers.Count == 0)
            {
                throw new InvalidOperationException($"No answer queued for {request.Method} {request.RequestUri}.");
            }

            return _answers.Dequeue()();
        }
    }
}
