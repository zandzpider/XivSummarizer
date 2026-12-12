using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XivSummarizer.Windows;

namespace XivSummarizer;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/summarize";

    public Configuration Configuration { get; }
    public ChatLog ChatLog { get; }
    public LlmClient Llm { get; }

    public readonly WindowSystem WindowSystem = new("XivSummarizer");
    private ConfigWindow ConfigWindow { get; }
    private MainWindow MainWindow { get; }
    private SourceWindow SourceWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Migrate();
        ChatLog = new ChatLog(ChatGui, Framework, Configuration);
        Llm = new LlmClient(Configuration);

        ConfigWindow = new ConfigWindow(this);
        MainWindow = new MainWindow(this);
        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(MainWindow);
        SourceWindow = new SourceWindow();
        WindowSystem.AddWindow(SourceWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the chat summarizer. \"/summarize config\" opens the settings.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();
        MainWindow.Dispose();
        ConfigWindow.Dispose();

        CommandManager.RemoveHandler(CommandName);
        ChatLog.Dispose();
        Llm.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().StartsWith("config", StringComparison.OrdinalIgnoreCase))
            ConfigWindow.Toggle();
        else
            MainWindow.Toggle();
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();
    public void ToggleMainUi() => MainWindow.Toggle();

    /// <summary>Opens the settings on the model list, for when the server turned the configured model down.</summary>
    public void PickModel() => ConfigWindow.PickModel();

    /// <summary>Opens the window with the messages a summary was made from.</summary>
    public void ShowSource(SummarySection section) => SourceWindow.Show(section);
}
