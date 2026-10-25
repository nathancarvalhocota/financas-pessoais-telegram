using System.Globalization;
using System.Text;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Categories;

namespace FinanceBot.Api.Commands.Formatting;

public static class InvoiceProcessingResponseFormatter
{
    public static IReadOnlyList<string> Format(RegisterExpenseInvoiceResult result) => Prepare(result).Parts;

    public static InvoiceFormattedReport Prepare(RegisterExpenseInvoiceResult result)
    {
        try { return Build(result); }
        catch (Exception exception) when (result.State is InvoiceRegistrationState.Confirmed or InvoiceRegistrationState.PartiallyConfirmed or InvoiceRegistrationState.Unknown)
        {
            // Once a commit is confirmed or uncertain, presentation cannot ask for another execution.
            var text = new StringBuilder(result.State == InvoiceRegistrationState.Unknown
                ? "Resultado da gravação desconhecido. Total registrado desconhecido.\n"
                : "Despesas registradas (relatório complementar indisponível):\n");
            if (result.Model is not null) text.AppendLine($"Modelo: {result.Model}");
            foreach (InvoiceRegisteredExpense expense in result.Expenses)
                text.AppendLine($"ID {expense.Id}: {expense.Description} — R$ {Money(expense.Amount)}");
            text.Append("Confira /listar antes de reenviar. A falha do relatório não desfaz registros; reenviar pode duplicar despesas.");
            return new(Split(text.ToString()), exception.GetType().Name);
        }
    }

