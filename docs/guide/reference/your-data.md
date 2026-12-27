# Where DashyNMS keeps your data

Everything DashyNMS saves stays on your computer, in your own user account. Nothing is kept in an online account.

DashyNMS saves:

- Your settings: your server's address, notification choices (including opt-in firmware advisory notification and lock-screen privacy preferences in `advisory-notifications.json`), dashboards, map layouts and window positions.
- Your saved passwords: your LibreNMS API token, and your Graylog and Unimus passwords if you use them. DashyNMS encrypts these, so only you, signed in to this computer, can read them.
- Your local model server's API key, if you entered one for Intelligence, encrypted in the same way.
- Your Intelligence chats, encrypted in the same way. If Codex, Claude Code, GitHub Copilot or Gemini answers a saved chat, that agent also keeps its own record of it in its own folder (`.codex`, `.claude`, `.copilot` or `.gemini` in your home folder), as it does for any conversation. A custom personality for Dashy is saved with your settings. [Intelligence](../how-to/intelligence.md#whats-sent-and-whats-kept) has the details.
- If you added its network tools to [other agents](../how-to/intelligence.md#use-dashynmss-tools-from-your-other-agents), an entry in each agent's own settings file, with no password or token in it. On Windows, and for the AppImage on Linux, it also keeps a copy of the tools for them to start.
- Logs of what DashyNMS did each day, kept for 14 days. They help when you report a problem.
- Downloaded updates, until they're installed.
- Downloaded sensor definitions and your choice of where they come from.
- Map tiles, kept for a week so maps load faster.
- Device logos from your LibreNMS server and a copy of the help pages for your version, refreshed at most every 30 days.
- Cached firmware advisory results from NIST NVD and CISA KEV if you opt in under **Devices → Vulnerabilities**, stored per account and connection and cleared when you disable the feature or sign out.

The quickest way to find the folder is **Settings → Diagnostics → Open log folder**. Your settings are in the folder above the one that opens.

## Windows

| What | Where |
| --- | --- |
| Settings, saved passwords, chats, logs and updates | `%APPDATA%\DashyNMS` |
| Map tiles, and the network tools for other agents | `%LOCALAPPDATA%\DashyNMS` |
| The app itself | `%LOCALAPPDATA%\Programs\DashyNMS` |

Windows encrypts your saved passwords for your Windows account.

To open one of these folders, paste its location into the address bar in File Explorer and press **Enter**.

## macOS

| What | Where |
| --- | --- |
| Settings, saved passwords, chats, logs and updates | `~/Library/Application Support/DashyNMS/avalonia` |
| Map tiles | `~/Library/Application Support/DashyNMS/tiles` |
| The key that unlocks your saved passwords | Your login Keychain, as **DashyNMS data key** |

`~` means your home folder. To get there in Finder, choose **Go → Go to Folder**, paste the location and press **Return**.

## Linux

| What | Where |
| --- | --- |
| Settings, saved passwords, chats, logs and updates | `~/.config/DashyNMS/avalonia` |
| Map tiles | `~/.local/share/DashyNMS/tiles` |
| The network tools for other agents (AppImage only) | `~/.local/share/DashyNMS/agent-tools` |
| The key that unlocks your saved passwords | Your keyring (GNOME Keyring, KWallet or similar), as **DashyNMS data key** |
| Start when you sign in | `~/.config/autostart/net.dashynms.desktop.desktop` |

If you've set `XDG_CONFIG_HOME` or `XDG_DATA_HOME`, DashyNMS uses those folders instead of `~/.config` and `~/.local/share`.

## Starting again from scratch

**Sign out** is usually all you need. It's at the bottom of the bar down the left of the main window, and on the DashyNMS icon in the notification area or menu bar. It removes your settings, saved passwords and chats, keeps your logs, downloaded updates and sensor definitions source choice, and restarts DashyNMS ready to sign in again.

To remove everything, for example after uninstalling:

1. If you added DashyNMS to other agents, choose **Remove** for each under **Settings → Intelligence → Other agents**. Then quit DashyNMS.
2. Delete the folders listed for your system above.
   If you used Codex, Claude Code, GitHub Copilot or Gemini with Intelligence, their own records of those chats are in their folders in your home folder (`.codex`, `.claude`, `.copilot` and `.gemini`), or wherever you've pointed them with `CODEX_HOME`, `CLAUDE_CONFIG_DIR` or `COPILOT_HOME`, alongside their records of everything else you've used them for. To remove only DashyNMS's, delete those chats from inside each agent, for example with its session or history commands. Deleting a whole folder also removes the agent's sign-in and settings.
3. On macOS, open **Keychain Access**, search for **DashyNMS data key** and delete it. On Linux, run:

   ```bash
   secret-tool clear service DashyNMS account data-key
   ```

On Windows, the uninstaller offers to remove your data for you.

Edge, nightly and stable builds share this data, so switching between them keeps your settings.
