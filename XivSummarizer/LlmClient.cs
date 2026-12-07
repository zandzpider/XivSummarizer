using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace XivSummarizer;

/// <summary>Minimal client for OpenAI-compatible /chat/completions and /models endpoints.</summary>
public sealed class LlmClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly Configuration configuration;

    public LlmClient(Configuration configuration)
    {
        this.configuration = configuration;
    }

    public void Dispose() => http.Dispose();

    public async Task<string> SummarizeAsync(string text, string? readerName, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = configuration.SystemPrompt + ReaderNote(readerName) },
                new JsonObject { ["role"] = "user", ["content"] = text }),
            ["max_tokens"] = configuration.MaxTokens,
            ["stream"] = false,
        };
        // Left out by default so the server's own sampling settings for the model apply.
        if (configuration.OverrideTemperature)
            body["temperature"] = Math.Round(configuration.Temperature, 2);
        if (!string.IsNullOrWhiteSpace(configuration.ActiveModel()))
            body["model"] = configuration.ActiveModel().Trim();

        using var request = CreateRequest(HttpMethod.Post, "chat/completions");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        var json = await SendAsync(request, ct).ConfigureAwait(false);
        var message = json?["choices"]?[0]?["message"];
        var content = ContentToString(message?["content"]);
        if (string.IsNullOrWhiteSpace(content))
        {
            // Reasoning models that ran out of tokens while thinking return an empty content.
            if (!string.IsNullOrWhiteSpace(ContentToString(message?["reasoning_content"])))
                throw new InvalidOperationException("The model used all its tokens on reasoning and returned no answer. Raise \"Max tokens\" in the settings.");
            throw new InvalidOperationException("The endpoint returned no text.");
        }

        return StripMarkdown(StripThinking(content)).Trim();
    }

    /// <summary>Without this the model guesses which person "you" is, and gets it wrong.</summary>
    private static string ReaderNote(string? readerName) => string.IsNullOrWhiteSpace(readerName)
        ? "\n\nYou do not know which of these people the reader is, so never write \"you\"; refer to everyone by name."
        : $"\n\nThe reader is {readerName.Trim()}. Lines under that name are the reader's own; call the reader \"you\" and everyone else by name. If that name does not appear, refer to everyone by name.";

    public async Task<List<string>> ListModelsAsync(CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Get, "models");
        var json = await SendAsync(request, ct).ConfigureAwait(false);
        var data = json?["data"] as JsonArray ?? [];
        return data.Select(m => m?["id"]?.GetValue<string>())
                   .Where(id => !string.IsNullOrEmpty(id))
                   .Select(id => id!)
                   .ToList();
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, BuildUrl(configuration.ActiveEndpoint(), path));
        if (!string.IsNullOrWhiteSpace(configuration.ActiveToken()))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.ActiveToken().Trim());
        return request;
    }

    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, configuration.TimeoutSeconds)));

        try
        {
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            var payload = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode} from {request.RequestUri}: {Shorten(payload)}");

            try
            {
                return JsonNode.Parse(payload);
            }
            catch (JsonException)
            {
                throw new InvalidOperationException($"{request.RequestUri} did not return JSON: {Shorten(payload)}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No answer from {request.RequestUri} within {configuration.TimeoutSeconds} seconds.");
        }
    }

    /// <summary>Accepts a base URL (".../v1") or a full ".../chat/completions" URL.</summary>
    internal static Uri BuildUrl(string endpoint, string path)
    {
        var baseUrl = endpoint.Trim().TrimEnd('/');
        if (baseUrl.Length == 0)
            throw new InvalidOperationException("No endpoint URL set. Open the settings and fill it in.");
        if (!baseUrl.Contains("://", StringComparison.Ordinal))
            baseUrl = "http://" + baseUrl;

        foreach (var suffix in new[] { "/chat/completions", "/completions", "/models" })
        {
            if (baseUrl.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseUrl = baseUrl[..^suffix.Length];
                break;
            }
        }

        if (!Uri.TryCreate($"{baseUrl}/{path}", UriKind.Absolute, out var uri))
            throw new InvalidOperationException($"\"{endpoint}\" is not a valid URL.");
        return uri;
    }

    private static string? ContentToString(JsonNode? content) => content switch
    {
        null => null,
        JsonValue value => value.TryGetValue<string>(out var s) ? s : value.ToString(),
        // Some servers return content as an array of { type: "text", text: "..." } parts.
        JsonArray parts => string.Concat(parts.Select(p => p?["text"]?.ToString())),
        _ => content.ToString(),
    };

    private static string StripThinking(string content)
    {
        const string open = "<think>", close = "</think>";
        while (true)
        {
            var start = content.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return content;
            var end = content.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            content = end < 0 ? content[..start] : content.Remove(start, end + close.Length - start);
        }
    }

    /// <summary>The game UI shows raw text, so drop emphasis markers and turn list markers into bullets.</summary>
    private static string StripMarkdown(string content)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Replace("**", string.Empty).Replace("__", string.Empty);
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
                line = trimmed.TrimStart('#').TrimStart();
            else if (trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("- ", StringComparison.Ordinal))
                line = "• " + trimmed[2..].TrimStart();
            lines[i] = line;
        }

        return string.Join('\n', lines);
    }

    private static string Shorten(string s) => s.Length <= 300 ? s : s[..300] + "...";
}
