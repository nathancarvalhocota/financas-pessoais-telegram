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

            if (string.IsNullOrWhiteSpace(update.Message.Text) && update.Message.Photo is not { Length: > 0 })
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

            DateTimeOffset messageDateUtc = ResolveMessageDateUtc(update.Message, timeProvider);
            if (update.Message.Photo is { Length: > 0 } representations)
            {
                stage = "invoice";
                RegisterExpenseInvoiceResult invoice = await invoiceHandler.HandleAsync(update.Message.Caption,
                    representations.Select(photo => new InvoicePhoto(photo.FileId, photo.Width, photo.Height, photo.FileSize)).ToArray(),
                    messageDateUtc, cancellationToken);
                logger.LogInformation("Invoice processing completed. Stage: {Stage}; registration: {Registration}; reason: {Reason}; status: {StatusCode}.",
                    invoice.FailureStage ?? "completed", invoice.State, invoice.FailureReason, invoice.StatusCode);
                stage = "sendInvoiceReport";
                try
                {
                    foreach (string part in InvoiceProcessingResponseFormatter.Format(invoice))
                        await telegramMessageSender.SendMessageAsync(targetChatId, part, cancellationToken);
                }
                catch (Exception exception)
                {
                    logger.LogError("Failed to send invoice report. Stage: {Stage}; exception type: {ExceptionType}; status: {StatusCode}.",
                        stage, exception.GetType().Name, exception is HttpRequestException http ? (int?)http.StatusCode : null);
                }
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

    private static DateTimeOffset ResolveMessageDateUtc(TelegramMessageRequest messageRequest, TimeProvider timeProvider)
    {
        if (messageRequest.Date.HasValue)
        {
            return DateTimeOffset.FromUnixTimeSeconds(messageRequest.Date.Value);
        }

        return timeProvider.GetUtcNow();
    }
}
