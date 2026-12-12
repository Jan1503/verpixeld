using System.Text;
using System.Text.Json;
using verpixeld.Walls;

namespace verpixeld.Services;

/// <summary>
///     Azure OpenAI Chat Completion service for intent classification, Q&amp;A, and conversational AI.
///     Separated from AiImageService to maintain clean separation of concerns.
///     Endpoint and keys are the same for all walls (<see cref="WallScope.Shared" />).
/// </summary>
[LogTag("AI")]
public class AiChatService
{
    private readonly ILogger<AiChatService> _log;

    private readonly HttpClient _httpClient;

    private static AiAccess Access => WallScope.Shared.Ai;
    public string? AzureEndpoint => Access.AzureEndpoint;
    public string? AzureApiKey => Access.AzureApiKey;
    public string? AzureChatDeployment => Access.AzureChatDeployment;
    public string AzureApiVersion => Access.AzureApiVersion;

    public bool IsConfigured => Access.CanChat;

    public AiChatService(ILogger<AiChatService> log)
    {
        _log = log;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    ///     Send a chat completion request to Azure OpenAI.
    ///     Used for intent classification and conversational Q&amp;A.
    /// </summary>
    public async Task<string?> GetChatCompletionAsync(string systemPrompt, string userMessage, int maxTokens = 1000)
    {
        if (string.IsNullOrEmpty(AzureEndpoint) || string.IsNullOrEmpty(AzureApiKey))
        {
            _log.LogInformation("Chat: Azure not configured");
            return null;
        }

        if (string.IsNullOrEmpty(AzureChatDeployment))
        {
            _log.LogInformation("Chat: No chat deployment configured — set Chat Deployment in AI settings (e.g. gpt-4o)");
            return null;
        }

        try
        {
            var url = $"{AzureEndpoint.TrimEnd('/')}/openai/deployments/{AzureChatDeployment}/chat/completions?api-version={AzureApiVersion}";

            var body = new
            {
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userMessage }
                },
                max_completion_tokens = maxTokens
            };

            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("api-key", AzureApiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            var response = await _httpClient.SendAsync(request);
            var responseBody = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _log.LogError("Chat: Error {StatusCode}: {ResponseBody}", response.StatusCode, responseBody);
                return null;
            }

            using var doc = JsonDocument.Parse(responseBody);
            var choices = doc.RootElement.GetProperty("choices");
            if (choices.GetArrayLength() == 0)
            {
                _log.LogInformation("Chat: Response contained no choices");
                return null;
            }

            var choice = choices[0];

            // Check for content filtering
            if (choice.TryGetProperty("finish_reason", out var finishReason))
            {
                var reason = finishReason.GetString();
                if (reason == "content_filter")
                {
                    _log.LogInformation("Chat: Response blocked by Azure content filter");
                    return "CONTENT_FILTERED";
                }
            }

            var content = choice
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            if (string.IsNullOrEmpty(content))
                _log.LogInformation("Chat: Response content was null/empty");

            return content;
        }
        catch (Exception ex)
        {
            _log.LogError("Chat: Error: {Message}", ex.Message);
            return null;
        }
    }
}
