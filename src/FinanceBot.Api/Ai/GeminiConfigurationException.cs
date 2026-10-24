namespace FinanceBot.Api.Ai;

internal sealed class GeminiConfigurationException : InvalidOperationException
{
    internal const string ConfigurationHint = "Gemini API key is not configured. Configure Ai:ApiKey (environment variable Ai__ApiKey).";

    public GeminiConfigurationException() : base(ConfigurationHint) { }
}
