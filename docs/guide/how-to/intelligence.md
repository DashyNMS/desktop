# Ask about your network with Intelligence

Intelligence answers questions about your network in plain words: what's alerting, how a device is doing, where an address is plugged in or what changed overnight. It can also answer how-to questions about DashyNMS from its user guides. It looks things up with DashyNMS's read-only network tools, so it can't change anything on your network.

An answer comes from one of these providers, each with your own account or server:

| Provider | Runs | Account |
| --- | --- | --- |
| ChatGPT | In DashyNMS, or through Codex on this computer | Your ChatGPT plan, or Codex's own sign-in |
| Claude Code | On this computer | Claude Code's own sign-in: a Claude plan or an Anthropic API key |
| GitHub Copilot | On this computer, through the Copilot CLI | The Copilot CLI's own sign-in, on any Copilot plan, Free included |
| Gemini | On this computer, through Antigravity CLI | Antigravity's own sign-in with your Google account: free, AI Pro or Ultra |
| Local model | On a server you run, such as Ollama or LM Studio | None. The server's own API key, if it asks for one |

ChatGPT, Codex, Claude Code and Gemini can search the web for current public information, such as firmware releases, while **Allow web search** is on in **Settings → Intelligence**. Web search is unavailable through GitHub Copilot and local models in DashyNMS. The model picker shows that limitation.

## Set up a provider

Open **Settings → Providers**. The list shows the providers you've added, each with whether it's ready. Choose one to see its connection, account, usage, models and executable. **Add provider** under the list shows every provider DashyNMS supports: choose one to add it, or, if it isn't installed yet, to open its install page.

To remove a provider, choose the bin beside it. Its chats are kept for when you add it again. Removing ChatGPT also signs DashyNMS out of your ChatGPT account. The agents on this computer keep their own sign-in. Removing the local model deletes its saved API key.

### ChatGPT

ChatGPT connects one of two ways. Choose one under **Connect with**:

