using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace XivSummarizer.Windows;

/// <summary>Shows the messages a summary was made from, as text that can be selected and copied.</summary>
public class SourceWindow : Window
{
    private const string Id = "###XivSummarizerSource";

    private string text = string.Empty;
    private string info = string.Empty;

    public SourceWindow() : base("Messages" + Id)
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 240),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(620, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Show(SummarySection section)
    {
        text = (section.Source ?? string.Empty).TrimEnd('\n');
        info = section.Info;
        WindowName = $"Messages: {section.Title}{Id}";
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        if (ImGui.Button("Copy all"))
            ImGui.SetClipboardText(text);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Ui.Hint(info + "  ·  drag to select, Ctrl+C to copy");

        // A read-only text box is what gives selection and Ctrl+C; plain ImGui text cannot be selected.
        ImGui.InputTextMultiline("##source", ref text, text.Length + 1, new Vector2(-1, -1), ImGuiInputTextFlags.ReadOnly);
    }
}
