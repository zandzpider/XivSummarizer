using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace XivSummarizer.Windows;

public class ConfigWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly Configuration configuration;
    private readonly CancellationTokenSource disposeCts = new();

    private bool showToken;
    private volatile bool testing;
    private volatile bool testOk;
    private volatile string testStatus = string.Empty;
    private volatile List<string> models = [];

    public ConfigWindow(Plugin plugin) : base("Chat Summarizer Settings###XivSummarizerConfig")
    {
        this.plugin = plugin;
        configuration = plugin.Configuration;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 400),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        Size = new Vector2(520, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Dispose()
    {
        disposeCts.Cancel();
        disposeCts.Dispose();
    }

    public override void Draw()
    {
        var changed = false;

        if (ImGui.BeginTabBar("##settings"))
        {
            if (ImGui.BeginTabItem("Connection"))
            {
                changed |= DrawConnection();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Summary"))
            {
                changed |= DrawSummary();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Chat log"))
            {
                changed |= DrawChatLog();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        if (changed)
            configuration.Save();
    }

    private bool DrawConnection()
    {
        var changed = false;

        Ui.Section("OpenAI-compatible server");

        Ui.FieldLabel("Endpoint URL");
        var endpoint = configuration.Endpoint;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##endpoint", "http://localhost:11434/v1", ref endpoint, 512))
        {
            configuration.Endpoint = endpoint;
            changed = true;
        }
        Ui.Hint("The base URL ending in /v1, or the full /chat/completions URL.");

        Ui.FieldLabel("API token");
        var token = configuration.ApiToken;
        ImGui.SetNextItemWidth(-80 * Ui.Scale);
        var tokenFlags = showToken ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password;
        if (ImGui.InputTextWithHint("##token", "optional", ref token, 512, tokenFlags))
        {
            configuration.ApiToken = token;
            changed = true;
        }
        ImGui.SameLine();
        ImGui.Checkbox("Show", ref showToken);
        Ui.Hint("Sent as a Bearer token. Stored in plain text in the plugin's config file.");

        Ui.FieldLabel("Model");
        var model = configuration.Model;
        ImGui.SetNextItemWidth(-80 * Ui.Scale);
        if (ImGui.InputTextWithHint("##model", "empty = the server's default model", ref model, 256))
        {
            configuration.Model = model;
            changed = true;
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var currentModels = models;
        if (ImGui.BeginCombo("##modelpick", "Pick"))
        {
            if (currentModels.Count == 0)
                Ui.Hint("Test the connection to load the list.");
            foreach (var m in currentModels)
            {
                if (ImGui.Selectable(m, m == configuration.Model))
                {
                    configuration.Model = m;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        ImGui.Dummy(new Vector2(0, 8 * Ui.Scale));
        using (new DisabledScope(testing))
        {
            if (ImGui.Button(testing ? "Testing" + Ui.Dots() + "###test" : "Test connection###test", new Vector2(150 * Ui.Scale, 0)))
                TestConnection();
        }

        var status = testStatus;
        if (status.Length > 0)
        {
            ImGui.SameLine();
            Ui.Colored(testOk ? Ui.Good : Ui.Bad, status);
        }

        return changed;
    }

    private bool DrawSummary()
    {
        var changed = false;

        Ui.Section("Instructions for the model");
        var prompt = configuration.SystemPrompt;
        if (ImGui.InputTextMultiline("##prompt", ref prompt, 4000, new Vector2(-1, 150 * Ui.Scale), ImGuiInputTextFlags.None))
        {
            configuration.SystemPrompt = prompt;
            changed = true;
        }

        using (new DisabledScope(configuration.SystemPrompt == Configuration.DefaultSystemPrompt))
        {
            if (ImGui.Button("Reset to default"))
            {
                configuration.SystemPrompt = Configuration.DefaultSystemPrompt;
                changed = true;
            }
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Ui.Hint("This is the system prompt; it decides tone and layout.");

        Ui.Section("Generation");
        var inputWidth = 140 * Ui.Scale;

        var maxTokens = configuration.MaxTokens;
        ImGui.SetNextItemWidth(inputWidth);
        if (ImGui.InputInt("Longest answer, in tokens", ref maxTokens, 50, 200))
        {
            configuration.MaxTokens = Math.Clamp(maxTokens, 32, 32000);
            changed = true;
        }

        var timeout = configuration.TimeoutSeconds;
        ImGui.SetNextItemWidth(inputWidth);
        if (ImGui.InputInt("Give up after, in seconds", ref timeout, 10, 60))
        {
            configuration.TimeoutSeconds = Math.Clamp(timeout, 5, 3600);
            changed = true;
        }

        var overrideTemperature = configuration.OverrideTemperature;
        if (ImGui.Checkbox("Set my own temperature", ref overrideTemperature))
        {
            configuration.OverrideTemperature = overrideTemperature;
            changed = true;
        }

        if (overrideTemperature)
        {
            ImGui.SameLine();
            var temperature = configuration.Temperature;
            ImGui.SetNextItemWidth(inputWidth);
            if (ImGui.SliderFloat("##temperature", ref temperature, 0f, 1.5f, "%.2f"))
            {
                configuration.Temperature = temperature;
                changed = true;
            }
        }
        else
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Ui.Hint("Off: the server's default is used.");
        }

        return changed;
    }

    private bool DrawChatLog()
    {
        var changed = false;

        Ui.Section("History");
        Ui.Hint("Chat from the current game session is kept in memory so it can be summarized. Nothing is written to disk.");

        ImGui.Dummy(new Vector2(0, 4 * Ui.Scale));
        var buffer = configuration.BufferSize;
        ImGui.SetNextItemWidth(140 * Ui.Scale);
        if (ImGui.InputInt("Messages to keep", ref buffer, 500, 1000))
        {
            configuration.BufferSize = Math.Clamp(buffer, 100, 50000);
            changed = true;
        }

        ImGui.Dummy(new Vector2(0, 4 * Ui.Scale));
        var count = plugin.ChatLog.Count;
        using (new DisabledScope(count == 0))
        {
            if (ImGui.Button("Forget held messages"))
                plugin.ChatLog.Clear();
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Ui.Hint($"{count} held right now.");

        return changed;
    }

    private void TestConnection()
    {
        testing = true;
        testStatus = string.Empty;
        var ct = disposeCts.Token;

        Task.Run(async () =>
        {
            try
            {
                var found = await plugin.Llm.ListModelsAsync(ct).ConfigureAwait(false);
                models = found;
                testOk = true;
                testStatus = found.Count == 0
                    ? "Connected, but the server listed no models."
                    : $"Connected. {found.Count} model(s) available.";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                testOk = false;
                testStatus = "Failed: " + ex.Message;
                Plugin.Log.Warning(ex, "Connection test failed");
            }
            finally
            {
                testing = false;
            }
        });
    }
}
