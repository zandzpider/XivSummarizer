using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Dalamud.Plugin.Services;

namespace XivSummarizer;

public readonly record struct ChatEntry(DateTime Time, XivChatType Type, string Sender, string Text);

/// <summary>Rolling in-memory log of player chat. Nothing is written to disk.</summary>
public sealed class ChatLog : IDisposable
{
    /// <summary>Channels worth capturing, with the label shown in the UI.</summary>
    public static readonly (string Label, XivChatType[] Types)[] Channels =
    [
        ("Say", [XivChatType.Say]),
        ("Yell", [XivChatType.Yell]),
        ("Shout", [XivChatType.Shout]),
        ("Party", [XivChatType.Party, XivChatType.CrossParty]),
        ("Alliance", [XivChatType.Alliance]),
        ("Free Company", [XivChatType.FreeCompany]),
        ("Tells", [XivChatType.TellIncoming, XivChatType.TellOutgoing]),
        ("Linkshells", [
            XivChatType.Ls1, XivChatType.Ls2, XivChatType.Ls3, XivChatType.Ls4,
            XivChatType.Ls5, XivChatType.Ls6, XivChatType.Ls7, XivChatType.Ls8,
        ]),
        ("Cross-world LS", [
            XivChatType.CrossLinkShell1, XivChatType.CrossLinkShell2, XivChatType.CrossLinkShell3,
            XivChatType.CrossLinkShell4, XivChatType.CrossLinkShell5, XivChatType.CrossLinkShell6,
            XivChatType.CrossLinkShell7, XivChatType.CrossLinkShell8,
        ]),
        ("Novice Network", [XivChatType.NoviceNetwork]),
        ("PvP Team", [XivChatType.PvPTeam]),
        ("Emotes", [XivChatType.CustomEmote, XivChatType.StandardEmote]),
    ];

    private static readonly HashSet<XivChatType> Captured = Channels.SelectMany(c => c.Types).ToHashSet();

    private readonly IChatGui chatGui;
    private readonly Configuration configuration;
    private readonly LinkedList<ChatEntry> entries = [];
    private readonly object sync = new();

    private volatile bool disposed;

    public ChatLog(IChatGui chatGui, IFramework framework, Configuration configuration)
    {
        this.chatGui = chatGui;
        this.configuration = configuration;

        // Chat events fire on the framework thread, so backfilling there and subscribing
        // right after means no message is missed or logged twice.
        framework.RunOnFrameworkThread(() =>
        {
            if (disposed)
                return;

            try
            {
                Backfill();
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "Could not read the game's chat log; starting with an empty history");
            }

            chatGui.ChatMessageHandled += OnChatMessage;
            chatGui.ChatMessageUnhandled += OnChatMessage;
        });
    }

    public void Dispose()
    {
        disposed = true;
        chatGui.ChatMessageHandled -= OnChatMessage;
        chatGui.ChatMessageUnhandled -= OnChatMessage;
    }

    /// <summary>Loads what the game still holds of this session's chat, so a plugin reload keeps its history.</summary>
    private unsafe void Backfill()
    {
        var module = RaptureLogModule.Instance();
        if (module == null)
            return;

        var max = Math.Max(100, configuration.BufferSize);
        var found = new List<ChatEntry>();

        for (var i = module->LogMessageCount - 1; i >= 0 && found.Count < max; i--)
        {
            // Returns false once we reach messages the game has already dropped.
            if (!module->GetLogMessageDetail(i, out var sender, out var message, out var logKind, out _, out _, out var time))
                break;

            var type = (XivChatType)logKind;
            if (!Captured.Contains(type))
                continue;

            var text = SeString.Parse(message).TextValue.Trim();
            if (text.Length == 0)
                continue;

            var when = DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime;
            found.Add(new ChatEntry(when, type, CleanSender(SeString.Parse(sender).TextValue), text));
        }

        found.Reverse();
        lock (sync)
        {
            foreach (var entry in found)
                entries.AddLast(entry);
        }

        Plugin.Log.Information($"Loaded {found.Count} earlier chat messages from the game's log");
    }

    public int Count
    {
        get
        {
            lock (sync)
                return entries.Count;
        }
    }

    public void Clear()
    {
        lock (sync)
            entries.Clear();
    }

    /// <summary>Returns matching entries, oldest first.</summary>
    public List<ChatEntry> Select(IReadOnlySet<XivChatType> types, LookbackMode mode, int amount)
    {
        var result = new List<ChatEntry>();
        var cutoff = DateTime.Now - TimeSpan.FromMinutes(amount);

        lock (sync)
        {
            for (var node = entries.Last; node != null; node = node.Previous)
            {
                var entry = node.Value;
                if (mode == LookbackMode.Minutes && entry.Time < cutoff)
                    break;
                if (!types.Contains(entry.Type))
                    continue;

                result.Add(entry);
                if (mode == LookbackMode.Messages && result.Count >= amount)
                    break;
            }
        }

        result.Reverse();
        return result;
    }

    public static string Format(IEnumerable<ChatEntry> selection)
    {
        var sb = new StringBuilder();
        foreach (var e in selection)
        {
            sb.Append('[').Append(e.Time.ToString("HH:mm")).Append("] [").Append(LabelFor(e.Type)).Append("] ");
            if (e.Type is XivChatType.CustomEmote or XivChatType.StandardEmote)
                sb.Append(e.Sender).Append(' ').Append(e.Text);
            else
                sb.Append(e.Sender).Append(": ").Append(e.Text);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string LabelFor(XivChatType type) => type switch
    {
        XivChatType.TellIncoming => "Tell from",
        XivChatType.TellOutgoing => "Tell to",
        XivChatType.CrossParty => "Party",
        _ => type.ToString(),
    };

    private void OnChatMessage(IChatMessage message)
    {
        var type = message.LogKind;
        if (!Captured.Contains(type))
            return;

        var text = message.Message.TextValue.Trim();
        if (text.Length == 0)
            return;

        var entry = new ChatEntry(DateTime.Now, type, CleanSender(message.Sender.TextValue), text);
        var max = Math.Max(100, configuration.BufferSize);

        lock (sync)
        {
            entries.AddLast(entry);
            while (entries.Count > max)
                entries.RemoveFirst();
        }
    }

    /// <summary>Strips party-number / friend-group icons the game puts in front of names.</summary>
    private static string CleanSender(string sender)
    {
        var start = 0;
        while (start < sender.Length && !char.IsLetter(sender[start]))
            start++;
        var name = sender[start..].Trim();
        return name.Length == 0 ? "?" : name;
    }
}
