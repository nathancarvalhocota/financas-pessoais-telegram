using System.Net;
using System.Text;
using FinanceBot.Api.Ai;
using FinanceBot.Api.Configuration;
using FinanceBot.Api.Invoices;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class InvoiceStreamingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BodyTransportFailureKeepsOnlyTheStageAndExceptionTypeAndDisposesTheStream(bool telegram)
    {
        var stream = new TrackedStream([1]) { ThrowOnRead = true };
        var handler = new StreamHttp(stream, telegram, false);
        using var http = new HttpClient(handler);
        Task operation = telegram
            ? new TelegramInvoicePhotoClient(http, Options.Create(new TelegramOptions { BotToken = "fake" }), Options.Create(new InvoiceOptions()))
                .DownloadAsync(new("photo", 100, 100, null), CancellationToken.None)
            : new GeminiInvoiceExtractionService(http, Options.Create(new AiOptions { ApiKey = "fake" }), Options.Create(new InvoiceOptions()))
                .ExtractAsync("gemini-3.8-flash", new([1], "image/jpeg"), CancellationToken.None);

        InvoiceProcessingException error = await Assert.ThrowsAsync<InvoiceProcessingException>(() => operation);
        Assert.Equal(telegram ? "download" : "provider", error.Stage);
        Assert.Equal("transport_error", error.Reason);
        Assert.Equal("IOException", error.FailureExceptionType);
        Assert.DoesNotContain("PRIVATE_STREAM", error.ToString());
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageSizeIsBoundedDuringStreamingEvenWithMissingOrFalseLength(bool falselySmallLength)
    {
        var stream = new TrackedStream(new byte[32 * 1024]);
        var handler = new StreamHttp(stream, true, falselySmallLength);
        using var http = new HttpClient(handler);
        var client = new TelegramInvoicePhotoClient(http, Options.Create(new TelegramOptions { BotToken = "fake" }),
            Options.Create(new InvoiceOptions { MaximumImageBytes = 32 }));

        InvoiceProcessingException error = await Assert.ThrowsAsync<InvoiceProcessingException>(() =>
            client.DownloadAsync(new("photo", 100, 100, null), CancellationToken.None));

        Assert.Equal("download", error.Stage);
        Assert.Equal("size_limit", error.Reason);
        Assert.Equal(2, handler.Calls);
        Assert.InRange(stream.Consumed, 1, 32 + 8192);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderResponseIsBoundedAndDisposedWithoutBufferingItsWholeBody(bool falselySmallLength)
    {
        var stream = new TrackedStream(Encoding.UTF8.GetBytes(new string('x', 32 * 1024)));
        var handler = new StreamHttp(stream, false, falselySmallLength);
        using var http = new HttpClient(handler);
        var client = new GeminiInvoiceExtractionService(http, Options.Create(new AiOptions { ApiKey = "fake" }),
            Options.Create(new InvoiceOptions { MaximumResponseBytes = 32 }));

        InvoiceProcessingException error = await Assert.ThrowsAsync<InvoiceProcessingException>(() =>
            client.ExtractAsync("gemini-3.8-flash", new([1], "image/jpeg"), CancellationToken.None));

        Assert.Equal("provider", error.Stage);
        Assert.Equal("size_limit", error.Reason);
        Assert.Equal(1, handler.Calls);
        Assert.InRange(stream.Consumed, 1, 32 + 8192);
        Assert.True(stream.Disposed);
    }

    private sealed class StreamHttp(TrackedStream stream, bool telegram, bool smallLength) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (telegram && request.RequestUri!.AbsolutePath.EndsWith("getFile"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"result\":{\"file_path\":\"photos/file.jpg\"}}") });
            var content = new UnboundedLengthContent(stream);
            if (smallLength) content.Headers.ContentLength = 1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class UnboundedLengthContent(Stream stream) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => stream.CopyToAsync(target);
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(stream);
        protected override void Dispose(bool disposing) { if (disposing) stream.Dispose(); base.Dispose(disposing); }
    }

    private sealed class TrackedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public int Consumed { get; private set; }
        public bool Disposed { get; private set; }
        public bool ThrowOnRead { get; init; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (ThrowOnRead) throw new IOException("PRIVATE_STREAM_FAILURE");
            int count = await base.ReadAsync(buffer, cancellationToken);
            Consumed += count;
            return count;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
