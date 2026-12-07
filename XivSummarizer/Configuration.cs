using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Game.Text;

namespace XivSummarizer;

public enum LookbackMode
{
    Messages,
    Minutes,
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

    public const string DefaultSystemPrompt =
        "You are catching a friend up on a group chat they missed. " +
        "Tell them what happened the way you would say it out loud: plain, casual sentences, like a quick recap between friends. " +
        "Match the length to the chat. A few lines of banter get one or two sentences; a long discussion gets a few short paragraphs. " +
        "Give each separate moment, topic, or exchange its own paragraph of one or two sentences, with an empty line between paragraphs, so it is easy to scan. " +
        "Mention people by first name when it matters who said what. " +
        "If plans, times, or decisions were made, state them clearly, and mention a question only if someone is still waiting on an answer. " +
        "Write plain text only: no markdown, no asterisks, no bold, no headings, no labels like \"Topic\" or \"Sentiment\", and no bullet lists unless there are several separate plans to list. " +
        "Do not analyse the mood, do not explain slang or typos, and do not point out things that were absent. " +
        "Only report what is in the log.";

    public int Version { get; set; } = 3;

    // LLM endpoint (OpenAI-compatible)
    public string Endpoint { get; set; } = "http://localhost:11434/v1";
    public string ApiToken { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string SystemPrompt { get; set; } = DefaultSystemPrompt;
    public bool OverrideTemperature { get; set; }
    public float Temperature { get; set; } = 0.7f;
    public int MaxTokens { get; set; } = 600;
    public int TimeoutSeconds { get; set; } = 120;

    // Chat capture
    public int BufferSize { get; set; } = 3000;
    public HashSet<XivChatType> SelectedChannels { get; set; } = [XivChatType.Party, XivChatType.CrossParty];

    // Last used lookback
    public LookbackMode LookbackMode { get; set; } = LookbackMode.Messages;
    public int LookbackMessages { get; set; } = 100;
    public int LookbackMinutes { get; set; } = 30;

    /// <summary>Moves an untouched old default prompt to the current one.</summary>
    public void Migrate()
    {
        if (Version >= 3)
            return;
        if (SystemPrompt is LegacySystemPromptV1 or LegacySystemPromptV2)
            SystemPrompt = DefaultSystemPrompt;
        Version = 3;
        Save();
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
