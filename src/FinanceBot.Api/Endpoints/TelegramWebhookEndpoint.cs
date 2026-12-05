using System.Diagnostics;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Models;
using FinanceBot.Api.Commands;
using FinanceBot.Api.Commands.Parsing;
using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Invoices;
using FinanceBot.Api.Configuration;
using FinanceBot.Api.Messaging;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Endpoints;

public static class TelegramWebhookEndpoint
{
    public static IEndpointRouteBuilder MapTelegramWebhookEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost("/telegram/webhook", HandleWebhookAsync)
            .WithName("TelegramWebhook")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status200OK);

        return app;
    }

    private static async Task<IResult> HandleWebhookAsync(
        TelegramWebhookRequest? update,
        HttpRequest request,
        TelegramCommandRouter telegramCommandRouter,
        TelegramMessageSender telegramMessageSender,
        RegisterExpenseInvoiceHandler invoiceHandler,
        IOptions<TelegramOptions> telegramOptions,
        IOptions<InvoiceOptions> invoiceOptions,
        IHostApplicationLifetime lifetime,
        AiWorkQueue aiQueue,
        IModelSelectionRepository models,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ILogger logger = loggerFactory.CreateLogger("TelegramWebhook");
        long started = Stopwatch.GetTimestamp();
        string outcome = "processed";
        string stage = "authentication";
        string? recognizedCommand = null;
        string? exceptionType = null;

        try
        {
            if (!request.Headers.TryGetValue("X-Telegram-Bot-Api-Secret-Token", out var secrets)
                || secrets.Count != 1
                || !string.Equals(secrets[0], telegramOptions.Value.WebhookSecret, StringComparison.Ordinal))
            {
                outcome = "rejected";
                return Results.Unauthorized();
            }

            stage = "validateUpdate";
            if (update?.Message is null)
            {
                outcome = "ignored";
                return Results.Ok();
            }

            bool needsPhotoGuidance = NeedsPhotoGuidance(update.Message.Document);
            if (string.IsNullOrWhiteSpace(update.Message.Text) && update.Message.Photo is not { Length: > 0 } && !needsPhotoGuidance)
            {
                outcome = "ignored";
                return Results.Ok();
            }

            if (update.Message.Chat is null || update.Message.Chat.Id == 0)
            {
                outcome = "ignored";
                return Results.Ok();
            }

            long targetChatId = update.Message.Chat.Id;
            if (!telegramOptions.Value.AllowedChatIds.Contains(targetChatId))
            {
                outcome = "ignored";
                return Results.Ok();
            }

            if (needsPhotoGuidance && string.IsNullOrWhiteSpace(update.Message.Text) && update.Message.Photo is not { Length: > 0 })
            {
                stage = "sendInvoicePhotoGuidance";
                TelegramMessageDelivery delivery = await telegramMessageSender.SendInvoicePartAsync(targetChatId,
                    "Reenvie a nota como FOTO JPEG/PNG, com somente a categoria na legenda (exemplo: Mercado). Nenhuma despesa foi salva.",
                    cancellationToken);
                if (!delivery.Accepted)
                    logger.LogError("Failed to send invoice photo guidance. Stage: {Stage}; exception type: {ExceptionType}; status: {StatusCode}.",
                        stage, delivery.ExceptionType, delivery.StatusCode);
                return Results.Ok();
            }

            DateTimeOffset messageDateUtc = ResolveMessageDateUtc(update.Message, timeProvider);
            if (update.Message.Photo is { Length: > 0 } representations)
            {
                stage = "invoice";
                RegisterExpenseInvoiceResult invoice = await invoiceHandler.HandleAsync(update.Message.Caption,
                    representations.Select(photo => new InvoicePhoto(photo.FileId, photo.Width, photo.Height, photo.FileSize)).ToArray(),
                    messageDateUtc, cancellationToken, lifetime.ApplicationStopping);
                InvoiceFormattedReport report = InvoiceProcessingResponseFormatter.Prepare(invoice);
                stage = "sendInvoiceReport";
                long deliveryStarted = timeProvider.GetTimestamp();
                using var deliveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(invoiceOptions.Value.DeliveryTimeoutSeconds), timeProvider);
                using var deliveryCancellation = CancellationTokenSource.CreateLinkedTokenSource(deliveryDeadline.Token, lifetime.ApplicationStopping);
                int acceptedParts = 0;
                TelegramMessageDelivery? failedDelivery = null;
                foreach (string part in report.Parts)
                {
                    TelegramMessageDelivery delivery;
                    try
                    {
                        delivery = await telegramMessageSender.SendInvoicePartAsync(targetChatId, part, deliveryCancellation.Token)
                            .WaitAsync(deliveryCancellation.Token);
                    }
                    catch (OperationCanceledException exception)
                    {
                        delivery = new(false, ExceptionType: exception.GetType().Name);
                    }
                    if (!delivery.Accepted)
                    {
                        failedDelivery = delivery;
                        break;
                    }
                    acceptedParts++;
                }
                bool hasFailure = failedDelivery is not null || invoice.FailureReason is not null
                    || invoice.FinancialEvaluationUnavailable || report.ExceptionType is not null;
                bool expectedFailure = invoice.FailureReason is "invalid_category" or "preparation_timeout" or "cancelled" or "application_stopping";
                LogLevel level = !hasFailure ? LogLevel.Information
                    : expectedFailure && failedDelivery is null && report.ExceptionType is null ? LogLevel.Warning : LogLevel.Error;
                InvoiceCancellationSource? deliverySource = failedDelivery?.ExceptionType is nameof(TaskCanceledException) or nameof(OperationCanceledException)
                    ? lifetime.ApplicationStopping.IsCancellationRequested ? InvoiceCancellationSource.ApplicationStopping
                        : deliveryDeadline.IsCancellationRequested ? InvoiceCancellationSource.DeliveryTimeout : InvoiceCancellationSource.DependencyCancellation
                    : null;
                logger.Log(level,
                    new EventId(1300, "InvoiceProcessingCompleted"),
                    "Invoice processing completed. Request: {RequestId}; duration ms: {DurationMs}; stage: {Stage}; registration: {Registration}; delivery: {Delivery}; model: {Model}; failure stage: {FailureStage}; reason: {Reason}; detail: {FailureDetail}; exception type: {ExceptionType}; status: {StatusCode}; delivery exception type: {DeliveryExceptionType}; delivery status: {DeliveryStatusCode}; financial exception type: {FinancialExceptionType}; formatting exception type: {FormattingExceptionType}; accepted parts: {AcceptedParts}; planned parts: {PlannedParts}; cancellation source: {CancellationSource}; request aborted: {RequestAborted}; preparation expired: {PreparationExpired}; persistence expired: {PersistenceExpired}; application stopping: {ApplicationStopping}; delivery cancellation source: {DeliveryCancellationSource}; delivery expired: {DeliveryExpired}; selection ms: {SelectionMs}; get file ms: {GetFileMs}; download ms: {DownloadMs}; extraction ms: {ExtractionMs}; validation ms: {ValidationMs}; persistence ms: {PersistenceMs}; financial evaluation ms: {FinancialEvaluationMs}; delivery ms: {DeliveryMs}.",
                    request.HttpContext.TraceIdentifier, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    failedDelivery is not null ? stage : report.ExceptionType is not null ? "formatInvoiceReport"
                        : invoice.FailureStage ?? (invoice.FinancialEvaluationUnavailable ? "financialEvaluation" : "completed"),
                    invoice.State, failedDelivery is null ? "http_accepted" : "failed",
                    ModelCatalog.Contains(invoice.Model ?? string.Empty) ? invoice.Model : null,
                    invoice.FailureStage, invoice.FailureReason,
                    InvoiceFailureDiagnostics.Describe(invoice.FailureStage, invoice.FailureReason, invoice.StatusCode),
                    invoice.FailureExceptionType, invoice.StatusCode,
                    failedDelivery?.ExceptionType, failedDelivery?.StatusCode,
                    invoice.FinancialEvaluationExceptionType, report.ExceptionType, acceptedParts, report.Parts.Count,
                    invoice.CancellationSource, invoice.RequestAborted || cancellationToken.IsCancellationRequested,
                    invoice.PreparationExpired, invoice.PersistenceExpired, invoice.ApplicationStopping || lifetime.ApplicationStopping.IsCancellationRequested,
                    deliverySource, deliveryDeadline.IsCancellationRequested,
                    invoice.Timings.SelectionMs, invoice.Timings.GetFileMs, invoice.Timings.DownloadMs, invoice.Timings.ExtractionMs,
                    invoice.Timings.ValidationMs, invoice.Timings.PersistenceMs, invoice.Timings.FinancialEvaluationMs,
                    timeProvider.GetElapsedTime(deliveryStarted).TotalMilliseconds);
                return Results.Ok();
            }

            string receivedText = update.Message.Text!.Trim();
            // Unknown command tokens can contain private payloads; only log the supported names.
            recognizedCommand = TelegramCommandParser.Parse(receivedText).Name switch
            {
                "/compra" => "/compra",
                "/listar" => "/listar",
                "/deletar" => "/deletar",
                "/limite" => "/limite",
                "/model" => "/model",
                "/ai" => "/ai",
                "/start" => "/start",
                "/info" => "/info",
                _ => null
            };
            stage = "command";

            if (recognizedCommand == "/ai")
            {
                int commandEnd = receivedText.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                string question = commandEnd < 0 ? string.Empty : receivedText[(commandEnd + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(question))
                {
                    stage = "acceptAi";
                    AiAcceptance acceptance = await aiQueue.AcceptAsync(update.UpdateId, targetChatId, question,
                        messageDateUtc, models, cancellationToken);
                    if (acceptance != AiAcceptance.Full)
                    {
                        outcome = acceptance == AiAcceptance.Accepted ? "accepted" : "ignored";
                        return Results.Ok();
                    }
                    stage = "sendMessage";
                    try
                    {
                        await telegramMessageSender.SendMessageAsync(targetChatId, AiWorker.FailureMessage, cancellationToken);
                    }
                    catch (Exception exception)
                    {
                        logger.LogError("Failed to send AI queue notice. Stage: {Stage}; exception type: {ExceptionType}; status: {StatusCode}.",
                            stage, exception.GetType().Name,
                            exception is HttpRequestException httpException ? (int?)httpException.StatusCode : null);
                    }
                    return Results.Ok();
                }
            }

            string responseText = await telegramCommandRouter.RouteMessageAsync(
                receivedText,
                messageDateUtc,
                cancellationToken);

            stage = "sendMessage";
            try
            {
                await telegramMessageSender.SendMessageAsync(
                    targetChatId,
                    responseText,
                    cancellationToken);
            }
            catch (Exception exception)
            {
                // Why: webhook endpoint should remain resilient and still acknowledge Telegram updates.
                logger.LogError(
                    "Failed to send Telegram reply for chat {ChatId}. Stage: {Stage}; exception type: {ExceptionType}; status: {StatusCode}.",
                    targetChatId,
                    "sendMessage",
                    exception.GetType().Name,
                    exception is HttpRequestException httpException ? (int?)httpException.StatusCode : null);
            }

            return Results.Ok();
        }
        catch (Exception exception)
        {
            outcome = "failed";
            exceptionType = exception.GetType().Name;
            throw;
        }
        finally
        {
            logger.Log(
                outcome switch
                {
                    "failed" => LogLevel.Error,
                    "rejected" => LogLevel.Warning,
                    _ => LogLevel.Information
                },
                new EventId(1001, "TelegramWebhookCompleted"),
                "Telegram webhook processing completed. Request: {RequestId}; duration ms: {DurationMs}; outcome: {Outcome}; command: {Command}; stage: {Stage}; exception type: {ExceptionType}.",
                request.HttpContext.TraceIdentifier,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                outcome,
                recognizedCommand,
                stage,
                exceptionType);
        }
    }

    private static bool NeedsPhotoGuidance(TelegramDocumentRequest? document)
    {
        if (document is null) return false;
        string? mimeType = document.MimeType?.Split(';', 2)[0].Trim();
        if (mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true
            || string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrWhiteSpace(mimeType) && !string.Equals(mimeType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return false;

        return Path.GetExtension(document.FileName?.Trim() ?? string.Empty).ToLowerInvariant() is
            ".pdf" or ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff"
            or ".heic" or ".heif" or ".avif" or ".svg" or ".ico" or ".jfif";
    }

    private static DateTimeOffset ResolveMessageDateUtc(TelegramMessageRequest messageRequest, TimeProvider timeProvider)
    {
        if (messageRequest.Date.HasValue)
        {
            return DateTimeOffset.FromUnixTimeSeconds(messageRequest.Date.Value);
        }

        return timeProvider.GetUtcNow();
    }
}
