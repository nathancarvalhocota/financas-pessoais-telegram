using System.Globalization;
using System.Text.Json;

namespace FinanceBot.Api.Ai;

public sealed class AiQueryCoordinator(IGeminiClient gemini, FinancialTools tools)
{
    public async Task<string> AnswerAsync(string question, string model, DateTimeOffset reference, CancellationToken cancellationToken,
        Action<string>? reportStage = null)
    {
        var contents = new List<JsonElement>
        {
            JsonSerializer.SerializeToElement(new
            {
                role = "user",
                parts = new[] { new { text = "Referência UTC da mensagem: " + reference.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    + "; fuso de negócio: America/Sao_Paulo.\nPergunta: " + question } }
            })
        };
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            reportStage?.Invoke("provider");
            GeminiTurn turn = await gemini.GenerateAsync(model, contents, cancellationToken).WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (turn.Calls.Count == 0)
            {
                reportStage?.Invoke("finalAnswer");
                if (string.IsNullOrWhiteSpace(turn.Text) || turn.Text.Length >= 4096)
                    throw new InvalidDataException("Invalid final answer length.");
                return turn.Text;
            }

            contents.Add(turn.Content);
            var responses = new List<object>();
            foreach (GeminiFunctionCall call in turn.Calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reportStage?.Invoke("financialTool");
                JsonElement result;
                try
                {
                    result = await tools.ExecuteAsync(call, reference, cancellationToken).WaitAsync(cancellationToken);
                }
                catch (InvalidDataException exception)
                {
                    FinancialToolValidation.IdentifyTool(exception, call.Name);
                    throw;
                }
                var functionResponse = new Dictionary<string, object> { ["name"] = call.Name, ["response"] = result };
                if (call.Id is { } id) functionResponse["id"] = id;
                responses.Add(new { functionResponse });
            }
            contents.Add(JsonSerializer.SerializeToElement(new { role = "user", parts = responses }));
        }
    }
}
