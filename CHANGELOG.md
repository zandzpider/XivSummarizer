# Changelog

The section for a version becomes the notes of its GitHub release. Add one whenever `<Version>` is raised.

## 0.1.2.0

- "Show messages" on a summary opens the chat it was made from in its own window, where you can select and copy the text.
- Player names in a summary are coloured, one colour per player, so it is easier to see who did what.
- The messages behind a summary are kept until the plugin reloads; they are never saved to disk.

## 0.1.1.0

- Pick your AI service in settings: your own local server, OpenRouter, DeepSeek or OpenAI.
- Each channel is summarized on its own and gets its own result tab. Tells get one tab per player.
- New ranges: "Since last summary", tracked per channel, and "Everything".
- Result tabs keep earlier summaries, can be closed, and come back after a plugin reload.
- The filters can be folded away once they are set.
- Players from another world show as Name@World.
- Summaries are better at who said and did what, and address you as "you".

## 0.1.0.0

First release.

- Summarize recent chat from the channels you pick, by number of messages or by time.
- Summarize any pasted text.
- Works with any OpenAI-compatible endpoint, with an optional API token.
