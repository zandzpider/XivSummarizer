using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace XivSummarizer;

/// <summary>One finished summary. Title is the tab it belongs to.</summary>
public sealed record SummarySection(string Title, string Text, string Info, DateTime At);

/// <summary>
/// Keeps finished summaries in a file next to the plugin config, so the result tabs come back
/// after a plugin reload or game restart. Only summaries are saved, never the chat itself.
/// </summary>
public static class SummaryStore
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "summaries.json");

    public static IReadOnlyList<SummarySection> Load(Configuration configuration)
    {
        if (!configuration.RememberSummaries)
            return [];

        try
        {
            lock (Sync)
            {
                if (!File.Exists(FilePath))
                    return [];
                var loaded = JsonSerializer.Deserialize<List<SummarySection>>(File.ReadAllText(FilePath), Options);
                return loaded?.Where(s => s is { Title: not null, Text: not null, Info: not null }).ToList() ?? [];
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not read saved summaries; starting empty");
            return [];
        }
    }

    public static void Save(Configuration configuration, IReadOnlyList<SummarySection> summaries)
    {
        if (!configuration.RememberSummaries)
            return;

        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(summaries, Options));
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not save summaries");
        }
    }

    public static void Delete()
    {
        try
        {
            lock (Sync)
            {
                if (File.Exists(FilePath))
                    File.Delete(FilePath);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not delete saved summaries");
        }
    }
}
