using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>Provider-agnostic OpenAI-compatible chat client (OpenAI, OpenRouter, Groq, Ollama, LM Studio, ...).</summary>
public sealed class OpenAiCompatibleClient : ILlmClient, IDisposable
{
    private readonly SettingsService _settings;
    private readonly HttpClient _http;

    public OpenAiCompatibleClient(SettingsService settings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public bool IsLocal
    {
        get
        {
            var baseUrl = _settings.Current.BaseUrl;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)) return false;
            return uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_settings.Current.BaseUrl) &&
                                (IsLocal || !string.IsNullOrWhiteSpace(_settings.GetApiKey()));

    public string ProviderLabel
    {
        get
        {
            if (!IsConfigured) return "Offline parser";
            return IsLocal ? "Local LLM" : $"{_settings.Current.ProviderPreset} ({_settings.Current.Model})";
        }
    }

    public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        var messages = new object[]
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content = userPrompt }
        };
        return SendAsync(messages, _settings.Current.Model, ct, timeoutSeconds: 90);
    }

    public Task<string> CompleteVisionAsync(string systemPrompt, string userPrompt, byte[] jpegImage, CancellationToken ct = default)
    {
        var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(jpegImage);
        var content = new object[]
        {
            new { type = "text", text = userPrompt },
            new { type = "image_url", image_url = new { url = dataUrl } }
        };
        var messages = new object[]
        {
            new { role = "system", content = systemPrompt },
            new { role = "user", content }
        };
        var model = string.IsNullOrWhiteSpace(_settings.Current.VisionModel) ? _settings.Current.Model : _settings.Current.VisionModel;
        return SendAsync(messages, model, ct, timeoutSeconds: 90);
    }

    public async Task<string> TestConnectionAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("LLM is not configured. Enter an API key or point Base URL at a local Ollama/LM Studio server.");
        var reply = await CompleteAsync("You are a connectivity probe.", "Reply with exactly: OK", ct).ConfigureAwait(false);
        return reply.Trim();
    }

    private async Task<string> SendAsync(object[] messages, string model, CancellationToken ct, int timeoutSeconds)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("LLM is not configured; use offline mode or add an API key / local endpoint.");

        var endpoint = BuildEndpoint(_settings.Current.BaseUrl);
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["temperature"] = _settings.Current.Temperature,
            ["stream"] = false,
            ["messages"] = messages
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        var apiKey = _settings.GetApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"LLM request timed out after {timeoutSeconds}s.");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"Could not reach the LLM endpoint at {endpoint}: {ex.Message}", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"LLM endpoint returned HTTP {(int)response.StatusCode}: {Truncate(text, 500)}");
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    throw new InvalidOperationException($"LLM response did not contain choices: {Truncate(text, 300)}");
                var message = choices[0].GetProperty("message");
                if (!message.TryGetProperty("content", out var content))
                    throw new InvalidOperationException("LLM response message had no content.");
                return ExtractContent(content);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                if (ex is InvalidOperationException && ex.Message.StartsWith("LLM response", StringComparison.Ordinal)) throw;
                throw new InvalidOperationException($"Unexpected LLM response: {Truncate(text, 300)}", ex);
            }
        }
    }

    private static string ExtractContent(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
        if (content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    sb.Append(t.GetString());
            }
            return sb.ToString();
        }
        return content.ToString();
    }

    public static string BuildEndpoint(string baseUrl)
    {
        var trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.Length == 0) return "https://api.openai.com/v1/chat/completions";
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return trimmed;
        if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return trimmed + "/chat/completions";
        return trimmed + "/v1/chat/completions";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    public void Dispose() => _http.Dispose();
}
