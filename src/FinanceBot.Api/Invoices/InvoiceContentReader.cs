namespace FinanceBot.Api.Invoices;

internal static class InvoiceContentReader
{
    public static async Task<byte[]> ReadAsync(HttpContent content, int maximumBytes, string stage, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maximumBytes)
            throw new InvoiceProcessingException(stage, "size_limit");
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maximumBytes) throw new InvoiceProcessingException(stage, "size_limit");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
