using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace XivSummarizer.Windows;

public class MainWindow : Window, IDisposable
{
    private const int MaxPasteLength = 200_000;
    private const int MaxHistory = 60;
    private const string CombinedTab = "All channels";
    private const string PastedTab = "Pasted text";

    private static readonly int[] MessagePresets = [25, 50, 100, 250];
    private static readonly (string Label, int Minutes)[] TimePresets =
    [
        ("10 min", 10), ("30 min", 30), ("1 hour", 60), ("3 hours", 180),
    ];

    private static readonly (string Label, LookbackMode Mode)[] LookbackModes =
    [
        ("Since last summary", LookbackMode.SinceLastSummary),
        ("By messages", LookbackMode.Messages),
        ("By time", LookbackMode.Minutes),
        ("Everything", LookbackMode.Everything),
    ];

    private readonly Plugin plugin;
    private readonly Configuration configuration;

    private string pastedText = string.Empty;
    private CancellationTokenSource? requestCts;
    private volatile bool busy;
    private volatile string progress = string.Empty;
    private volatile string error = string.Empty;
    // The error is about the model name, so the settings can fix it.
    private volatile bool modelProblem;
    private volatile bool openModelPicker;
    // What the model has sent so far for the request that is running.
    private volatile string liveTitle = string.Empty;
    private volatile string liveReasoning = string.Empty;
    private volatile string liveAnswer = string.Empty;
    // Every summary made this session, newest first. Each one is shown in the tab named by its Title.
    private volatile IReadOnlyList<SummarySection> results = [];
    private volatile string? tabToSelect;

    /// <summary>One piece of work for the model: a channel's messages, or the pasted text.</summary>
    private sealed record SummaryJob(string Title, string Text, string Info, IReadOnlyDictionary<string, DateTime> CoveredUntil, IReadOnlyList<string> Names);

