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

    /// <summary>
    /// Streams the answer. <paramref name="onProgress"/> gets the reasoning and the answer so far, each time either grows;
    /// it is called from a background thread.
    /// </summary>
    public async Task<string> SummarizeAsync(string text, string? readerName, Action<string, string>? onProgress, CancellationToken ct)
    {
        var skipThinking = !configuration.Thinking;
        using var request = CreateSummaryRequest(text, readerName, skipThinking);

        // The timeout is for silence, not for the whole answer: it starts over with every line the server sends.
        var quiet = TimeSpan.FromSeconds(Math.Max(5, configuration.TimeoutSeconds));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(quiet);

        var reasoning = new StringBuilder(); // from the server's own reasoning field
        var content = new StringBuilder();   // may still hold <think> blocks
        var plain = new StringBuilder();     // the body, when the server ignored "stream" and sent plain JSON
        var streamed = false;
        var answer = string.Empty;
        var answerChunks = 0;

        try
        {
            var first = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (skipThinking && (int)first.StatusCode is 400 or 422)
            {
                // This model or server does not take the "no thinking" fields: ask again without them.
                first.Dispose();
                using var plainRequest = CreateSummaryRequest(text, readerName, false);
                first = await http.SendAsync(plainRequest, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                timeout.CancelAfter(quiet);
            }

            using var response = first;
            if (!response.IsSuccessStatusCode)
            {
                var payload = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (IsUnknownModel((int)response.StatusCode, payload))
                    throw new UnknownModelException(configuration.ActiveModel().Trim());
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode} from {request.RequestUri}: {ErrorText(payload)}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);

            while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
            {
                timeout.CancelAfter(quiet);

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    // Lines starting with ':' are keep-alive comments.
                    if (!streamed && !line.StartsWith(':'))
                        plain.Append(line).Append('\n');
                    continue;
                }

                streamed = true;
                var data = line[5..].Trim();
                if (data == "[DONE]")
                    break;
                if (data.Length == 0)
                    continue;

                JsonNode? chunk;
                try
                {
                    chunk = JsonNode.Parse(data);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (chunk?["error"] is { } streamError)
                    throw new InvalidOperationException($"{request.RequestUri} reported an error: {ErrorText(chunk.ToJsonString())}");

                var delta = (chunk?["choices"] as JsonArray)?.FirstOrDefault()?["delta"];
                var thought = ContentToString(delta?["reasoning_content"]) ?? ContentToString(delta?["reasoning"]);
                var piece = ContentToString(delta?["content"]);
                if (string.IsNullOrEmpty(thought) && string.IsNullOrEmpty(piece))
                    continue;

                reasoning.Append(thought);
                content.Append(piece);

                var (inlineThoughts, newAnswer) = SplitThinking(content.ToString());
                if (newAnswer.Length > answer.Length)
                    answerChunks++;
                answer = newAnswer;
                onProgress?.Invoke(reasoning.Length > 0 ? reasoning.ToString() : inlineThoughts, StripMarkdown(answer).TrimStart());

                // Servers send about a token per chunk; where they send bigger pieces, four characters a token is close enough.
                if (Math.Max(answerChunks, answer.Length / 4) >= configuration.MaxTokens)
                    break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Nothing came from {request.RequestUri} for {configuration.TimeoutSeconds} seconds.");
        }

        var thoughts = reasoning.ToString();
        if (!streamed)
        {
            JsonNode? json;
            try
            {
                json = JsonNode.Parse(plain.ToString());
            }
            catch (JsonException)
            {
                throw new InvalidOperationException($"{request.RequestUri} did not return JSON: {Shorten(plain.ToString())}");
            }

            var message = json?["choices"]?[0]?["message"];
            thoughts = ContentToString(message?["reasoning_content"]) ?? ContentToString(message?["reasoning"]) ?? string.Empty;
            (var inlineThoughts, answer) = SplitThinking(ContentToString(message?["content"]) ?? string.Empty);
            if (thoughts.Length == 0)
                thoughts = inlineThoughts;
        }

        if (string.IsNullOrWhiteSpace(answer))
        {
            throw new InvalidOperationException(thoughts.Length > 0 || content.Length > 0
                ? "The model stopped after reasoning, without writing an answer. The server or the model may limit its output."
                : "The endpoint returned no text.");
        }

        return StripMarkdown(answer).Trim();
    }

    private HttpRequestMessage CreateSummaryRequest(string text, string? readerName, bool skipThinking)
    {
        // No max_tokens: every server counts reasoning against it, so a thinking model would spend the
        // whole allowance before writing a word. The answer is cut off here instead, once it is long enough.
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = configuration.SystemPrompt + ReaderNote(readerName) },
                new JsonObject { ["role"] = "user", ["content"] = text }),
            ["stream"] = true,
        };
        // Left out by default so the server's own sampling settings for the model apply.
        if (configuration.OverrideTemperature)
            body["temperature"] = Math.Round(configuration.Temperature, 2);
        if (!string.IsNullOrWhiteSpace(configuration.ActiveModel()))
            body["model"] = configuration.ActiveModel().Trim();

        // There is no common way to say "do not think", so each service gets its own.
        if (skipThinking)
        {
            switch (configuration.Service)
            {
                case LlmService.OpenRouter:
                    body["reasoning"] = new JsonObject { ["enabled"] = false };
                    break;
                case LlmService.DeepSeek:
                    body["thinking"] = new JsonObject { ["type"] = "disabled" };
                    break;
                case LlmService.OpenAI:
                    body["reasoning_effort"] = "none";
                    break;
                default:
                    // Ollama reads the first, llama.cpp and vLLM the second; servers ignore the one they do not know.
                    body["reasoning_effort"] = "none";
                    body["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
                    break;
            }
        }

        var request = CreateRequest(HttpMethod.Post, "chat/completions");
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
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
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode} from {request.RequestUri}: {ErrorText(payload)}");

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

    /// <summary>Splits out &lt;think&gt; blocks, for servers that leave the reasoning in the content. A block still open counts as reasoning.</summary>
    internal static (string Reasoning, string Answer) SplitThinking(string content)
    {
        const string open = "<think>", close = "</think>";
        var reasoning = new StringBuilder();
        while (true)
        {
            var start = content.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return (reasoning.ToString(), content);

            var end = content.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            var inner = start + open.Length;
            if (end < 0)
            {
                reasoning.Append(content, inner, content.Length - inner);
                return (reasoning.ToString(), content[..start]);
            }

            reasoning.Append(content, inner, end - inner);
            content = content.Remove(start, end + close.Length - start);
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

    /// <summary>The server's own words from an error body, without the JSON around them; the body itself when it has no message.</summary>
    internal static string ErrorText(string payload)
    {
        try
        {
            var json = JsonNode.Parse(payload);
            var error = json?["error"];
            var message = error is JsonObject
                ? error["message"] ?? error["detail"]
                : error ?? json?["message"] ?? json?["detail"];
            var text = message is JsonValue value && value.TryGetValue<string>(out var s) ? s : message?.ToJsonString();
            if (!string.IsNullOrWhiteSpace(text))
                return Shorten(text.Trim());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Not JSON, or not shaped like an error: show it as it came.
        }

        return Shorten(payload.Trim());
    }

    /// <summary>Servers word it differently, but they all name the model and say it is not there.</summary>
    internal static bool IsUnknownModel(int status, string payload)
    {
        if (status is not (400 or 404 or 422) || !payload.Contains("model", StringComparison.OrdinalIgnoreCase))
            return false;

        string[] signs = ["invalid model", "not a valid model", "unknown model", "no such model", "not found", "does not exist", "no endpoints found"];
        return signs.Any(s => payload.Contains(s, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>The server does not have the model named in the settings.</summary>
public sealed class UnknownModelException(string model) : Exception(model.Length == 0
    ? "The server wants a model name and none is set. Pick one in the settings."
    : $"The server has no model called \"{model}\". Pick one in the settings.")
{
}
