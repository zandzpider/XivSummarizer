using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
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

    private static readonly Dictionary<XivChatType, string> GroupLabels =
        Channels.SelectMany(c => c.Types.Select(t => (Type: t, c.Label))).ToDictionary(x => x.Type, x => x.Label);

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
            found.Add(new ChatEntry(when, type, CleanSender(SeString.Parse(sender)), text));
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

    /// <summary>The channel group a chat type belongs to, by its UI label ("Party", "Tells", ...).</summary>
    public const string TellPrefix = "Tell: ";

    /// <summary>
    /// The conversation an entry belongs to: its channel label ("Party", "Free Company", ...),
    /// or for tells one conversation per other player ("Tell: Some Name").
    /// </summary>
    public static string GroupOf(ChatEntry entry) => IsTell(entry.Type)
        ? TellPrefix + entry.Sender
        : GroupLabels.GetValueOrDefault(entry.Type, entry.Type.ToString());

    /// <summary>Position of a conversation among the channel chips, for stable ordering.</summary>
    public static int OrderOf(string group)
    {
        var label = group.StartsWith(TellPrefix, StringComparison.Ordinal) ? "Tells" : group;
        var index = Array.FindIndex(Channels, c => c.Label == label);
        return index >= 0 ? index : int.MaxValue;
    }

    private static bool IsTell(XivChatType type) => type is XivChatType.TellIncoming or XivChatType.TellOutgoing;

    /// <summary>Returns matching entries, oldest first.</summary>
    /// <param name="amount">Message count or minutes, for the modes that use one.</param>
    /// <param name="since">Per channel cutoff, only used by <see cref="LookbackMode.SinceLastSummary"/>.</param>
    public List<ChatEntry> Select(IReadOnlySet<XivChatType> types, LookbackMode mode, int amount, Func<string, DateTime> since)
    {
        var result = new List<ChatEntry>();
        var cutoff = DateTime.Now - TimeSpan.FromMinutes(amount);

        lock (sync)
        {
            for (var node = entries.Last; node != null; node = node.Previous)
            {
                var entry = node.Value;
                if (mode == LookbackMode.Minutes && entry.Time <= cutoff)
                    break;
                if (!types.Contains(entry.Type))
                    continue;
                // Each channel has its own cutoff, so keep scanning past older lines of other channels.
                if (mode == LookbackMode.SinceLastSummary && entry.Time <= since(GroupOf(entry)))
                    continue;

                result.Add(entry);
                if (mode == LookbackMode.Messages && result.Count >= amount)
                    break;
            }
        }

        result.Reverse();
        return result;
    }

    /// <param name="readerName">The local character, used as the speaker of outgoing tells.</param>
    public static string Format(IEnumerable<ChatEntry> selection, string? readerName)
    {
        var me = string.IsNullOrWhiteSpace(readerName) ? "Me" : readerName;
        var sb = new StringBuilder();
        foreach (var e in selection)
        {
            sb.Append('[').Append(e.Time.ToString("HH:mm")).Append("] [");
            switch (e.Type)
            {
                // For tells the game puts the other player in the sender field in both directions.
                case XivChatType.TellIncoming:
                    sb.Append("Tell with ").Append(e.Sender).Append("] ").Append(e.Sender).Append(": ").Append(e.Text);
                    break;
                case XivChatType.TellOutgoing:
                    sb.Append("Tell with ").Append(e.Sender).Append("] ").Append(me).Append(": ").Append(e.Text);
                    break;
                case XivChatType.CustomEmote or XivChatType.StandardEmote:
                    sb.Append(LabelFor(e.Type)).Append("] ").Append(e.Sender).Append(' ').Append(e.Text);
                    break;
                default:
                    sb.Append(LabelFor(e.Type)).Append("] ").Append(e.Sender).Append(": ").Append(e.Text);
                    break;
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string LabelFor(XivChatType type) => type switch
    {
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

        var entry = new ChatEntry(DateTime.Now, type, CleanSender(message.Sender), text);
        var max = Math.Max(100, configuration.BufferSize);

        lock (sync)
        {
            entries.AddLast(entry);
            while (entries.Count > max)
                entries.RemoveFirst();
        }
    }

    /// <summary>
    /// Strips party-number / friend-group icons the game puts in front of names, and writes
    /// players from another world as "Name@World" (the game runs the two together).
    /// </summary>
    private static string CleanSender(SeString sender)
    {
        var text = sender.TextValue;
        var start = 0;
        while (start < text.Length && !char.IsLetter(text[start]))
            start++;
        var name = text[start..].Trim();
        if (name.Length == 0)
            return "?";

        // Best source: the player link inside the name, which carries name and world separately.
        var player = sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        if (player != null && player.PlayerName.Length > 0)
        {
            var world = player.World.ValueNullable?.Name.ToString() ?? string.Empty;
            return world.Length > 0 && name != player.PlayerName && name.EndsWith(world, StringComparison.Ordinal)
                ? $"{player.PlayerName}@{world}"
                : player.PlayerName;
        }

        // No link: character names never have a capital right after a lowercase letter,
        // so one at the end of the surname is where the world name starts.
        var lastSpace = name.LastIndexOf(' ');
        for (var i = name.Length - 1; i > lastSpace + 1; i--)
        {
            if (char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                return $"{name[..i]}@{name[i..]}";
        }

        return name;
    }
}