- **Sign in**: your browser opens to sign in, and DashyNMS never sees your password. You need ChatGPT Plus or Pro.
- **Codex**: uses Codex on this computer with its own sign-in. Install it, for example with `npm install -g @openai/codex` (the Codex app's own copy also works on Windows), sign in once with `codex login`, then choose **Check again**.

Chats made the other way stay saved, and come back when you switch back.

### Claude Code

1. Install Claude Code, for example with `winget install Anthropic.ClaudeCode` on Windows or `curl -fsSL https://claude.ai/install.sh | bash` on macOS and Linux.
2. Sign in once in a terminal with `claude auth login`.
3. Choose **Check again**.

A Claude subscription covers Claude Code. It doesn't give DashyNMS access to the Anthropic API, and DashyNMS never asks for an API key.

### GitHub Copilot

1. Install the GitHub Copilot CLI, for example with `winget install GitHub.Copilot` on Windows or `npm install -g @github/copilot`. VS Code's `copilot` command only offers to install the CLI, so DashyNMS looks for the CLI itself.
2. Sign in once in a terminal with `copilot login`.
3. Choose **Check again**.

The account needs a Copilot plan; Copilot Free works, with its Auto model. DashyNMS's network tools reach Copilot as an MCP server, so **MCP servers in Copilot** must be on at [github.com/settings/copilot/features](https://github.com/settings/copilot/features). If an organisation manages your Copilot, its administrator decides both. When either is off, Copilot shows as **Unavailable** and says which.

### Gemini

1. Install Antigravity CLI, Google's terminal agent: `winget install Google.AntigravityCLI` on Windows, or the installer on [antigravity.google](https://antigravity.google) on macOS and Linux.
2. Sign in once by running `agy` in a terminal.
3. Choose **Check again**.

Gemini's models, including others Google offers through Antigravity, come from your account and are listed as Antigravity names them.

Reading shortened network results requires Antigravity CLI 1.5.17 or later. If your global Antigravity settings grant file access to the generated output path, DashyNMS blocks that grant for the chat. This includes wildcard `read_file(*)` and `write_file(*)` grants, which can leave the result shortened.

DashyNMS looks for each agent on your PATH and in its installer's usual folders. If yours is somewhere else, choose **Browse…** under **Executable** and pick it.

### Local model

A local model answers from a server you run, on this computer or elsewhere on your network. DashyNMS works with servers that have an OpenAI-compatible API with streaming, including Ollama, LM Studio, llama.cpp and vLLM.

1. Start your server and download a chat model that supports tools.
2. In **Settings → Providers**, choose **Add provider**, then **Local model**.
3. Enter the **Server address**, such as `http://localhost:11434` for Ollama or `http://localhost:1234` for LM Studio. DashyNMS connects to it directly, not through a proxy.
4. Enter an **API key** only if your server asks for one. DashyNMS encrypts it on this computer and sends it only to the server you entered it for. If you change the address after testing a key, enter the new server's key.
5. Choose **Test connection**. It shows how many models it found, such as **Connected · 3 models**, or what to fix.
6. Choose a **Default model** and select **Save**. After downloading another model, choose **Test connection** again to list it.

What a model can do decides how useful its answers are. Ollama reports this, and DashyNMS shows it under the default model. Other servers may not, so check the model's own page:

- **Tools**: needed to look anything up on your network. Without them, a model answers only from what you tell it, and a note under the question box says so.
- **Images**: needed to read graphs. Without them, you still see the graph, but the model can't. DashyNMS sends graphs only to a model the server reports as able to read images, which servers other than Ollama may not do.
- **Context length**: how much the model can read at once. Questions, instructions and lookup results all count. Aim for at least 32,000 tokens. Ollama's default is often much lower; raise it by setting `OLLAMA_CONTEXT_LENGTH=32768` where Ollama runs, which uses more memory.

Local models can't search the web here. They vary widely, and a small model can misread results that a hosted one wouldn't, so check answers against what was looked up.

If the server isn't on this computer and its address starts with `http`, what's looked up crosses your network unencrypted, and so does the API key if you entered one. Use `https` with a certificate this computer trusts where you can.

If the local model is your default and its server isn't answering, DashyNMS doesn't send your question to another provider. Start the server, or pick another model yourself in the model picker.

## Choose who answers

After adding or removing a provider, changing its connection or editing its models, select **Save** to keep your changes. **Revert** restores the last saved settings, including any providers you removed before saving.

**Settings → Providers** lists the providers you've added and any DashyNMS finds: an agent installed on this computer, ChatGPT once you've signed in, or Codex installed for ChatGPT. A provider you remove stays off the list, even when DashyNMS finds it again. With none listed, the page says so and offers **Add provider**.

Choose a provider to see whose account it uses. An email address is masked, so it isn't given away in a screenshot or a shared screen. Choose **Show email** to see it.

In **Settings → Providers**, choose a **Default provider** and select **Save**. New chats and dashboard requests use that provider when it's ready. Until you choose one, or when yours isn't ready, they use the first provider that is. DashyNMS then says what's wrong with your default and who answers instead. A local model is the exception: nothing else answers in its place unless you choose it. Nor does anything step in when your default is ready but you've hidden all its models: show one, or pick another model yourself. Removing the default provider makes the next one in the list the default. Existing chats keep their provider. Each provider's **Default setup** sets its model and reasoning level for new chats, and **Choose models** under **Available models** sets which of its models the picker shows.

If **Keep as my default** shows under **Default provider**, the provider shown was picked for you and can change as others become ready. Choose it, then **Save**, to make it your choice.

An empty chat you haven't used moves to your default once it's ready. If you've typed something, picked a model or added something to ask about, it stays where it is, even if you change your default.

To change it for one chat, use the model picker beside the question box. It has a tab for each provider that's ready, the provider's models, and, where the model has them, reasoning levels. More reasoning gives more careful answers, but they take longer and use more of your plan.

Each chat keeps the provider it started with. If you move a chat that already has messages to another provider, DashyNMS asks first. The chat's earlier questions and answers then go to the new provider so it can carry on. Lookup results, and anything the previous provider kept privately, stay behind. The conversation marks the move with an **Agent changed** line, from the old model to the new one.

## Ask, spotlight and export chats

1. Open **Intelligence** from the sparkle icon in the sidebar. Before your first question, DashyNMS explains what's sent and to whom.
2. Type a question and press **Enter** (**Shift+Enter** for a new line). Choose **Stop** while an answer is running to cancel it.
3. Choose **Detail** beside the model picker to set how much answers say, from **Brief** through **Balanced** and **Detailed** to **Full report**. You can set the default and toggle **Colour status indicators** in **Settings → Intelligence**.

Use the **Chats** sidebar on the left to start a **New conversation** (**Ctrl+N**), switch between saved chats, or pin, rename and delete them. Each shows when it was last used, and pointing at its title shows the latest message. To keep a single temporary conversation in memory instead of saving chats, turn on **Single chat mode** in **Settings → Intelligence** and use **Reset temporary conversation** (**Ctrl+N**) to clear it. You can also turn **Show Intelligence** off there to hide the tab and stop its network tools, or turn **Show Dashy Companion** on for the mascot beside the question box.

To focus a chat on specific devices, ports, groups, locations or alerts, add them under **Spotlight** in the **Context** sidebar on the right, or [ask from anywhere](#ask-about-something-you-can-see). The **Context** sidebar also lists devices mentioned in the chat with their current state, their open alerts, and **Looked at** (what tools were called). Choose the target beside a mentioned device to focus the chat on it.

To share or archive a conversation, choose the share icon (**Export this chat**) in the conversation header and pick **Save as PDF…** or **Save as Markdown…**.

## Ask about something you can see

Right-click a device, port, sensor, alert, alert rule, log line, Graylog message, neighbour, search result, map node or link, or Unimus backup, and choose **Ask Intelligence…**. Then choose **In a new chat**, or the chat you have open. The menu item shows only while Intelligence is on and a provider is ready.

What you asked about appears as a chip in the question box, with a few questions to start from above it. Choose one, or type your own. Choose the ✕ on a chip to leave it out. Nothing is sent until you ask.

- Devices, ports, sensors, alerts and rules stay with the chat as its **Spotlight**, so later questions are about them too.
- A log line, Graylog message or graph goes with the next question only.
- On a graph, choose **Explain this graph** to ask about that graph and the time shown.
- A Unimus backup or comparison is offered only while **Config backups** in **Settings → Intelligence** lets Intelligence see configuration.

## Ask about firmware vulnerabilities

Once you've turned on [vulnerability checks](devices.md#review-potential-cves), you can ask:

- Which devices does CVE-2026-12345 affect?
- Which vulnerabilities should we look at first?
- Which devices couldn't be checked, and why?

Answers use the same results as **Devices → Vulnerabilities**. They say when the check ran and how many devices it settled. A potential match means the firmware version is in the published range, not that the device has been compromised. While checks are off, the answer says so. Demo mode doesn't offer this.

## Give Dashy a personality

In **Settings → Intelligence → Personality**, describe how you'd like Dashy to sound, for example "Be blunt and brief. Lead with what's broken." Tick **Use a custom personality** and apply. While it's on, **Custom personality** shows under the question box.

A personality changes tone and wording only. Dashy still checks its facts, uses only the read-only tools, says what it couldn't confirm and keeps to the chat's detail level, whatever the description asks. It can be up to 600 characters. It's sent with each question to the provider answering it, and saved with your settings on this computer, not in chats. Turning it off keeps the text for later. Copilot and Gemini take no separate instructions, so for them DashyNMS sends the personality with a chat's first question, and a change applies from the next new chat.

## Usage and limits

Under the question box, DashyNMS shows the chat's usage as the provider reported it, for example `17% of 5-hour limit used · resets 18:30`. Codex and Claude Code report their plan's 5-hour and weekly windows, and GitHub Copilot its monthly allowance. ChatGPT's sign-in route and Gemini don't report limits, so none is shown for them. DashyNMS never estimates usage or costs.

When a provider stops on a limit, the answer says so. Try again after it resets, or choose another provider.

Separately from your plan, DashyNMS limits what Intelligence asks of your own servers: at most 8 requests at a time to each of LibreNMS, Unimus and Graylog. A question that needs more lookups waits its turn, so it can take a little longer on a busy network.

Two kinds of question can need more than one lookup on a large network, and the answer says when they do:

- **Sensors across the whole network** ("is anything running hot?"), when your LibreNMS account isn't allowed the network-wide sensor list. Devices are then read one by one for about 20 seconds at a time, alerting ones first. Ask again within a few minutes to carry on. A LibreNMS admin can give your account the **global read** role or, on versions with custom roles, one with the `sensor.view` permission, so one lookup covers every device your account can see.
- **Events over a long time** on a busy network. Asking for one kind of event, a device, a group or a location reaches much further back. When part of the time still couldn't be read, the answer says which part.

## Use DashyNMS's tools from your other agents

You can give the same read-only network tools to an agent you use outside DashyNMS, so you can ask about your network in its own window. DashyNMS works with Claude Code, Claude Desktop, Codex, GitHub Copilot CLI, Cursor, VS Code and Antigravity on the same computer.

1. Go to **Settings → Intelligence** and find **Other agents**. It lists the ones on this computer.
2. Choose **Add…** beside an agent. DashyNMS shows exactly what it will add, and to which file.
3. Choose **Add**. Nothing is written before this.
4. Restart the agent. Some ask whether you trust the server, called `dashynms`, the first time.

To take the tools out, choose **Remove** and restart the agent. Do this before you uninstall DashyNMS, or the agent keeps trying to start tools that are gone.

- **Your tokens and passwords are never written to the agent's settings.** Those only say where the tools are and where they ask for your connection. While the tools run, DashyNMS gives them the tokens and passwords they need, on this computer. Only your account can ask. Any program you run yourself could ask too, so only add agents you trust.
- **DashyNMS has to be open and signed in.** Otherwise the tools say why they can't answer. They work again once it is, without restarting the agent.
- **Your settings apply.** Config backups, health thresholds and turning Intelligence off reach these agents straight away. With **Allow web search** off, they're asked to keep your network's data out of web searches, but DashyNMS can't stop one that doesn't. Turn web search off in the agent to be sure.
- **What the tools find goes to the agent's provider**, under your agreement with them.

If an agent says the tools can't connect:

| In Settings or the agent | What to do |
| --- | --- |
| **Uses a DashyNMS in another place** | DashyNMS has moved, or you use more than one copy. Choose **Update…**. |
| **Already has a server called dashynms that DashyNMS didn't add** | You set one up yourself. Remove it from the agent first, or keep using it. |
| **DashyNMS couldn't read** the agent's file | Correct the file, then choose **Check again**. DashyNMS never rewrites a file it can't read. |
| "DashyNMS is running as a different user" | Run both as the same user. On Windows, don't run only one of them as administrator. |
| Nothing is found on your network, on macOS | macOS may ask whether the agent can find devices on your local network. Allow it under **System Settings → Privacy & Security → Local Network**. |

An agent in WSL, in a container or on another computer can't reach DashyNMS. For those, [run the server yourself](https://github.com/DashyNMS/mcp/wiki).

## What the agents can do here

DashyNMS starts Codex, Claude Code, Copilot and Gemini in a locked-down session of its own:

- DashyNMS blocks shell commands, file edits, web browsing, plugins and sub-agents. Gemini can read a generated tool output file from the current conversation when Antigravity shortens a DashyNMS result.
- Web search is on only while **Allow web search** is. Claude Code can search but not open pages itself, so nothing from your network can be passed to a website in an address. Antigravity's search can't be switched off, so with web search off DashyNMS stops a Gemini answer as soon as it starts searching.
- Your MCP servers, hooks and skills are left out of these chats, and these chats don't change your agents' configuration. Codex still reads the rest of its own configuration, such as a custom model provider, and Gemini reads your global Antigravity rules files, if you have any.
- They can reach only DashyNMS's read-only network tools, through a private connection on this computer. Your LibreNMS, Graylog and Unimus credentials stay in DashyNMS.
- They run in an empty folder of DashyNMS's own, so they never see your projects.

If an agent tries to use anything else, DashyNMS stops the answer and says so.

## What's sent and what's kept

Your questions, and what DashyNMS looks up to answer them, go to the company behind the provider: OpenAI for ChatGPT and Codex (or, for Codex, whichever model provider its own configuration names), Anthropic for Claude Code, GitHub for Copilot (which passes them on to the chosen model's maker) and Google for Gemini. With a local model they go to the server address you set, and nowhere else. That includes device names, addresses, alerts, ports, firmware vulnerabilities and log lines, and your personality description if you've set one. Passwords, tokens and SNMP communities are never sent. Config backups are summarised unless you choose otherwise in **Settings → Intelligence**.

This is separate from [vulnerability checks](devices.md#review-potential-cves), which send your firmware versions to NVD. DashyNMS's own lookup never contacts NVD or CISA: it reads results already on this computer, and those go to your provider. With **Allow web search** on, the provider may also search the web for its answer.

DashyNMS keeps saved chats encrypted on this computer. The agents also keep their own record of each saved chat in their own folders, as they do for any conversation, and deleting a chat in DashyNMS leaves that record where it is. **Single chat mode** keeps one temporary chat:

- With ChatGPT and Claude Code, nothing from it is kept on disk.
- With Copilot and Gemini, DashyNMS deletes their record of it once each answer is in, if it can.
- With Codex, its thread lasts only while Codex is running.
- With a local model, DashyNMS holds the conversation in memory only. What the server itself records is up to its own settings.

See [Where DashyNMS keeps your data](../reference/your-data.md) and the [privacy notice](../../../PRIVACY.md).

## If something isn't working

| What you see | What to do |
| --- | --- |
| **Not installed** | Install the agent, or choose its executable with **Browse…**, then choose **Check again**. |
| **Signed out** | Run the sign-in command shown for the provider in a terminal, then choose **Check again**. |
| **Unavailable** | Read the reason shown. For Copilot it's usually the account's plan, or MCP servers turned off. |
| **Not set up** | Enter your local model's server address, then choose **Test connection**. |
| "couldn't reach" your model server | Check the server is running and the address and port are right. For a server on another computer, check it accepts connections from the network. |
| "longer than" a model "can read at once" | Start a new chat, ask something narrower, or raise the model's context length on the server. |
| "couldn't read" its lookups, or it "wrote its lookup as text" | The model doesn't call tools reliably. Choose one made for tool use. |
| "your default provider" is signed out, isn't installed or isn't available | Choose **Open provider settings** and follow what's shown for it, or choose another **Default provider**. |
| "still checking" your default provider | Wait a moment. If it doesn't finish, choose **Check again** in **Settings → Providers**. |
| A provider is missing from the model picker | The picker lists only providers that are ready. Check it in **Settings → Providers**. |
| "couldn't reach DashyNMS's network tools" | Ask again. If it keeps happening, restart DashyNMS. |
| "tried to use one of its own tools" | DashyNMS stopped an answer that went outside its read-only tools. Ask again; if it happens every time, update the agent. |
