namespace FinanceBot.Api.Invoices;

internal static class InvoiceFailureDiagnostics
{
    // These hints are application-owned. Never use provider bodies or exception messages here.
    public static string? Describe(string? stage, string? reason, int? statusCode) => reason switch
    {
        null => null,
        "provider_unavailable" => "Gemini is temporarily unavailable (HTTP 503); the service may be overloaded or down. Try later or select another model manually with /model.",
        "missing_api_key" => "Gemini API key is missing. Configure Ai:ApiKey (Ai__ApiKey); switching models does not fix a missing key.",
        "quota_exceeded" => "Gemini returned a quota or rate limit error (HTTP 429). Wait or select another model manually with /model.",
        "provider_authentication" => "Gemini denied access. Check API key restrictions and model permissions; consult /model for manual alternatives.",
        "invalid_model" => "The global model selection is outside the supported catalog. Correct it with /model.",
        "blocked_content" => "Gemini blocked the image response. Review the photo or select another model manually with /model.",
        "empty_content" => "Gemini returned no extraction content. Review the photo or select another model manually with /model.",
        "http_error" when stage == "provider" => statusCode switch
        {
            400 => "Gemini rejected the request (HTTP 400). Check the image request and model configuration; consult /model.",
            404 => "Gemini model or endpoint was not found (HTTP 404). Check configuration or select another model manually with /model.",
            500 => "Gemini returned an internal server error (HTTP 500). Try later or select another model manually with /model.",
            504 => "Gemini returned a gateway timeout (HTTP 504). Try later or select another model manually with /model.",
            _ => "Gemini HTTP request failed. Check the HTTP status or select another model manually with /model."
        },
        "http_error" => "Telegram file retrieval failed. Check the HTTP status; no invoice batch was started.",
        "transport_error" when stage == "provider" => "Gemini transport failed. Check connectivity or select another model manually with /model.",
        "transport_error" => "Telegram file transport failed before extraction completed.",
        "invalid_json" or "invalid_root" or "invalid_response" or "incomplete_response" => "An integration response violated the expected JSON or protocol. Check the failure stage; for Gemini, consult /model.",
        "size_limit" or "request_limit" or "item_limit" or "total_limit" => "Invoice data exceeded a configured or monetary limit. Nothing was silently truncated.",
        "invalid_format" or "invalid_image" or "invalid_photo" => "The image is invalid or unsupported. Send a JPEG/PNG photo with its category as caption.",
        "invalid_category" => "The photo caption must identify a supported category. No extraction or write was started.",
        "preparation_timeout" => "Invoice preparation exceeded its deadline. Late results cannot start persistence.",
        "cancelled" or "operation_timeout" => "An invoice operation was cancelled or timed out. Check CancellationSource and Registration; interruption before persistence saves nothing, while timeout during commit does not prove rollback.",
        "application_stopping" => "The application is stopping. Check the registration state and /listar before resubmitting.",
        "not_saved" => "The invoice batch was not saved: no write began or rollback was confirmed.",
        "commit_unknown" => "The database commit outcome is unknown. Check /listar before resubmitting; assigned IDs are not proof of persistence.",
        "database_error" => "An invoice database operation failed. Check the registration state and /listar before resubmitting.",
        _ => "Invoice processing failed. Check the controlled failure stage, exception type and HTTP status."
    };
}
