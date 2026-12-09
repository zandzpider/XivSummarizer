using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;

namespace XivSummarizer.Windows;

/// <summary>
/// Draws a summary as wrapped paragraphs with the names of the players who spoke in colour,
/// one colour per player. ImGui's own wrapped text is one colour only, so this lays words out itself.
/// </summary>
internal static class NameText
{
    private static readonly Vector4[] Palette =
    [
        new(1.00f, 0.80f, 0.40f, 1f),
        new(0.45f, 0.85f, 0.80f, 1f),
        new(0.95f, 0.62f, 0.82f, 1f),
        new(0.62f, 0.88f, 0.52f, 1f),
        new(1.00f, 0.66f, 0.44f, 1f),
        new(0.74f, 0.70f, 1.00f, 1f),
        new(0.52f, 0.80f, 1.00f, 1f),
        new(0.86f, 0.90f, 0.46f, 1f),
    ];

    /// <summary>Part of a word in one colour; -1 is the normal text colour.</summary>
    private readonly record struct Piece(string Text, int Color);

    /// <summary>Pieces that must stay together on a line, such as a name and the comma after it.</summary>
    private sealed record Word(Piece[] Pieces);

    // Splitting is done once per summary. A null entry is a blank line.
    private static readonly ConditionalWeakTable<SummarySection, List<Word[]?>> Cache = new();

    public static void Draw(SummarySection section)
    {
        var lines = Cache.GetValue(section, Parse);
        var style = ImGui.GetStyle();
        var spacing = style.ItemSpacing.Y;
        var paragraphGap = ImGui.GetTextLineHeight() * 0.6f;
        var spaceWidth = ImGui.CalcTextSize(" ").X;

        // Rows of one paragraph sit flush, like ImGui's own wrapped text; the gaps are added by hand.
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(style.ItemSpacing.X, 0));
        var first = true;
        var pendingGap = false;
        foreach (var line in lines)
        {
            if (line == null)
            {
                pendingGap = true;
                continue;
            }

            if (!first)
                ImGui.Dummy(new Vector2(0, pendingGap ? paragraphGap + (spacing * 2) : spacing));
            first = false;
            pendingGap = false;
            DrawLine(line, spaceWidth);
        }

        ImGui.Dummy(new Vector2(0, spacing));
        ImGui.PopStyleVar();
    }

    private static void DrawLine(Word[] words, float spaceWidth)
    {
        var available = ImGui.GetContentRegionAvail().X;
        var x = 0f;
        foreach (var word in words)
        {
            var width = 0f;
            foreach (var piece in word.Pieces)
                width += ImGui.CalcTextSize(piece.Text).X;

            if (x > 0 && x + spaceWidth + width <= available)
            {
                ImGui.SameLine(0, spaceWidth);
                x += spaceWidth;
            }
            else
            {
                x = 0;
            }

            for (var i = 0; i < word.Pieces.Length; i++)
            {
                if (i > 0)
                    ImGui.SameLine(0, 0);

                var piece = word.Pieces[i];
                if (piece.Color >= 0)
                    ImGui.PushStyleColor(ImGuiCol.Text, Palette[piece.Color]);
                ImGui.TextUnformatted(piece.Text);
                if (piece.Color >= 0)
                    ImGui.PopStyleColor();
            }

            x += width;
        }
    }

    private static List<Word[]?> Parse(SummarySection section)
    {
        var names = Variants(section.Names);
        var lines = new List<Word[]?>();
        foreach (var raw in section.Text.Split('\n'))
        {
            var line = raw.Trim();
            lines.Add(line.Length == 0 ? null : Words(line, Colors(line, names)));
        }

        return lines;
    }

    /// <summary>
    /// The ways a player may be written, longest first: "First Last@World", "First Last" and "First".
    /// </summary>
    private static List<(string Text, int Color)> Variants(IReadOnlyList<string>? senders)
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sender in senders ?? [])
        {
            if (string.IsNullOrWhiteSpace(sender))
                continue;

            var name = sender.Split('@')[0].Trim();
            var color = ColorOf(name);
            found.TryAdd(sender, color);
            found.TryAdd(name, color);

            // A lone first name is how the model usually refers to someone after the first mention.
            var firstName = name.Split(' ')[0];
            if (firstName.Length >= 3)
                found.TryAdd(firstName, color);
        }

        return found.Select(p => (p.Key, p.Value)).OrderByDescending(p => p.Key.Length).ToList();
    }

    /// <summary>Same colour for the same player every time, also after a restart.</summary>
    private static int ColorOf(string name)
    {
        var hash = 2166136261;
        foreach (var c in name)
            hash = (hash ^ c) * 16777619;
        return (int)(hash % (uint)Palette.Length);
    }

    /// <summary>Colour for every character of the line: a palette index inside a name, -1 elsewhere.</summary>
    private static int[] Colors(string line, List<(string Text, int Color)> names)
    {
        var colors = new int[line.Length];
        Array.Fill(colors, -1);
        if (names.Count == 0)
            return colors;

        for (var i = 0; i < line.Length; i++)
        {
            // Names only count as whole words, so "Ann" does not light up inside "Annoyed".
            if (i > 0 && char.IsLetterOrDigit(line[i - 1]))
                continue;

            foreach (var (text, color) in names)
            {
                var end = i + text.Length;
                if (end > line.Length || string.CompareOrdinal(line, i, text, 0, text.Length) != 0)
                    continue;
                if (end < line.Length && char.IsLetterOrDigit(line[end]))
                    continue;

                Array.Fill(colors, color, i, text.Length);
                i = end - 1;
                break;
            }
        }

        return colors;
    }

    private static Word[] Words(string line, int[] colors)
    {
        var words = new List<Word>();
        var i = 0;
        while (i < line.Length)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
                continue;
            }

            var pieces = new List<Piece>();
            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]))
            {
                i++;
                if (i == line.Length || char.IsWhiteSpace(line[i]) || colors[i] != colors[start])
                {
                    pieces.Add(new Piece(line[start..i], colors[start]));
                    start = i;
                }
            }

            words.Add(new Word(pieces.ToArray()));
        }

        return words.ToArray();
    }
}