    public MainWindow(Plugin plugin) : base("Chat Summarizer###XivSummarizerMain")
    {
        this.plugin = plugin;
        configuration = plugin.Configuration;
        results = SummaryStore.Load(configuration);

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(580, 640);
        SizeCondition = ImGuiCond.FirstUseEver;

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            Click = _ => plugin.ToggleConfigUi(),
            ShowTooltip = () => ImGui.SetTooltip("Settings"),
        });
    }

    public void Dispose()
    {
        requestCts?.Cancel();
        requestCts?.Dispose();
    }

    public override void Draw()
    {
        if (ImGui.BeginTabBar("##source"))
        {
            if (ImGui.BeginTabItem("Chat"))
            {
                DrawChatTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Pasted text"))
            {
                DrawPasteTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        DrawResult();
    }

    /// <summary>Arrow and caption that fold the filters away; folded, it shows what is set on one line.</summary>
    private bool DrawFilterHeader()
    {
        Ui.Gap(4);
        var collapsed = configuration.FiltersCollapsed;
        var toggled = ImGui.ArrowButton("##filters", collapsed ? ImGuiDir.Right : ImGuiDir.Down);

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.AccentHover);
        ImGui.TextUnformatted("FILTERS");
        ImGui.PopStyleColor();
        toggled |= ImGui.IsItemClicked();

        if (collapsed)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Ui.Hint(FilterSummary());
            toggled |= ImGui.IsItemClicked();
        }

        if (toggled)
            configuration.FiltersCollapsed = !collapsed;
        return toggled;
    }

    private string FilterSummary()
    {
        var channels = ChatLog.Channels
            .Where(c => c.Types.All(configuration.SelectedChannels.Contains))
            .Select(c => c.Label)
            .ToList();
        var range = configuration.LookbackMode switch
        {
            LookbackMode.Messages => $"last {configuration.LookbackMessages} messages",
            LookbackMode.Minutes => $"last {configuration.LookbackMinutes} minutes",
            LookbackMode.SinceLastSummary => "since last summary",
            _ => "everything",
        };

        var text = channels.Count == 0 ? "no channels" : string.Join(", ", channels);
        text += "  ·  " + range;
        if (!configuration.SummarizePerChannel && channels.Count > 1)
            text += "  ·  combined";
        return text;
    }

    private bool DrawFilters()
    {
        var changed = false;

        Ui.Section("Channels");
        Ui.Gap(3);
        var flow = default(Ui.ChipFlow);
        foreach (var (label, types) in ChatLog.Channels)
        {
            var selected = types.All(configuration.SelectedChannels.Contains);
            if (!flow.Next(label, selected))
                continue;

            foreach (var type in types)
            {
                if (selected)
                    configuration.SelectedChannels.Remove(type);
                else
                    configuration.SelectedChannels.Add(type);
            }
            changed = true;
        }

        Ui.Gap(4);
        var perChannel = configuration.SummarizePerChannel;
        if (ImGui.Checkbox("Summarize each channel on its own", ref perChannel))
        {
            configuration.SummarizePerChannel = perChannel;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On: one request and one summary per channel, and per player for tells, so separate conversations are not mixed.\nOff: all selected channels go to the model together.");

        Ui.Gap(6);
        Ui.Section("How far back");
        Ui.Gap(3);
        var modes = default(Ui.ChipFlow);
        foreach (var (label, value) in LookbackModes)
        {
            if (modes.Next(label, configuration.LookbackMode == value) && configuration.LookbackMode != value)
            {
                configuration.LookbackMode = value;
                changed = true;
            }
        }

        Ui.Gap(4);
        var mode = configuration.LookbackMode;
        var presets = default(Ui.ChipFlow);
        switch (mode)
        {
            case LookbackMode.Messages:
                foreach (var preset in MessagePresets)
                {
                    if (presets.Next($"{preset}##msg", configuration.LookbackMessages == preset))
                    {
                        configuration.LookbackMessages = preset;
                        changed = true;
                    }
                }

                ImGui.SameLine();
                var messages = configuration.LookbackMessages;
                ImGui.SetNextItemWidth(110 * Ui.Scale);
                if (ImGui.InputInt("messages", ref messages, 10, 50))
                {
                    configuration.LookbackMessages = Math.Clamp(messages, 1, 50000);
                    changed = true;
                }
                break;

            case LookbackMode.Minutes:
                foreach (var (label, value) in TimePresets)
                {
                    if (presets.Next($"{label}##min", configuration.LookbackMinutes == value))
                    {
                        configuration.LookbackMinutes = value;
                        changed = true;
                    }
                }

                ImGui.SameLine();
                var minutes = configuration.LookbackMinutes;
                ImGui.SetNextItemWidth(110 * Ui.Scale);
                if (ImGui.InputInt("minutes", ref minutes, 5, 30))
                {
                    configuration.LookbackMinutes = Math.Clamp(minutes, 1, 24 * 60);
                    changed = true;
                }
                break;

            case LookbackMode.SinceLastSummary:
                Ui.Hint("Only what is new in each channel, or each tell conversation, since you last summarized it.");
                break;

            default:
                Ui.Hint("Every message currently held, each time.");
                break;
        }

        return changed;
    }

    private void DrawChatTab()
    {
        var changed = DrawFilterHeader();
        if (!configuration.FiltersCollapsed)
            changed |= DrawFilters();

        if (changed)
            configuration.Save();

        Ui.Gap(6);
        ImGui.Separator();

        var mode = configuration.LookbackMode;
        var amount = mode == LookbackMode.Messages ? configuration.LookbackMessages : configuration.LookbackMinutes;
        var selection = plugin.ChatLog.Select(configuration.SelectedChannels, mode, amount, configuration.LastSummaryFor);

        // Channel label -> its messages, in the same order as the channel chips.
        var groups = selection
            .GroupBy(ChatLog.GroupOf)
            .OrderBy(g => ChatLog.OrderOf(g.Key))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Label: g.Key, Entries: g.ToList()))
            .ToList();

        Ui.Gap(6);
        if (selection.Count == 0)
        {
            Ui.Hint(configuration.SelectedChannels.Count == 0 ? "Pick at least one channel."
                : mode == LookbackMode.SinceLastSummary ? "Nothing new since your last summary."
                : "Nothing to summarize: no messages match in this game session.");
        }
        else
        {
            var what = mode == LookbackMode.SinceLastSummary ? "new messages" : "messages";
            var chars = selection.Sum(e => e.Sender.Length + e.Text.Length + 20);
            Ui.Hint($"{selection.Count} {what}  ·  {selection[0].Time:HH:mm} to {selection[^1].Time:HH:mm}  ·  about {chars / 4} tokens");
            if (groups.Count > 1)
                Ui.Hint(string.Join("  ·  ", groups.Select(g => $"{g.Label} {g.Entries.Count}")));
        }

        var buttonLabel = configuration.SummarizePerChannel && groups.Count > 1
            ? $"Summarize {groups.Count} channels"
            : "Summarize chat";
        if (!DrawAction(buttonLabel, selection.Count > 0))
            return;

        var readerName = ReaderName();
        var jobs = new List<SummaryJob>();
        if (configuration.SummarizePerChannel)
        {
            foreach (var (label, entries) in groups)
            {
                jobs.Add(new SummaryJob(
                    label,
                    ChatLog.Format(entries, readerName),
                    Describe(entries),
                    new Dictionary<string, DateTime> { [label] = entries[^1].Time },
                    NamesIn(entries)));
            }
        }
        else
        {
            jobs.Add(new SummaryJob(
                groups.Count == 1 ? groups[0].Label : CombinedTab,
                ChatLog.Format(selection, readerName),
                Describe(selection),
                groups.ToDictionary(g => g.Label, g => g.Entries[^1].Time),
                NamesIn(selection)));
        }

        StartSummary(jobs);
    }

    private static List<string> NamesIn(List<ChatEntry> entries) =>
        entries.Select(e => e.Sender).Where(s => s != "?").Distinct().ToList();

    private static string Describe(List<ChatEntry> entries) =>
        $"{entries.Count} messages, {entries[0].Time:HH:mm} to {entries[^1].Time:HH:mm}";

    private void DrawPasteTab()
    {
        Ui.Section("Text to summarize");

        if (ImGui.Button("Paste from clipboard"))
        {
            var clip = ImGui.GetClipboardText();
            if (!string.IsNullOrEmpty(clip))
                pastedText = clip.Length > MaxPasteLength ? clip[..MaxPasteLength] : clip;
        }
        ImGui.SameLine();
        using (new DisabledScope(pastedText.Length == 0))
        {
            if (ImGui.Button("Clear"))
                pastedText = string.Empty;
        }

        ImGui.InputTextMultiline("##paste", ref pastedText, MaxPasteLength, new Vector2(-1, 150 * Ui.Scale));

        Ui.Hint(pastedText.Length == 0
            ? "Paste or type any text above."
            : $"{pastedText.Length} characters  ·  about {pastedText.Length / 4} tokens");

        if (DrawAction("Summarize text", !string.IsNullOrWhiteSpace(pastedText)))
        {
            StartSummary([new SummaryJob(
                PastedTab,
                pastedText,
                $"pasted text, {pastedText.Length} characters",
                new Dictionary<string, DateTime>(),
                [])]);
        }
    }

    /// <summary>The main button, or a cancel button with progress text while a request is running.</summary>
    private bool DrawAction(string label, bool enabled)
    {
        Ui.Gap(5);

        if (busy)
        {
            if (ImGui.Button("Cancel", new Vector2(110 * Ui.Scale, 34 * Ui.Scale)))
                requestCts?.Cancel();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
            ImGui.TextUnformatted(progress + Ui.Dots());
            ImGui.PopStyleColor();
            return false;
        }

        using (new DisabledScope(!enabled))
            return Ui.PrimaryButton(label + "###action", ImGui.GetContentRegionAvail().X);
    }

    private void DrawResult()
    {
        var currentError = error;
        var all = results;

        // One tab per channel that has a summary, in the same order as the channel chips.
        var tabs = all.Select(r => r.Title).Distinct().OrderBy(TabOrder).ThenBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();

        Ui.Section("Summary");
        var clearWidth = ImGui.CalcTextSize("Clear all").X + (ImGui.GetStyle().FramePadding.X * 2);
        if (all.Count > 0)
        {
            ImGui.SameLine(ImGui.GetContentRegionMax().X - clearWidth);
            using (new DisabledScope(busy))
            {
                if (ImGui.SmallButton("Clear all"))
                {
                    results = [];
                    error = string.Empty;
                    modelProblem = false;
                    SummaryStore.Save(configuration, results);
                }
            }
        }

        // Set by the background task; the settings window is opened here, on the game thread.
        if (openModelPicker)
        {
            openModelPicker = false;
            plugin.PickModel();
        }

        if (currentError.Length > 0)
        {
            Ui.Colored(Ui.Bad, currentError);
            if (modelProblem && ImGui.SmallButton("Pick a model"))
                plugin.PickModel();
        }

        var live = busy && (liveReasoning.Length > 0 || liveAnswer.Length > 0);
        if (tabs.Count == 0)
        {
            if (live)
            {
                DrawLive(new Vector2(-1, -1));
                return;
            }

            if (Ui.BeginCard("##empty", new Vector2(-1, -1)))
                Ui.Hint(busy ? "Working on it" + Ui.Dots() : "Your summary will show up here, one tab per channel.");
            Ui.EndCard();
            return;
        }

        if (live)
            DrawLive(new Vector2(-1, Math.Min(170 * Ui.Scale, ImGui.GetContentRegionAvail().Y * 0.5f)));

        var select = tabToSelect;
        if (select != null)
            tabToSelect = null;

        if (!ImGui.BeginTabBar("##results"))
            return;

        foreach (var tab in tabs)
        {
            var flags = tab == select ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            var keep = true;
            var visible = ImGui.BeginTabItem(tab, ref keep, flags);
            if (!keep)
            {
                // The x on the tab was clicked: drop this conversation's summaries.
                results = results.Where(r => r.Title != tab).ToList();
                SummaryStore.Save(configuration, results);
            }

            if (!visible)
                continue;

            var mine = all.Where(r => r.Title == tab).ToList();
            if (Ui.BeginCard("##card", new Vector2(-1, -1)))
            {
                DrawSection(mine[0], false);
                if (ImGui.SmallButton("Copy"))
                    ImGui.SetClipboardText(mine[0].Text);
                ImGui.SameLine();
                DrawSourceButton(mine[0]);

                if (mine.Count > 1)
                {
                    ImGui.Dummy(new Vector2(0, 10 * Ui.Scale));
                    ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
                    ImGui.TextUnformatted("EARLIER");
                    ImGui.PopStyleColor();
                    for (var i = 1; i < mine.Count; i++)
                    {
                        Divider();
                        DrawSection(mine[i], true);
                        ImGui.PushID(i);
                        DrawSourceButton(mine[i]);
                        ImGui.PopID();
                    }
                }
            }
            Ui.EndCard();
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    /// <summary>The model's reasoning, then its answer, as they arrive. Follows the newest text unless scrolled up.</summary>
    private void DrawLive(Vector2 size)
    {
        var reasoning = liveReasoning;
        var answer = liveAnswer;

        if (Ui.BeginCard("##live", size))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Ui.AccentHover);
            ImGui.TextUnformatted((answer.Length > 0 ? "Writing" : "Thinking") + (liveTitle.Length > 0 ? "  ·  " + liveTitle : string.Empty));
            ImGui.PopStyleColor();
            ImGui.Dummy(new Vector2(0, 2 * Ui.Scale));

            if (reasoning.Length > 0)
                Ui.Hint(reasoning.Trim());
            if (answer.Length > 0)
            {
                if (reasoning.Length > 0)
                    Divider();
                ImGui.TextWrapped(answer);
            }

            if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - (20 * Ui.Scale))
                ImGui.SetScrollHereY(1f);
        }
        Ui.EndCard();
    }

    /// <summary>Opens the messages the summary was made from. They only last until the plugin reloads.</summary>
    private void DrawSourceButton(SummarySection section)
    {
        using (new DisabledScope(section.Source == null))
        {
            if (ImGui.SmallButton("Show messages"))
                plugin.ShowSource(section);
        }

        if (section.Source == null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("The messages behind this summary are gone: chat is only kept in memory, never saved to disk.");
    }

    private static int TabOrder(string tab)
    {
        var index = ChatLog.OrderOf(tab);
        return index != int.MaxValue ? index : tab == CombinedTab ? 1000 : 1001;
    }

    private static void Divider()
    {
        ImGui.Dummy(new Vector2(0, 6 * Ui.Scale));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0, 6 * Ui.Scale));
    }

    /// <summary>What it covers and when it was made, then the summary text.</summary>
    private static void DrawSection(SummarySection section, bool old)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, old ? Ui.Muted : Ui.AccentHover);
        var when = section.At.Date == DateTime.Today ? section.At.ToString("HH:mm") : section.At.ToString("d MMM HH:mm");
        ImGui.TextUnformatted(old ? $"Made {when}" : $"Latest, made {when}");
        ImGui.PopStyleColor();
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
        ImGui.TextUnformatted("·  " + section.Info);
        ImGui.PopStyleColor();
        ImGui.Dummy(new Vector2(0, 2 * Ui.Scale));

        NameText.Draw(section);
        ImGui.Dummy(new Vector2(0, 4 * Ui.Scale));
    }

    /// <summary>The local character's name. Only call this from the game thread.</summary>
    private static string? ReaderName() => Plugin.PlayerState.IsLoaded ? Plugin.PlayerState.CharacterName : null;

    /// <summary>Runs the jobs one after another, showing each summary as soon as it arrives.</summary>
    private void StartSummary(List<SummaryJob> jobs)
    {
        requestCts?.Cancel();
        requestCts?.Dispose();
        var cts = requestCts = new CancellationTokenSource();

        // Read here, on the game thread, not inside the background task.
        var readerName = ReaderName();

        busy = true;
        error = string.Empty;
        modelProblem = false;

        Task.Run(async () =>
        {
            var current = string.Empty;
            try
            {
                for (var i = 0; i < jobs.Count; i++)
                {
                    var job = jobs[i];
                    current = job.Title;
                    progress = jobs.Count == 1
                        ? "Waiting for the model"
                        : $"Summarizing {job.Title} ({i + 1} of {jobs.Count})";

                    liveTitle = jobs.Count == 1 ? string.Empty : job.Title;
                    liveReasoning = liveAnswer = string.Empty;
                    var waiting = progress;
                    var result = await plugin.Llm.SummarizeAsync(job.Text, readerName, (reasoning, answer) =>
                    {
                        if (cts.IsCancellationRequested)
                            return;
                        liveReasoning = reasoning;
                        liveAnswer = answer;
                        if (jobs.Count == 1)
                            progress = answer.Length > 0 ? "Writing" : "Thinking";
                    }, cts.Token).ConfigureAwait(false);
                    progress = waiting;
                    liveReasoning = liveAnswer = string.Empty;
                    results = results.Prepend(new SummarySection(job.Title, result, job.Info, DateTime.Now) { Source = job.Text, Names = job.Names }).Take(MaxHistory).ToList();
                    SummaryStore.Save(configuration, results);
                    if (i == 0)
                        tabToSelect = job.Title;

                    // Only a summary that worked moves that channel's "since last summary" point.
                    if (job.CoveredUntil.Count > 0)
                    {
                        // Swap in a new dictionary: the window reads this one every frame.
                        var updated = new Dictionary<string, DateTime>(configuration.LastSummaryTimes);
                        foreach (var (channel, until) in job.CoveredUntil)
                            updated[channel] = until;
                        configuration.LastSummaryTimes = updated;
                        configuration.Save();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (UnknownModelException ex)
            {
                error = $"Could not summarize {current}: {ex.Message}";
                modelProblem = true;
                openModelPicker = true;
                Plugin.Log.Warning(ex, "Summary request failed");
            }
            catch (Exception ex)
            {
                error = $"Could not summarize {current}: {ex.Message}";
                Plugin.Log.Warning(ex, "Summary request failed");
            }
            finally
            {
                // A newer request may already be running; leave its state alone.
                if (requestCts == cts)
                {
                    busy = false;
                    liveReasoning = liveAnswer = string.Empty;
                }
            }
        });
    }
}
