namespace FinanceBot.Api.Commands;

internal static class TelegramCommandMessages
{
    public const string Start = "FinanceBot online. Use /info para ver todos os comandos.";

    public const string UnknownCommand = "Comando não reconhecido. Use /info para ver os comandos disponíveis.";

    public const string AiUsage = "Uso correto: /ai <pergunta>. Exemplo: /ai Quanto gastei neste mês?";

    public static readonly string Info =
        "FinanceBot - Comandos disponíveis:\n\n" +
        "/compra <VALOR>, <DESCRICAO>, <CATEGORIA>\n" +
        "Registra uma despesa. Valor aceita virgula ou ponto.\n" +
        "Ex: /compra 58,90, Almoço, Mercado\n\n" +
        "/listar <MM/AA> [<CATEGORIAS>] | [sem <CATEGORIAS>]\n" +
        "Lista as compras do mês com ID, data, valor e categoria.\n" +
        "Omita o mês para listar o mês atual.\n" +
        "Filtre por categoria, ou use 'sem' para excluir categorias.\n" +
        "Ex: /listar 04/26\n" +
        "Ex: /listar 04/26 Mercado, Uber\n" +
        "Ex: /listar 04/26 sem Lazer\n" +
        "Ex: /listar 10/02/26 - 20/02/2026\n" +
        "Ex: /listar 10/02/26 - 20/02/2026 Mercado, Uber\n\n" +
        "/deletar <ID>\n" +
        "Remove uma compra pelo ID exibido no /listar.\n" +
        "Ex: /deletar 42\n\n" +
        "/limite <CATEGORIA> <VALOR>\n" +
        "Define um limite mensal de gastos para a categoria.\n" +
        "Use valor 0 para remover o limite.\n" +
        "Ex: /limite Mercado 800\n" +
        "Ex: /limite Mercado 0  (remove o limite)\n\n" +
        "/limite <CATEGORIA>\n" +
        "Consulta o limite definido e o gasto atual do mês.\n" +
        "Ex: /limite Mercado\n\n" +
        "/ai <pergunta>\n" +
        "Consulta despesas, totais, categorias, evolução, médias e comparações com IA; sugestões baseadas nos registros. Cada pergunta é independente.\n" +
        "Ao comparar o ciclo atual com o anterior, usa o mesmo dia decorrido e horário nos dois.\n" +
        "Falhas conhecidas trazem orientação específica; em erro do provedor, use /model para tentar outro modelo.\n" +
        "Ex: /ai Quanto gastei neste mês?\n" +
        "Ex: /ai Quais foram minhas maiores despesas?\n" +
        "Ex: /ai Por que gastei mais e como posso melhorar?\n" +
        "Ex: /ai Compare o ciclo passado com o anterior a ele.\n\n" +
        "/model [<modelo>]\n" +
        "Consulta ou troca o modelo global para todos os chats autorizados.\n" +
        "Sem argumentos, mostra a seleção e os modelos disponíveis.\n" +
        "Ex: /model gemini-3.8-flash\n\n" +
        "Fotos de notas: envie uma foto JPEG/PNG com somente a categoria na legenda.\n" +
        "Cada linha válida vira uma despesa automaticamente; confira o relatório e /listar antes de reenviar.\n\n" +
        "Limites e alertas são avaliados uma vez para o lote confirmado.\n" +
        "Itens rejeitados e conferência dos totais aparecem no relatório; divergências não ajustam valores.\n\n" +
        "Sem resposta ou com gravação incerta, consulte /listar: reenviar a nota pode duplicar despesas.\n\n" +
        "Modelos disponíveis: " + string.Join(", ", FinanceBot.Domain.Models.ModelCatalog.Models) + "\n\n" +
        "Categorias: Educacao, Lazer, Lanches, Uber, Mercado, Moto, Compras, Outros, Estetica, Limpeza, Saude";
}
