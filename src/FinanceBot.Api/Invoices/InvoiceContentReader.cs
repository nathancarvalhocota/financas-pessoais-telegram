namespace FinanceBot.Api.Invoices;

internal static class InvoiceContentReader
{
    public static async Task<byte[]> ReadAsync(HttpContent content, int maximumBytes, string stage, CancellationToken cancellationToken)
    {
        try { return await ReadCoreAsync(content, maximumBytes, stage, cancellationToken); }
        catch (IOException exception)
        {
            throw new InvoiceProcessingException(stage, "transport_error", failureExceptionType: exception.GetType().Name);
        }
        catch (HttpRequestException exception)
        {
            throw new InvoiceProcessingException(stage, "transport_error", (int?)exception.StatusCode, exception.GetType().Name);
        }
    }

    private static async Task<byte[]> ReadCoreAsync(HttpContent content, int maximumBytes, string stage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maximumBytes)
            throw new InvoiceProcessingException(stage, "size_limit");
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.Length + read > maximumBytes) throw new InvoiceProcessingException(stage, "size_limit");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
