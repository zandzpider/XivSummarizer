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
    private bool selectConnection;
    // Set when a summary failed on the model name; the list is then shown in the open until a listed model is chosen.
    private bool pickingModel;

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

    /// <summary>Opens on the Connection tab and loads the server's models, so one can be picked right away.</summary>
    public void PickModel()
    {
        IsOpen = true;
        BringToFront();
        selectConnection = true;
        pickingModel = true;
        if (!testing)
            TestConnection();
    }

    public override void Draw()
    {
        var changed = false;

        if (ImGui.BeginTabBar("##settings"))
        {
            var connectionFlags = selectConnection ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            selectConnection = false;
            if (ImGui.BeginTabItem("Connection", connectionFlags))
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

        Ui.Section("Service");
        var flow = default(Ui.ChipFlow);
        foreach (var (service, info) in Configuration.Services)
        {
            if (flow.Next(info.Label, configuration.Service == service) && configuration.Service != service)
            {
                configuration.Service = service;
                models = [];
                pickingModel = false;
                testStatus = string.Empty;
                changed = true;
            }
        }

        var custom = configuration.Service == LlmService.Custom;
        var active = Configuration.Services[configuration.Service];
        Ui.Hint(custom
            ? "Your own server, local or remote. Anything that speaks the OpenAI API works: llama.cpp, Ollama, LM Studio, vLLM and others."
            : $"{active.Label} is a hosted service that speaks the OpenAI API. It needs an API key, and the chat you summarize is sent to it.");

        if (custom)
        {
            Ui.FieldLabel("Endpoint URL");
            var endpoint = configuration.Endpoint;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##endpoint", "http://localhost:11434/v1", ref endpoint, 512))
            {
                configuration.Endpoint = endpoint;
                changed = true;
            }
            Ui.Hint("The base URL ending in /v1, or the full /chat/completions URL.");
        }

        Ui.FieldLabel(custom ? "API token" : "API key");
        var token = configuration.ActiveToken();
        ImGui.SetNextItemWidth(-80 * Ui.Scale);
        var tokenFlags = showToken ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password;
        if (ImGui.InputTextWithHint("##token", custom ? "optional" : "paste your key here", ref token, 512, tokenFlags))
        {
            configuration.SetActiveToken(token);
            changed = true;
        }
        ImGui.SameLine();
        ImGui.Checkbox("Show", ref showToken);
        if (!custom)
        {
            if (ImGui.SmallButton($"Get a key from {active.Label}"))
                Dalamud.Utility.Util.OpenLink(active.KeyUrl);
            ImGui.SameLine();
        }
        Ui.Hint("Stored in plain text in the plugin's config file.");

        Ui.FieldLabel("Model");
        var model = configuration.ActiveModel();
        ImGui.SetNextItemWidth(-80 * Ui.Scale);
        if (ImGui.InputTextWithHint("##model", custom ? "empty = the server's default model" : "test the connection, then pick one", ref model, 256))
        {
            configuration.SetActiveModel(model);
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
                if (ImGui.Selectable(m, m == configuration.ActiveModel()))
                {
                    configuration.SetActiveModel(m);
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }

        if (pickingModel && currentModels.Contains(configuration.ActiveModel().Trim()))
            pickingModel = false;
        if (pickingModel)
        {
            var wanted = configuration.ActiveModel().Trim();
            Ui.Colored(Ui.Bad, wanted.Length == 0
                ? "The server wants a model name. Pick one below."
                : $"The server has no model called \"{wanted}\". Pick one below.");
            if (currentModels.Count > 0)
            {
                if (Ui.BeginCard("##modellist", new Vector2(-1, 140 * Ui.Scale)))
                {
                    foreach (var m in currentModels)
                    {
                        if (ImGui.Selectable(m + "##list"))
                        {
                            configuration.SetActiveModel(m);
                            changed = true;
                        }
                    }
                }
                Ui.EndCard();
            }
            else if (testing)
            {
                Ui.Hint("Loading the server's models" + Ui.Dots());
            }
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
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Only the summary itself counts. A model that thinks first can reason for as long as it needs.");

        var thinking = configuration.Thinking;
        if (ImGui.Checkbox("Let the model think before it answers", ref thinking))
        {
            configuration.Thinking = thinking;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: the summary starts right away, which is much faster and cheaper.\nOn: slower; can be a little better at who did what in a long or messy chat.\nSome models always think, or never do, whatever is set here.");

        var timeout = configuration.TimeoutSeconds;
        ImGui.SetNextItemWidth(inputWidth);
        if (ImGui.InputInt("Give up after, in seconds of silence", ref timeout, 10, 60))
        {
            configuration.TimeoutSeconds = Math.Clamp(timeout, 5, 3600);
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("How long the server may send nothing at all. A model that is still thinking or writing is not cut off.");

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

        Ui.Section("Summaries");
        var remember = configuration.RememberSummaries;
        if (ImGui.Checkbox("Keep summaries after a reload", ref remember))
        {
            configuration.RememberSummaries = remember;
            changed = true;
            if (!remember)
                SummaryStore.Delete();
        }
        Ui.Hint("On: finished summaries are saved to a file in the plugin's config folder, so the result tabs come back after a plugin reload or game restart. The chat itself is never saved. Turning this off deletes the file.");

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
