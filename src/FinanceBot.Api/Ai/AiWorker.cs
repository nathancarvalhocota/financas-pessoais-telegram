using FinanceBot.Api.Messaging;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Ai;

public sealed class AiWorker(AiWorkQueue queue, IServiceScopeFactory scopes, TimeProvider time,
    IOptions<AiOptions> options, ILogger<AiWorker> logger) : BackgroundService
{
    public const string FailureMessage = "Não foi possível concluir esta análise. Tente novamente com um novo /ai.";
    public const string UnavailableToolMessage = "Não tenho uma ferramenta disponível para responder a essa solicitação. Posso consultar despesas registradas, totais, categorias, médias e comparar períodos.\n\nEx.: /ai Quanto gastei neste mês?\nEx.: /ai Compare o ciclo passado com o anterior a ele.\nUse /info para ver os comandos disponíveis.";
    public const string InvalidArgumentsMessage = "Não consegui interpretar os parâmetros desta consulta. Envie um novo /ai com os períodos e filtros explícitos.\n\nEx.: /ai Compare o ciclo passado com o anterior a ele.\nOu informe datas, por exemplo: /ai Compare 15/09/2026 a 14/10/2026 com 15/08/2026 a 14/09/2026.\nPara filtrar, use uma categoria existente, como Mercado.";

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
            LogCompleted(work, "expired", "queue", new FailureDetails("queue", stoppingToken.IsCancellationRequested ? "application_stopping" : "deadline_exceeded",
                stoppingToken.IsCancellationRequested ? "Application is stopping." : "AI query deadline expired while waiting in the queue.", null, null));
            return;
        }

        using var deadline = new CancellationTokenSource(remaining, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, stoppingToken);
        CancellationToken token = linked.Token;
        string stage = "resolve";
        string outcome = "processed";
        FailureDetails? failure = null;
        string? noticeExceptionType = null;
        int? noticeStatusCode = null;
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            var coordinator = scope.ServiceProvider.GetRequiredService<AiQueryCoordinator>();
            string answer = await coordinator.AnswerAsync(work.Question, work.Model, work.Reference, token,
                reportStage: currentStage => stage = currentStage).WaitAsync(token);
            EnsureRemaining(work, token);
            stage = "sendMessage";
            await scope.ServiceProvider.GetRequiredService<TelegramMessageSender>()
                .SendMessageAsync(work.ChatId, answer, token).WaitAsync(token);
        }
        catch (Exception exception)
        {
            outcome = exception is OperationCanceledException ? "cancelled" : "failed";
            failure = DescribeFailure(exception, stage, stoppingToken.IsCancellationRequested,
                deadline.IsCancellationRequested || !HasRemaining(work, CancellationToken.None));
            // A failed or cancelled send must never trigger a second send.
            if (stage != "sendMessage" && HasRemaining(work, token))
            {
                stage = "failureNotice";
                try
                {
                    await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                    EnsureRemaining(work, token);
                    string notice = FormatFailureNotice(failure);
                    await scope.ServiceProvider.GetRequiredService<TelegramMessageSender>()
                        .SendMessageAsync(work.ChatId, notice, token).WaitAsync(token);
                }
                catch (Exception sendException)
                {
                    noticeExceptionType = sendException.GetType().Name;
                    noticeStatusCode = sendException is HttpRequestException httpException ? (int?)httpException.StatusCode : null;
                }
            }
        }
        finally
        {
            LogCompleted(work, outcome, stage, failure, noticeExceptionType, noticeStatusCode);
        }
    }

    private bool HasRemaining(AiWork work, CancellationToken token) => !token.IsCancellationRequested
        && time.GetElapsedTime(work.AcceptedTimestamp) < TimeSpan.FromSeconds(options.Value.TimeoutSeconds);

    private void EnsureRemaining(AiWork work, CancellationToken token)
    {
        if (!HasRemaining(work, token)) throw new OperationCanceledException(token);
    }

    private static string FormatFailureNotice(FailureDetails failure) => failure.Reason switch
    {
        "tool_unavailable" => UnavailableToolMessage,
        "invalid_tool_arguments" => InvalidArgumentsMessage,
        "missing_api_key" => "A chave Gemini não está configurada. Configure Ai__ApiKey para usar /ai. Trocar o modelo não corrige a chave ausente.",
        "provider_http_error" => (failure.StatusCode switch
        {
            400 => "O Google/Gemini recusou a solicitação (HTTP 400). Confira a pergunta e a configuração do modelo.",
            401 or 403 => "O Google/Gemini recusou a chave ou as permissões de acesso. Confira a configuração de Ai__ApiKey e o acesso ao modelo.",
            404 => "O modelo ou endpoint do Google/Gemini não foi encontrado (HTTP 404).",
            429 => "O Google/Gemini atingiu um limite de uso ou cota (HTTP 429). Aguarde antes de tentar uma nova análise.",
            500 => "O Google/Gemini retornou um erro interno (HTTP 500). Tente novamente mais tarde.",
            502 => "A comunicação com o Google/Gemini falhou (HTTP 502). Tente novamente mais tarde.",
            503 => "O Google/Gemini está temporariamente indisponível (HTTP 503), possivelmente por sobrecarga. Tente novamente mais tarde.",
            504 => "O atendimento do Google/Gemini excedeu o tempo limite (HTTP 504). Tente novamente mais tarde.",
            null => "Falha de comunicação com o Google/Gemini. Tente novamente mais tarde.",
            _ => FailureMessage
        }) + ModelAlternative,
        "invalid_json" or "invalid_provider_response" => "O Google/Gemini retornou uma resposta inválida, incompleta ou fora dos limites desta análise." + ModelAlternative,
        "invalid_final_answer" => "A resposta do Google/Gemini ficou vazia ou excedeu o limite de tamanho. Envie um novo /ai com uma pergunta mais específica." + ModelAlternative,
        "database_error" => "Não foi possível consultar o banco de dados nesta análise. Tente novamente mais tarde com um novo /ai.",
        "operation_cancelled" => "A análise foi cancelada antes de concluir. Envie um novo /ai para tentar novamente.",
        _ => FailureMessage
    };

    private const string ModelAlternative = "\n\nUse /model para ver as opções e /model <modelo> para tentar outro modelo manualmente.";

    private static FailureDetails DescribeFailure(Exception exception, string stage, bool stopping, bool expired)
    {
        var validation = FinancialToolValidation.Describe(exception);
        // Only application-owned descriptions are logged; exception messages and bodies may contain private data.
        (string reason, string detail) = exception switch
        {
            GeminiConfigurationException => ("missing_api_key", GeminiConfigurationException.ConfigurationHint),
            OperationCanceledException when stopping => ("application_stopping", "Application is stopping."),
            OperationCanceledException when expired => ("deadline_exceeded", "AI query exceeded its total deadline."),
            OperationCanceledException => ("operation_cancelled", "An AI query operation was cancelled."),
            HttpRequestException http when stage == "provider" => ("provider_http_error", http.StatusCode switch
            {
                System.Net.HttpStatusCode.BadRequest => "Gemini rejected the request (HTTP 400). Check request and model configuration.",
                System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => "Gemini denied access. Check API key restrictions and permissions.",
                System.Net.HttpStatusCode.NotFound => "Gemini model or endpoint was not found (HTTP 404).",
                System.Net.HttpStatusCode.TooManyRequests => "Gemini returned a quota or rate limit error (HTTP 429).",
                System.Net.HttpStatusCode.InternalServerError => "Gemini returned an internal server error (HTTP 500). Try later or select another model manually with /model.",
                System.Net.HttpStatusCode.ServiceUnavailable => "Gemini is temporarily unavailable (HTTP 503); the service may be overloaded or down. Try later or select another model manually with /model.",
                System.Net.HttpStatusCode.GatewayTimeout => "Gemini returned a gateway timeout (HTTP 504). Try later or select another model manually with /model.",
                null => "Gemini transport failed before an HTTP status was available.",
                _ => "Gemini HTTP request failed; check the status code."
            }),
            HttpRequestException when stage == "sendMessage" => ("telegram_http_error", "Telegram response delivery failed; check the status code."),
            HttpRequestException => ("http_error", "An external HTTP request failed; check the status code."),
            System.Text.Json.JsonException => ("invalid_json", "A JSON payload could not be processed."),
            InvalidDataException when stage == "finalAnswer" => ("invalid_final_answer", "The final answer is empty or exceeds the allowed length."),
            InvalidDataException when stage == "financialTool" && validation.Unavailable => ("tool_unavailable", validation.Detail!),
            InvalidDataException when stage == "financialTool" => ("invalid_tool_arguments", validation.Detail ?? "A financial tool name or its arguments were rejected."),
            InvalidDataException => ("invalid_provider_response", "The provider response violated the protocol or payload limits."),
            System.Data.Common.DbException => ("database_error", "A database operation failed."),
            _ => ("unexpected_error", "An unexpected application error occurred; check the failure stage and exception type.")
        };
        return new FailureDetails(stage, reason, detail, exception.GetType().Name,
            exception is HttpRequestException httpException ? (int?)httpException.StatusCode : null,
            validation.ToolName, validation.Code, validation.Field);
    }

    private void LogCompleted(AiWork work, string outcome, string stage, FailureDetails? failure,
        string? noticeExceptionType = null, int? noticeStatusCode = null) => logger.Log(
        outcome == "failed" ? LogLevel.Error : outcome is "cancelled" or "expired" ? LogLevel.Warning : LogLevel.Information,
        new EventId(1200, "AiQueryCompleted"),
        "AI query processing completed. Duration ms: {DurationMs}; outcome: {Outcome}; stage: {Stage}; failure stage: {FailureStage}; reason: {FailureReason}; detail: {FailureDetail}; tool: {ToolName}; validation: {ValidationCode}; field: {ValidationField}; exception type: {ExceptionType}; status: {StatusCode}; notice exception type: {NoticeExceptionType}; notice status: {NoticeStatusCode}.",
        time.GetElapsedTime(work.AcceptedTimestamp).TotalMilliseconds, outcome, stage,
        failure?.Stage, failure?.Reason, failure?.Detail, failure?.ToolName, failure?.ValidationCode, failure?.ValidationField,
        failure?.ExceptionType, failure?.StatusCode, noticeExceptionType, noticeStatusCode);

    private sealed record FailureDetails(string Stage, string Reason, string Detail, string? ExceptionType, int? StatusCode,
        string? ToolName = null, string? ValidationCode = null, string? ValidationField = null);
}
