using System.Text.Json;
using FinanceBot.Api.Configuration;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Invoices;

public sealed record InvoicePhoto(string FileId, int Width, int Height, long? FileSize);

public sealed class TelegramInvoicePhotoClient(HttpClient httpClient, IOptions<TelegramOptions> telegram, IOptions<InvoiceOptions> options)
{
    public async Task<InvoiceImage> DownloadAsync(InvoicePhoto photo, CancellationToken cancellationToken, Action<string>? stageChanged = null)
    {
        string stage = "getFile";
        stageChanged?.Invoke(stage);
        try
        {
            if (string.IsNullOrWhiteSpace(photo.FileId) || photo.Width <= 0 || photo.Height <= 0)
                throw new InvoiceProcessingException("getFile", "invalid_photo");
            CheckSize(photo.FileSize);
            string token = telegram.Value.BotToken;
            using HttpResponseMessage infoResponse = await httpClient.GetAsync(
                $"https://api.telegram.org/bot{token}/getFile?file_id={Uri.EscapeDataString(photo.FileId)}",
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!infoResponse.IsSuccessStatusCode)
                throw new InvoiceProcessingException("getFile", "http_error", (int)infoResponse.StatusCode);
            byte[] metadata = await InvoiceContentReader.ReadAsync(infoResponse.Content, 64 * 1024, "getFile", cancellationToken);
            using JsonDocument info = JsonDocument.Parse(metadata);
            JsonElement root = info.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("file_path", out var path) || path.ValueKind != JsonValueKind.String)
                throw new InvoiceProcessingException("getFile", "invalid_response");
            string? filePath = path.GetString();
            if (string.IsNullOrWhiteSpace(filePath) || filePath.StartsWith('/') || filePath.Contains('\\')
                || filePath.Split('/').Any(segment => segment is ".." or ".") || filePath.Contains('?') || filePath.Contains('#') || filePath.Contains(':'))
                throw new InvoiceProcessingException("getFile", "invalid_path");
            if (result.TryGetProperty("file_size", out var size))
            {
                if (size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long declared)) throw new InvoiceProcessingException("getFile", "invalid_size");
                CheckSize(declared);
            }
            string extension = Path.GetExtension(filePath).ToLowerInvariant();
            stage = "download";
            stageChanged?.Invoke(stage);
            if (extension is not (".jpg" or ".jpeg" or ".png")) throw new InvoiceProcessingException("download", "invalid_format");
            using HttpResponseMessage download = await httpClient.GetAsync(
                $"https://api.telegram.org/file/bot{token}/{string.Join('/', filePath.Split('/').Select(Uri.EscapeDataString))}",
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!download.IsSuccessStatusCode) throw new InvoiceProcessingException("download", "http_error", (int)download.StatusCode);
            byte[] bytes = await InvoiceContentReader.ReadAsync(download.Content, options.Value.MaximumImageBytes, "download", cancellationToken);
            bool png = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            bool jpeg = bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255;
            if (extension == ".png" ? !png : !jpeg) throw new InvoiceProcessingException("download", "invalid_format");
            string mime = png ? "image/png" : "image/jpeg";
            string? declaredMime = download.Content.Headers.ContentType?.MediaType;
            if (declaredMime is not null && declaredMime != "application/octet-stream" && !string.Equals(mime, declaredMime, StringComparison.OrdinalIgnoreCase))
                throw new InvoiceProcessingException("download", "invalid_format");
            return new InvoiceImage(bytes, mime);
        }
        catch (HttpRequestException exception)
        {
            throw new InvoiceProcessingException(stage, "transport_error", (int?)exception.StatusCode, exception.GetType().Name);
        }
        catch (JsonException exception)
        {
            throw new InvoiceProcessingException(stage, "invalid_json", failureExceptionType: exception.GetType().Name);
        }
    }

    private void CheckSize(long? size)
    {
        if (size is <= 0 || size > options.Value.MaximumImageBytes) throw new InvoiceProcessingException("getFile", "size_limit");
    }
}
