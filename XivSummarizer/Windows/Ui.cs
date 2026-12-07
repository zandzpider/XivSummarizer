using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace XivSummarizer.Windows;

/// <summary>Shared look for both windows: accent colour, pill toggles, section labels, cards.</summary>
internal static class Ui
{
    public static readonly Vector4 Accent = new(0.30f, 0.55f, 0.86f, 1f);
    public static readonly Vector4 AccentHover = new(0.38f, 0.63f, 0.93f, 1f);
    public static readonly Vector4 AccentActive = new(0.24f, 0.47f, 0.77f, 1f);
    public static readonly Vector4 Muted = new(0.62f, 0.64f, 0.68f, 1f);
    public static readonly Vector4 Good = new(0.45f, 0.82f, 0.55f, 1f);
    public static readonly Vector4 Bad = new(1f, 0.50f, 0.48f, 1f);

    private static readonly Vector4 ChipOff = new(1f, 1f, 1f, 0.07f);
    private static readonly Vector4 ChipOffHover = new(1f, 1f, 1f, 0.14f);
    private static readonly Vector4 CardBackground = new(0f, 0f, 0f, 0.28f);

    public static float Scale => ImGuiHelpers.GlobalScale;

    /// <summary>Small accent-coloured caption that starts a group of controls.</summary>
    public static void Section(string text)
    {
        ImGui.Dummy(new Vector2(0, 4 * Scale));
        ImGui.PushStyleColor(ImGuiCol.Text, AccentHover);
        ImGui.TextUnformatted(text.ToUpperInvariant());
        ImGui.PopStyleColor();
    }

    /// <summary>Vertical breathing room, in unscaled pixels.</summary>
    public static void Gap(float pixels) => ImGui.Dummy(new Vector2(0, pixels * Scale));

    /// <summary>Plain caption directly above a single field.</summary>
    public static void FieldLabel(string text)
    {
        ImGui.Dummy(new Vector2(0, 3 * Scale));
        ImGui.TextUnformatted(text);
    }

    public static void Hint(string text) => Colored(Muted, text);

    public static void Colored(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>Rounded toggle. Returns true when clicked.</summary>
    public static bool Chip(string label, bool selected)
    {
        PushChipStyle(selected);
        var clicked = ImGui.Button(label);
        PopChipStyle();
        return clicked;
    }

    /// <summary>Lays chips out left to right and wraps to a new row when the window is too narrow.</summary>
    public struct ChipFlow
    {
        private float used;
        private bool any;

        public bool Next(string label, bool selected)
        {
            var padding = ChipPadding();
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var visible = label.Split("##")[0];
            var width = ImGui.CalcTextSize(visible).X + (padding.X * 2);

            if (any && used + spacing + width <= ImGui.GetContentRegionAvail().X)
            {
                ImGui.SameLine();
                used += spacing + width;
            }
            else
            {
                used = width;
            }

            any = true;
            return Chip(label, selected);
        }
    }

    /// <summary>Wide accent-coloured button for the main action.</summary>
    public static bool PrimaryButton(string label, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentActive);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.One);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6 * Scale);
        var clicked = ImGui.Button(label, new Vector2(width, 34 * Scale));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(4);
        return clicked;
    }

    /// <summary>Dark rounded panel with padding. Always pair with <see cref="EndCard"/>.</summary>
    public static bool BeginCard(string id, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBackground);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * Scale);
        return ImGui.BeginChild(id, size, true);
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    /// <summary>"", ".", "..", "..." cycling, for waiting text.</summary>
    public static string Dots() => new('.', (int)(ImGui.GetTime() * 3) % 4);

    private static Vector2 ChipPadding() => new Vector2(11, 4) * Scale;

    private static void PushChipStyle(bool selected)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 14 * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, ChipPadding());
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? Accent : ChipOff);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, selected ? AccentHover : ChipOffHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentActive);
        ImGui.PushStyleColor(ImGuiCol.Text, selected ? Vector4.One : Muted);
    }

    private static void PopChipStyle()
    {
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar(2);
    }
}

internal readonly struct DisabledScope : IDisposable
{
    private readonly bool disabled;

    public DisabledScope(bool disabled)
    {
        this.disabled = disabled;
        if (disabled)
            ImGui.BeginDisabled();
    }

    public void Dispose()
    {
        if (disabled)
            ImGui.EndDisabled();
    }
}
