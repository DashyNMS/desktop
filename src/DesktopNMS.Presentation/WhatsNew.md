# 2.0.0

## New
- **One app for Windows, macOS and Linux.** Use the same DashyNMS on every desktop, with native notifications, start at sign-in and browser sign-in. Installing over 1.x keeps your settings, sign-in and data. {desktop}
- **Meet Intelligence.** Ask about your network in plain words and get read-only answers from LibreNMS, Graylog and Unimus. Every reply shows what it checked, with inline graphs, device states and alert severities. {intelligence}
- **Your choice of AI.** Connect your own ChatGPT plan, or run Codex, Claude Code, GitHub Copilot or Gemini on your computer with locked-down, read-only network tools. Switch providers per chat, choose Brief to Full report detail, and export chats as PDF or Markdown. {swap}
- **Spotlight and Ask Intelligence.** Focus a chat on chosen devices, ports, groups, locations or alerts, or right-click almost anything in the app and pick Ask Intelligence to start a conversation about it. {spotlight}
- **Network Search.** Press Ctrl+Shift+F, or Cmd+Shift+F on macOS, to trace any IP address, subnet, MAC address or hostname from one box. See the switch port, VLAN, routers and any address conflicts in one view. {networksearch}
- **Grouped alerts for LibreNMS 26.10.** When a rule fires on several cores, ports or sensors of one device, see one grouped alert with every fault, its history and group acknowledgement together. {bell}
- **Sensor state names and colours.** Numeric sensor states show readable labels and status colours, from a sensor definitions catalogue that updates on its own. {health}
- **Ports as cards or a table.** Switch between port cards and a table, with one consistent status for every port. {ports}
- **Live logs and CSV export.** Turn on auto-refresh for event and alert logs without losing your filters, focus dashboard log cards with Spotlight, and export logs or alert history to CSV. {logs}
- **Sign in DashyNMS Mobile with a QR code.** Open Settings, Server and scan the QR code from your phone to connect DashyNMS Mobile to the same server without copying an API token. {qr}
- **In-app Help.** Press F1 anywhere or open Help in the sidebar for the complete, searchable user guide for your version. It works offline, and Intelligence can answer how-to questions from it too. {help}
- **Update channels and privacy choices.** Pick Stable, Nightly or Edge updates in Settings, and choose separately whether to share optional error reports or usage data. Both stay off until you turn them on. {shield}

## Improved
- **Settings with Apply.** App information, server details, updates and diagnostics each have their own section, and Apply saves changes without closing the window. {settings}
- **Alert rules for LibreNMS 26.10 and 26.11.** Edit per-entity rule settings and spot rules that reference removed server columns. DashyNMS never rewrites a rule for you. {wrench}
- **Device logos and honest status.** Device Details shows logos from your LibreNMS server, and readings or states your server does not report stay unknown rather than showing zero, up or down. {device}
- **Jump from logs to devices.** Click any entry on the dashboard or in Logs to open that device's log or alerts with the entry selected, with better Graylog host matching. {dashboard}
- **Limited accounts.** Counts state what your account can see, and any alert, device or graph outside your permissions says so instead of failing. {lock}
- **Verified in-place updates.** DashyNMS picks the right package for your system, checks its SHA-256 checksum, and updates in place on macOS and Linux AppImages. {download}

## Fixed
- **Slow sensor lists.** Sensor lists wait longer to load, keep your last good readings while refreshing, and show missing readings as unavailable. {health}
- **MAC table VLANs on LibreNMS 26.11.** Device MAC tables show each address's VLAN number on LibreNMS 26.11 and on older servers. {ports}
- **Neighbours for ping-only devices.** Ping-only devices load and show the switches that see them instead of staying stuck loading. {link}
- **Alert counts and sidebar badge.** Recovered alerts no longer inflate open fault counts, and the sidebar badge uses the worst active severity. {bell}
- **Log filters.** The Logs tab opens with "All devices" and "Any type" selected instead of blank filter boxes. {logs}
