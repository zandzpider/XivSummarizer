using System;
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

    private static readonly int[] MessagePresets = [25, 50, 100, 250];
    private static readonly (string Label, int Minutes)[] TimePresets =
    [
        ("10 min", 10), ("30 min", 30), ("1 hour", 60), ("3 hours", 180),
    ];

    private readonly Plugin plugin;
    private readonly Configuration configuration;

    private string pastedText = string.Empty;
    private CancellationTokenSource? requestCts;
    private volatile bool busy;
    private volatile string summary = string.Empty;
    private volatile string error = string.Empty;
    private volatile string summaryInfo = string.Empty;

    public MainWindow(Plugin plugin) : base("Chat Summarizer###XivSummarizerMain")
    {
        this.plugin = plugin;
        configuration = plugin.Configuration;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(580, 600);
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

    private void DrawChatTab()
    {
        var changed = false;

        Ui.Section("Channels");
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

        Ui.Section("How far back");
        var byMessages = configuration.LookbackMode == LookbackMode.Messages;
        if (Ui.Chip("By messages", byMessages) && !byMessages)
        {
            configuration.LookbackMode = LookbackMode.Messages;
            changed = true;
        }
        ImGui.SameLine();
        if (Ui.Chip("By time", !byMessages) && byMessages)
        {
            configuration.LookbackMode = LookbackMode.Minutes;
            changed = true;
        }

        byMessages = configuration.LookbackMode == LookbackMode.Messages;
        var presets = default(Ui.ChipFlow);
        if (byMessages)
        {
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
        }
        else
        {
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
        }

        if (changed)
            configuration.Save();

        var amount = byMessages ? configuration.LookbackMessages : configuration.LookbackMinutes;
        var selection = plugin.ChatLog.Select(configuration.SelectedChannels, configuration.LookbackMode, amount);

        ImGui.Dummy(new Vector2(0, 4 * Ui.Scale));
        if (selection.Count == 0)
        {
            Ui.Hint(configuration.SelectedChannels.Count == 0
                ? "Pick at least one channel."
                : "Nothing to summarize: no messages match in this game session.");
        }
        else
        {
            var chars = selection.Sum(e => e.Sender.Length + e.Text.Length + 20);
            Ui.Hint($"{selection.Count} messages  ·  {selection[0].Time:HH:mm} to {selection[^1].Time:HH:mm}  ·  about {chars / 4} tokens");
        }

        if (DrawAction("Summarize chat", selection.Count > 0))
        {
            var info = $"{selection.Count} chat messages, {selection[0].Time:HH:mm} to {selection[^1].Time:HH:mm}";
            StartSummary(ChatLog.Format(selection), info);
        }
    }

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
            StartSummary(pastedText, $"pasted text, {pastedText.Length} characters");
    }

    /// <summary>The main button, or a cancel button with progress text while a request is running.</summary>
    private bool DrawAction(string label, bool enabled)
    {
        ImGui.Dummy(new Vector2(0, 2 * Ui.Scale));

        if (busy)
        {
            if (ImGui.Button("Cancel", new Vector2(110 * Ui.Scale, 34 * Ui.Scale)))
                requestCts?.Cancel();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor(ImGuiCol.Text, Ui.Muted);
            ImGui.TextUnformatted("Waiting for the model" + Ui.Dots());
            ImGui.PopStyleColor();
            return false;
        }

        using (new DisabledScope(!enabled))
            return Ui.PrimaryButton(label, ImGui.GetContentRegionAvail().X);
    }

    private void DrawResult()
    {
        var currentError = error;
        var currentSummary = summary;

        Ui.Section("Summary");
        if (currentError.Length == 0 && currentSummary.Length > 0)
        {
            const string copyLabel = "Copy";
            var copyWidth = ImGui.CalcTextSize(copyLabel).X + (ImGui.GetStyle().FramePadding.X * 2);
            ImGui.SameLine(ImGui.GetContentRegionMax().X - copyWidth);
            if (ImGui.SmallButton(copyLabel))
                ImGui.SetClipboardText(currentSummary);
        }

        if (Ui.BeginCard("##summary", new Vector2(-1, -1)))
        {
            if (currentError.Length > 0)
            {
                Ui.Colored(Ui.Bad, currentError);
            }
            else if (currentSummary.Length == 0)
            {
                Ui.Hint("Your summary will show up here.");
            }
            else
            {
                DrawParagraphs(currentSummary);
                ImGui.Dummy(new Vector2(0, 6 * Ui.Scale));
                Ui.Hint("From " + summaryInfo);
            }
        }
        Ui.EndCard();
    }

    /// <summary>One wrapped block per line, with extra room between paragraphs.</summary>
    private static void DrawParagraphs(string text)
    {
        var gap = new Vector2(0, ImGui.GetTextLineHeight() * 0.6f);
        var pendingGap = false;
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                pendingGap = true;
                continue;
            }

            if (pendingGap)
                ImGui.Dummy(gap);
            pendingGap = false;
            ImGui.TextWrapped(line.Trim());
        }
    }

    private void StartSummary(string text, string info)
    {
        requestCts?.Cancel();
        requestCts?.Dispose();
        var cts = requestCts = new CancellationTokenSource();

        busy = true;
        error = string.Empty;

        Task.Run(async () =>
        {
            try
            {
                var result = await plugin.Llm.SummarizeAsync(text, cts.Token).ConfigureAwait(false);
                summaryInfo = info;
                summary = result;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                error = "Could not summarize: " + ex.Message;
                Plugin.Log.Warning(ex, "Summary request failed");
            }
            finally
            {
                busy = false;
            }
        });
    }
}
