using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Game.Text;

namespace XivSummarizer;

public enum LookbackMode
{
    Messages,
    Minutes,
    SinceLastSummary,
    Everything,
}

/// <summary>All of these speak the OpenAI chat completions API. Custom is the user's own server.</summary>
public enum LlmService
{
    Custom,
    OpenRouter,
    DeepSeek,
    OpenAI,
}

public sealed record ServiceInfo(string Label, string Endpoint, string KeyUrl);

[Serializable]
public class ServiceLogin
{
    public string ApiToken { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    private const string LegacySystemPromptV1 =
        "You summarize chat logs from the MMO Final Fantasy XIV. " +
        "Write a short, readable summary of what was discussed: the main topics, any decisions or plans, " +
        "questions that are still open, and who said the important things. " +
        "Use a few short bullet points. Do not invent anything that is not in the log.";

    private const string LegacySystemPromptV2 =
        "You are catching a friend up on a group chat they missed. " +
        "Tell them what happened the way you would say it out loud: plain, casual sentences, like a quick recap between friends. " +
        "Match the length to the chat. A few lines of banter get one or two sentences; a long discussion gets a short paragraph or two. " +
        "Mention people by first name when it matters who said what. " +
        "If plans, times, or decisions were made, state them clearly, and mention a question only if someone is still waiting on an answer. " +
        "Write plain text only: no markdown, no asterisks, no bold, no headings, no labels like \"Topic\" or \"Sentiment\", and no bullet lists unless there are several separate plans to list. " +
        "Do not analyse the mood, do not explain slang or typos, and do not point out things that were absent. " +
        "Only report what is in the log.";

    private const string LegacySystemPromptV3 =
        "You are catching a friend up on a group chat they missed. " +
        "Tell them what happened the way you would say it out loud: plain, casual sentences, like a quick recap between friends. " +
        "Match the length to the chat. A few lines of banter get one or two sentences; a long discussion gets a few short paragraphs. " +
        "Give each separate moment, topic, or exchange its own paragraph of one or two sentences, with an empty line between paragraphs, so it is easy to scan. " +
        "Mention people by first name when it matters who said what. " +
        "If plans, times, or decisions were made, state them clearly, and mention a question only if someone is still waiting on an answer. " +
        "Write plain text only: no markdown, no asterisks, no bold, no headings, no labels like \"Topic\" or \"Sentiment\", and no bullet lists unless there are several separate plans to list. " +
        "Do not analyse the mood, do not explain slang or typos, and do not point out things that were absent. " +
        "Only report what is in the log.";

    public const string DefaultSystemPrompt =
        "You are catching a friend up on a group chat they missed. " +
        "Tell them what happened the way you would say it out loud: plain, casual sentences, like a quick recap between friends. " +
        "Match the length to the chat. A few lines of banter get one or two sentences; a long discussion gets a few short paragraphs. " +
        "Give each separate moment, topic, or exchange its own paragraph of one or two sentences, with an empty line between paragraphs, so it is easy to scan. " +
        "Each line of the log is a name followed by what that person said or did; the name at the start of the line is the speaker. " +
        "When a line does not say who did something, it was the speaker: \"Ann: broke the table\" means Ann broke it, and \"Ann: knocked Bob over\" means Ann did it to Bob. " +
        "Keep straight who did what to whom, and when that is unclear, describe it without guessing. " +
        "Mention people by first name when it matters who said what. " +
        "If plans, times, or decisions were made, state them clearly, and mention a question only if someone is still waiting on an answer. " +
        "Write plain text only: no markdown, no asterisks, no bold, no headings, no labels like \"Topic\" or \"Sentiment\", and no bullet lists unless there are several separate plans to list. " +
        "Do not analyse the mood, do not explain slang or typos, and do not point out things that were absent. " +
        "Only report what is in the log.";

    public int Version { get; set; } = 4;

    public static readonly IReadOnlyDictionary<LlmService, ServiceInfo> Services = new Dictionary<LlmService, ServiceInfo>
    {
        [LlmService.Custom] = new("Custom / local", string.Empty, string.Empty),
        [LlmService.OpenRouter] = new("OpenRouter", "https://openrouter.ai/api/v1", "https://openrouter.ai/keys"),
        [LlmService.DeepSeek] = new("DeepSeek", "https://api.deepseek.com", "https://platform.deepseek.com/api_keys"),
        [LlmService.OpenAI] = new("OpenAI", "https://api.openai.com/v1", "https://platform.openai.com/api-keys"),
    };

    public LlmService Service { get; set; } = LlmService.Custom;

    // Settings for the Custom service: the user's own OpenAI-compatible server.
    public string Endpoint { get; set; } = "http://localhost:11434/v1";
    public string ApiToken { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;

    // Token and model for each hosted service, so switching between them loses nothing.
    public Dictionary<LlmService, ServiceLogin> HostedLogins { get; set; } = [];
    public string SystemPrompt { get; set; } = DefaultSystemPrompt;
    public bool OverrideTemperature { get; set; }
    public float Temperature { get; set; } = 0.7f;
    public int MaxTokens { get; set; } = 600;

    /// <summary>Off: the server is asked to skip reasoning, which is much faster.</summary>
    public bool Thinking { get; set; }
    public int TimeoutSeconds { get; set; } = 120;

    // Chat capture
    public int BufferSize { get; set; } = 3000;
    public HashSet<XivChatType> SelectedChannels { get; set; } = [XivChatType.Party, XivChatType.CrossParty];

    // Last used lookback
    public LookbackMode LookbackMode { get; set; } = LookbackMode.SinceLastSummary;
    public int LookbackMessages { get; set; } = 100;
    public int LookbackMinutes { get; set; } = 30;

    /// <summary>Save finished summaries to disk so the result tabs survive a reload.</summary>
    public bool RememberSummaries { get; set; } = true;

    /// <summary>Hides the channel and range controls in the main window once they are set.</summary>
    public bool FiltersCollapsed { get; set; }

    /// <summary>One request and one summary per channel, so conversations are not mixed together.</summary>
    public bool SummarizePerChannel { get; set; } = true;

    /// <summary>Per channel (keyed by its label): time of the newest message covered by its last successful summary.</summary>
    public Dictionary<string, DateTime> LastSummaryTimes { get; set; } = [];

    public DateTime LastSummaryFor(string channel) => LastSummaryTimes.GetValueOrDefault(channel, DateTime.MinValue);

    public string ActiveEndpoint() => Service == LlmService.Custom ? Endpoint : Services[Service].Endpoint;

    public string ActiveToken() => Service == LlmService.Custom ? ApiToken : HostedLogin().ApiToken;

    public string ActiveModel() => Service == LlmService.Custom ? Model : HostedLogin().Model;

    public void SetActiveToken(string value)
    {
        if (Service == LlmService.Custom)
            ApiToken = value;
        else
            HostedLogin().ApiToken = value;
    }

    public void SetActiveModel(string value)
    {
        if (Service == LlmService.Custom)
            Model = value;
        else
            HostedLogin().Model = value;
    }

    private ServiceLogin HostedLogin()
    {
        if (!HostedLogins.TryGetValue(Service, out var login))
            HostedLogins[Service] = login = new ServiceLogin();
        return login;
    }

    /// <summary>Moves an untouched old default prompt to the current one.</summary>
    public void Migrate()
    {
        if (Version >= 4)
            return;
        if (SystemPrompt is LegacySystemPromptV1 or LegacySystemPromptV2 or LegacySystemPromptV3)
            SystemPrompt = DefaultSystemPrompt;
        Version = 4;
        Save();
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
