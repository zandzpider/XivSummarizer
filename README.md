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

1. Run `/summarize config` and fill in the **Connection** tab: your endpoint URL (for example `http://localhost:11434/v1`), a token if your server needs one, and a model. **Test connection** checks it and loads the model list.
2. Run `/summarize`, choose channels and how far back to go, and press **Summarize chat**.

The **Pasted text** tab does the same for anything on your clipboard. The tone and layout of the recap come from the instructions on the **Summary** settings tab, which you can rewrite.

Chat history covers the current game session. It survives a plugin reload but not a game restart.

## No local LLM?

Any hosted service with an OpenAI-compatible API works. Sign up, create an API key, and put the key in the **API token** field. [DeepSeek](https://platform.deepseek.com) is a cheap place to start; a few options:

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

Every push to `main` is built by GitHub Actions. To publish a new version, raise `<Version>` in [XivSummarizer.csproj](XivSummarizer/XivSummarizer.csproj) and push: the workflow creates a release tagged with that version, attaches `XivSummarizer.zip`, and updates `repo.json` so installed copies see the update.

## License

[AGPL-3.0](LICENSE.md). Based on [goatcorp/SamplePlugin](https://github.com/goatcorp/SamplePlugin).
