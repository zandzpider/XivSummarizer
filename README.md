# Chat Summarizer

A [Dalamud](https://github.com/goatcorp/Dalamud) plugin for FFXIV that catches you up on chat you missed.
Pick the channels and how far back to look, and it sends that chat to your own LLM and shows a short, readable recap. It can also summarize any text you paste in.

It talks to any OpenAI-compatible chat completions endpoint, such as llama.cpp, Ollama, LM Studio or vLLM, with an optional API token. Chat is only held in memory and is only sent to the endpoint you configure.

## Install

1. In game, open `/xlsettings` and go to **Experimental**.
2. Under **Custom Plugin Repositories**, add this URL, tick it as enabled and save:

   ```
   https://raw.githubusercontent.com/zandzpider/XivSummarizer/refs/heads/main/repo.json
   ```

3. Open `/xlplugins`, search for **Chat Summarizer** and install it.

## Use

1. Run `/summarize config` and pick a service on the **Connection** tab: **Custom / local** for your own server (enter its URL, for example `http://localhost:11434/v1`), or **OpenRouter**, **DeepSeek** or **OpenAI** (paste an API key). **Test connection** checks it and loads the model list.
2. Run `/summarize`, choose channels and how far back to go, and press **Summarize chat**. "Since last summary" covers only what is new since you last summarized; the other choices are a number of messages, a time span, or everything held.

The **Pasted text** tab does the same for anything on your clipboard. The tone and layout of the recap come from the instructions on the **Summary** settings tab, which you can rewrite.

Each channel is summarized on its own and gets its own result tab; tells get one per player. Chat history covers the current game session and is never written to disk. Finished summaries are saved in the plugin's config folder so the tabs come back after a reload, which you can turn off on the **Chat log** settings tab.

## No local LLM?

OpenRouter, DeepSeek and OpenAI are built in: sign up, create an API key, pick the service and paste the key. [DeepSeek](https://platform.deepseek.com) is a cheap place to start. Any other hosted service with an OpenAI-compatible API works through **Custom / local** with its endpoint URL:

| Service | Endpoint URL |
| --- | --- |
| [DeepSeek](https://platform.deepseek.com) | `https://api.deepseek.com` |
| [OpenRouter](https://openrouter.ai) | `https://openrouter.ai/api/v1` |
| [Groq](https://console.groq.com) | `https://api.groq.com/openai/v1` |
| [OpenAI](https://platform.openai.com) | `https://api.openai.com/v1` |

Press **Test connection** to load the service's model list and pick one. Hosted services usually charge per use, and the chat you summarize is sent to them, so keep that in mind for private conversations.

## Build from source

You need the .NET 10 SDK and a Dalamud install from XIVLauncher (the build reads it from `%AppData%\XIVLauncher\addon\Hooks\dev`).

```
git clone https://github.com/zandzpider/XivSummarizer.git
cd XivSummarizer
dotnet build XivSummarizer.slnx -c Release
```

To load your build, add the full path of `XivSummarizer/bin/x64/Release/XivSummarizer.dll` under `/xlsettings` → **Experimental** → **Dev Plugin Locations**, then enable it in `/xlplugins` → **Dev Tools** → **Installed Dev Plugins**.

## Releasing

Every push to `main` is built by GitHub Actions. To publish a new version, raise `<Version>` in [XivSummarizer.csproj](XivSummarizer/XivSummarizer.csproj), add a section for it to [CHANGELOG.md](CHANGELOG.md), and push: the workflow creates a release tagged with that version with that section as its notes, attaches `XivSummarizer.zip`, and updates `repo.json` so installed copies see the update.

## License

[AGPL-3.0](LICENSE.md). Based on [goatcorp/SamplePlugin](https://github.com/goatcorp/SamplePlugin).