    private static InvoiceFormattedReport Build(RegisterExpenseInvoiceResult result)
    {
        string? formattingExceptionType = null;
        var text = new StringBuilder("Importação de nota\n");
        if (result.Category is { } category) text.AppendLine($"Categoria: {CategoryCatalog.GetDisplayName(category)}");
        if (result.Model is not null) text.AppendLine($"Modelo: {result.Model}");
        if (result.FailureReason == "invalid_category")
        {
            text.AppendLine("Envie novamente a foto com somente a categoria na legenda. Nenhuma despesa foi salva.");
            text.Append("Categorias: ").AppendJoin(", ", CategoryCatalog.GetAll().Select(CategoryCatalog.GetDisplayName));
        }
        else
        {
            text.AppendLine(result.State switch
            {
                InvoiceRegistrationState.Confirmed => "Despesas registradas:",
                InvoiceRegistrationState.PartiallyConfirmed => "Despesas registradas parcialmente; há rejeições ou problemas de leitura:",
                InvoiceRegistrationState.Unknown => "Resultado da gravação desconhecido. Total registrado desconhecido. Confira /listar antes de reenviar.",
                _ => "Nenhuma despesa foi salva."
            });
            foreach (InvoiceRegisteredExpense expense in result.Expenses)
            {
                text.AppendLine($"ID {expense.Id}: {expense.Description} — R$ {expense.Amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR"))}");
                if (!string.Equals(expense.Description, expense.OriginalDescription, StringComparison.Ordinal))
                    text.AppendLine($"Original: {expense.OriginalDescription}");
            }
            text.AppendLine($"Itens elegíveis extraídos: {result.EligibleItems.Count}; rejeitados: {result.RejectedItems.Count}; despesas confirmadas: {result.Expenses.Count}.");
            if (result.State is InvoiceRegistrationState.NotSaved or InvoiceRegistrationState.Unknown && result.EligibleItems.Count > 0)
            {
                text.AppendLine("Itens elegíveis extraídos (não confirmados como registrados):");
                foreach (InvoiceEligibleItem item in result.EligibleItems)
                {
                    text.AppendLine($"Item {item.Sequence}: {item.Description} — R$ {Money(item.Amount)}");
                    if (!string.Equals(item.Description, item.OriginalDescription, StringComparison.Ordinal))
                        text.AppendLine($"Original: {item.OriginalDescription}");
                }
            }
            if (result.RejectedItems.Count > 0)
            {
                text.AppendLine("Itens rejeitados (não registrados):");
                foreach (InvoiceRejectedItem item in result.RejectedItems)
                {
                    string position = item.Position is { } value ? $" (posição na nota: {value})" : "";
                    text.AppendLine($"Item {item.Sequence}{position}: {item.OriginalDescription ?? "(sem identificação legível)"}");
                    text.AppendLine($"Motivos: {string.Join("; ", item.Reasons.Select(Rejection))}");
                }
            }
            InvoiceReconciliation reconciliation = result.Reconciliation;
            text.AppendLine($"Total geral da nota: {Amount(reconciliation.InvoiceTotal, "indisponível ou não confiável")}");
            text.AppendLine($"Soma elegível extraída: {Amount(reconciliation.EligibleTotal, "indisponível")}");
            text.AppendLine($"Total registrado confirmado: {Amount(reconciliation.RegisteredTotal, "desconhecido")}");
            text.AppendLine($"Diferença nota - soma elegível: {Amount(reconciliation.InvoiceMinusEligible, "indisponível")}");
            text.AppendLine($"Diferença elegível - registrado: {Amount(reconciliation.EligibleMinusRegistered, "indisponível")}");
            text.AppendLine(reconciliation.State switch
            {
                InvoiceReconciliationState.Consistent => "Conferência de totais: consistente em centavos. Isso não comprova leitura completa da nota.",
                InvoiceReconciliationState.Divergent => "Conferência de totais: divergente. Valores não foram ajustados; a diferença não determina sua causa.",
                _ => "Conferência de totais: impossível com as bases disponíveis."
            });
            foreach (string issue in result.Issues) text.AppendLine($"Aviso: {issue}");
            try
            {
                if (result.Progress is { } progress)
                    text.AppendLine(ExpenseFinancialFeedbackFormatter.FormatProgress(progress));
                if (result.Alert is { } alert)
                    text.AppendLine(ExpenseFinancialFeedbackFormatter.FormatAlert(alert));
            }
            catch (Exception exception)
            {
                formattingExceptionType = exception.GetType().Name;
                text.AppendLine("Aviso: apresentação de limite e alerta indisponível. As despesas acima continuam confirmadas; confira /listar e não repita o registro por esse aviso.");
            }
            if (result.FinancialEvaluationUnavailable)
                text.AppendLine("Aviso: avaliação de limite e alerta indisponível. As despesas acima continuam confirmadas; não repita o registro por esse aviso.");
            if (result.FailureReason is not null)
                text.AppendLine(FailureMessage(result));
            text.Append("Confira /listar; corrija com /compra ou /deletar <ID>. Reenviar a nota inteira pode duplicar despesas já salvas.");
        }
        return new(Split(text.ToString()), formattingExceptionType);
    }

    private static string FailureMessage(RegisterExpenseInvoiceResult result) => result.FailureReason switch
    {
        "missing_api_key" => "A chave Gemini não está configurada. Configure Ai:ApiKey (Ai__ApiKey). Trocar /model não corrige a chave ausente.",
        "quota_exceeded" => "Limite ou cota do provedor atingido (HTTP 429). Consulte /model para trocar manualmente, se outra opção estiver disponível na conta.",
        "provider_authentication" => "O provedor recusou a chave ou o acesso ao modelo. Confira Ai__ApiKey e as permissões; consulte /model para troca manual quando apropriado.",
        "provider_unavailable" => "O Google/Gemini está temporariamente indisponível (HTTP 503), possivelmente por sobrecarga. Aguarde e tente novamente mais tarde, ou use /model para escolher outro modelo manualmente.",
        "blocked_content" => "O provedor bloqueou a leitura da imagem. Confira a foto ou use /model para escolher outro modelo manualmente.",
        "empty_content" => "O provedor não retornou conteúdo de leitura. Confira a foto ou use /model para escolher outro modelo manualmente.",
        "preparation_timeout" => "O prazo de preparação da foto esgotou antes da gravação.",
        "operation_timeout" => "Uma operação excedeu seu tempo limite. Confira o estado de gravação acima e /listar antes de reenviar.",
        "cancelled" when result.State == InvoiceRegistrationState.NotSaved => "A leitura da nota foi interrompida antes da gravação. Você pode enviar uma nova foto.",
        "cancelled" => "O processamento foi cancelado. Confira o estado de gravação acima e /listar antes de reenviar.",
        "application_stopping" => "A aplicação está sendo encerrada. Confira o estado de gravação acima e /listar antes de reenviar.",
        "transport_error" when result.FailureStage == "provider" => "Falha de comunicação com o Google/Gemini. Confira a conexão ou use /model para escolher outro modelo manualmente.",
        "transport_error" => "Falha de transporte na obtenção ou leitura da foto. Confira a conexão e tente novamente mais tarde.",
        "http_error" when result.FailureStage == "provider" => $"O Google/Gemini retornou uma falha HTTP (status {result.StatusCode}). Aguarde ou use /model para escolher outro modelo manualmente.",
        "http_error" => $"Falha HTTP na obtenção da foto (status {result.StatusCode}). Confira a conexão e tente novamente mais tarde.",
        "size_limit" or "request_limit" or "item_limit" => "O arquivo, a requisição, a resposta ou a quantidade de linhas excedeu um limite configurado. Nada foi truncado; confira a foto.",
        "invalid_format" or "invalid_image" => "Formato de imagem inválido. Envie a nota como foto JPEG ou PNG.",
        "invalid_json" or "invalid_root" or "invalid_response" or "incomplete_response" => "A leitura retornou JSON ou conteúdo inválido/incompleto. Confira a foto e consulte /model para troca manual quando apropriado.",
        "invalid_model" => "A seleção global de modelo é inválida. Consulte /model e escolha uma opção do catálogo.",
        "commit_unknown" => "O banco não confirmou o resultado da gravação. Consulte /listar antes de qualquer reenvio.",
        "not_saved" => "A gravação não foi concluída e nenhuma despesa desse lote foi salva.",
        "database_error" => "Falha de banco. Confira o estado de gravação acima e consulte /listar antes de reenviar.",
        _ => $"Não foi possível concluir a etapa {result.FailureStage}. Confira o estado de gravação acima e /listar antes de reenviar."
    };

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR"));
    private static string Amount(decimal? amount, string unavailable) => amount is { } value ? $"R$ {Money(value)}" : unavailable;

    private static string Rejection(InvoiceRejectionReason reason) => reason switch
    {
        InvoiceRejectionReason.InvalidFields => "campos da linha inválidos",
        InvoiceRejectionReason.OriginalUnreadable => "descrição original ausente ou ilegível",
        InvoiceRejectionReason.MissingLineTotal => "total explícito da linha ausente ou ilegível",
        InvoiceRejectionReason.InvalidLineTotal => "total da linha inválido",
        InvoiceRejectionReason.UncertainLineTotal => "total da linha incerto",
        InvoiceRejectionReason.NonPositiveLineTotal => "total da linha deve ser positivo",
        InvoiceRejectionReason.FractionalCent => "valor com fração adicional de centavo",
        InvoiceRejectionReason.DescriptionTooLong => "descrição escolhida acima de 255 caracteres",
        InvoiceRejectionReason.AmountNotRepresentable => "valor não pode ser preservado em centavos no armazenamento atual",
        _ => "item recusado pelas regras de despesa"
    };

    public static IReadOnlyList<string> Split(string text)
    {
        var parts = new List<string>();
        int offset = 0;
        while (offset < text.Length)
        {
            int count = Math.Min(4096, text.Length - offset);
            if (offset + count < text.Length && char.IsHighSurrogate(text[offset + count - 1]) && char.IsLowSurrogate(text[offset + count])) count--;
            parts.Add(text.Substring(offset, count));
            offset += count;
        }
        return parts;
    }
}

public sealed record InvoiceFormattedReport(IReadOnlyList<string> Parts, string? ExceptionType = null);
