using FinanceBot.Api.Messaging;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Ai;

public sealed class AiWorker(AiWorkQueue queue, IServiceScopeFactory scopes, TimeProvider time,
    IOptions<AiOptions> options, ILogger<AiWorker> logger) : BackgroundService
{
    public const string FailureMessage = "Não foi possível concluir esta análise. Tente novamente com um novo /ai.";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (AiWork work in queue.Reader.ReadAllAsync(stoppingToken))
            await ProcessAsync(work, stoppingToken);
    }

    private async Task ProcessAsync(AiWork work, CancellationToken stoppingToken)
    {
        TimeSpan remaining = TimeSpan.FromSeconds(options.Value.TimeoutSeconds) - time.GetElapsedTime(work.AcceptedTimestamp);
        if (remaining <= TimeSpan.Zero || stoppingToken.IsCancellationRequested)
        {
            LogCompleted(work, "expired", "queue", null);
            return;
        }

        using var deadline = new CancellationTokenSource(remaining, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, stoppingToken);
        CancellationToken token = linked.Token;
        string stage = "analysis";
        string outcome = "processed";
        string? failureType = null;
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            var coordinator = scope.ServiceProvider.GetRequiredService<AiQueryCoordinator>();
            string answer = await coordinator.AnswerAsync(work.Question, work.Model, work.Reference, token).WaitAsync(token);
            EnsureRemaining(work, token);
            stage = "sendMessage";
            await scope.ServiceProvider.GetRequiredService<TelegramMessageSender>()
                .SendMessageAsync(work.ChatId, answer, token).WaitAsync(token);
        }
        catch (Exception exception)
        {
            outcome = exception is OperationCanceledException ? "cancelled" : "failed";
            failureType = exception.GetType().Name;
            // A failed or cancelled send must never trigger a second send.
            if (stage != "sendMessage" && HasRemaining(work, token))
            {
                stage = "failureNotice";
                try
                {
                    await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                    EnsureRemaining(work, token);
                    await scope.ServiceProvider.GetRequiredService<TelegramMessageSender>()
                        .SendMessageAsync(work.ChatId, FailureMessage, token).WaitAsync(token);
                }
                catch (Exception sendException)
                {
                    failureType = sendException.GetType().Name;
                }
            }
        }
        finally
        {
            LogCompleted(work, outcome, stage, failureType);
        }
    }

    private bool HasRemaining(AiWork work, CancellationToken token) => !token.IsCancellationRequested
        && time.GetElapsedTime(work.AcceptedTimestamp) < TimeSpan.FromSeconds(options.Value.TimeoutSeconds);

    private void EnsureRemaining(AiWork work, CancellationToken token)
    {
        if (!HasRemaining(work, token)) throw new OperationCanceledException(token);
    }

    private void LogCompleted(AiWork work, string outcome, string stage, string? failureType) => logger.LogInformation(
        new EventId(1200, "AiQueryCompleted"),
        "AI query processing completed. Duration ms: {DurationMs}; outcome: {Outcome}; stage: {Stage}; exception type: {ExceptionType}.",
        time.GetElapsedTime(work.AcceptedTimestamp).TotalMilliseconds, outcome, stage, failureType);
}
