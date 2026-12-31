<p align="center">
  <img src="docs/assets/readme/header.png" alt="DashyNMS logo surrounded by icons for network equipment" width="100%">
</p>

<p align="center">
  <strong>Your LibreNMS network, right on your desktop.</strong><br>
  For Windows, macOS and Linux.
</p>

<p align="center">
  <a href="https://github.com/DashyNMS/desktop/releases/latest"><strong>Download</strong></a> ·
  <a href="https://dashynms.net/desktop/">Website</a> ·
  <a href="docs/guide/README.md">User guide</a> ·
  <a href="https://dashynms.net/desktop/privacy/">Privacy</a>
</p>

DashyNMS is a desktop app for [LibreNMS](https://www.librenms.org/). Sign in once and it sits in your notification area, tells you when an alert fires or clears, and opens to your devices, alerts, maps, logs and graphs when you need to look closer. You don't need to keep a browser tab open.

It works with any LibreNMS server. For your iPhone or iPad, there's [DashyNMS Mobile](https://github.com/DashyNMS/mobile) on the [App Store](https://apps.apple.com/app/dashynms/id6761732613).

![The DashyNMS dashboard: active alerts, alert and device counts, pinned sensors, a traffic graph, pinned and recently viewed devices, top interfaces and the event log](docs/screenshots/dashboard.png)

No server to hand? Choose **Try the demo** in the sign-in window to explore an example network.

## Know when something breaks

DashyNMS shows a desktop notification when an alert fires or clears, and you can acknowledge it from the notification on Windows, macOS and [supported Linux desktops](docs/guide/reference/platform-differences.md#notifications). The tray icon turns amber or red and shows how many alerts are open. Click it to see the worst of them without opening the app.

You decide what's worth a notification. Leave out noisy rules or pick only the ones that matter, for every device or just one. Set how insistent each severity is, and set quiet hours.

Open an alert to see why it fired and what its rule checks. Acknowledge it with a note so your team knows someone is on it, then filter, search or export the list.

![Alerts: every open alert with its severity, device, rule, state and age](docs/screenshots/alerts.png)

## Every device, in detail

Your whole network is in one list you can sort and filter. Open a device to see its status, hardware, ports, sensors, neighbours, VLANs, MAC and ARP tables, graphs and event log. Pin the devices you check most and they stay at the top.

From the same place you can add devices one at a time or in bulk, put them into maintenance, ask LibreNMS to check them again, or connect over SSH, Telnet or the web.

![A device's overview: availability, uptime, ping graph, resources, sensors, neighbours and busiest ports](docs/screenshots/device-overview.png)

## See what happened on a graph

Outages, reboots, port changes and alerts are marked on a device's graphs, so you can match a spike to its cause. Drag to zoom in, step back through time or pick exact dates.

![A device's traffic graph with events marked beneath it, one selected, and the events listed beside it](docs/screenshots/device-graphs-events.png)

## Know which firmware needs patching

DashyNMS can compare your devices' firmware with the US National Vulnerability Database and show which known security flaws may affect them, including the ones attackers already use. Filter the list, export it or open a device from it. Checks are off until you turn them on. The [user guide](docs/guide/how-to/devices.md#review-potential-cves) explains what they send.

![Vulnerabilities: possible matches across the network with severity, device, firmware and location, and one open beside the list](docs/screenshots/vulnerabilities.png)

## Find anything on the network

Type an IP address, subnet, MAC address or device name into Network Search (**Ctrl+Shift+F**, or **Cmd+Shift+F** on a Mac). It shows the switch port and VLAN the endpoint connects to, which routers know about it, any address conflicts, and which sources it couldn't read.

![Network Search for an IP address: the switch port it connects to, the other ports that see it, the router that resolves it and its subnet](docs/screenshots/network-search.png)

## See how it connects

Browse network and geographical maps, build maps of your own, and see each device's neighbours with the ports that link them. Ports lists every port on the network and what it's connected to, Routing every BGP session, OSPF neighbour and VRF, and Health brings sensor readings and wireless devices into one place.

![A device's neighbours drawn as a map, with each neighbour's link, speed and traffic beside it](docs/screenshots/device-neighbours.png)

## All your logs in one place

The Logs tab puts the LibreNMS event log and alert log for your whole network next to your Graylog messages. Search and filter them, switch to **Live** to keep them up to date, and go back up to 1,000 entries. Double-click an entry to open its device.

You can copy or save CSV from the event and alert logs, Graylog, and each device's event log and alert history. Exports cover the entries you've loaded, or the current Graylog page, with your search and sort order applied.

![Logs: the event log for the whole network, with search and filters](docs/screenshots/logs.png)

## Ask about your network

Intelligence answers questions in plain words, using your own ChatGPT plan or an agent on your computer: Codex, Claude Code, GitHub Copilot or Gemini. It can also use a model on your own server, such as Ollama or LM Studio. Agents get only DashyNMS's read-only network tools, so they can look but can't change anything. Each answer shows what it checked, and you can export a chat as PDF or Markdown.

Right-click a device, port, alert or log line to ask about it. You can also use DashyNMS's network tools from Claude Code, Codex, VS Code and other agents outside the app. Read more in the [Intelligence guide](docs/guide/how-to/intelligence.md).

## And more

- **Your own dashboards.** Keep one for each job and switch between them. Build them from widgets for open alerts, device status, sensor readings, graphs, the event log, Graylog messages, and pinned and recent devices. Drag and resize them, start from a ready-made layout, or describe what you want and let Intelligence suggest one. Keep a widget to some devices, a group or a location.
- **A full alert rule editor**, like the one on the LibreNMS website. Build conditions, import from another rule or an SQL query, and choose the devices, groups and locations a rule covers. Edit alert templates and see which rules use each one.
- **Graylog and Unimus.** Search Graylog messages under Logs and on each device, and use your Unimus backups to find devices without a recent one, see what changed and [compare devices' configurations](docs/guide/how-to/backups.md).
- **A backup server address.** If your main LibreNMS address stops answering, DashyNMS switches to the backup.
- **Help built in.** The full [user guide](docs/guide/README.md) works offline inside the app. Open it from **Help** in the sidebar or press **F1**.
- **Dark or light**, with your choice of accent colour. DashyNMS checks for new versions and offers the right update for your system.

<table>
  <tr>
    <td><img src="docs/screenshots/devices.png" alt="Devices: the whole network in one list, with pinned devices at the top"></td>
    <td><img src="docs/screenshots/device-graphs-temperature.png" alt="A device's temperature graph over the last day, each sensor in its own colour with its current reading beside it"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/network-map.png" alt="The network map, drawn from each device's neighbours"></td>
    <td><img src="docs/screenshots/alert-rules.png" alt="Alert rules in plain words, with what each applies to and how many alerts it has firing"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/device-ports.png" alt="A device's ports, with status, traffic, speed, MAC address and the neighbour on each link"></td>
    <td><img src="docs/screenshots/health.png" alt="Health: the temperature sensors that need attention, with the healthy range for each"></td>
  </tr>
</table>

## Private by design

DashyNMS talks to your own LibreNMS server. It contacts Graylog, Unimus or an Intelligence provider only if you set them up, and vulnerability databases only if you turn on firmware checks. There's no DashyNMS account to create. Error reports and usage and performance metrics are optional and stay off until you turn them on. Your API token goes only to your server, or to your phone if you show it the sign-in QR code. Read the full [privacy notes](PRIVACY.md).

## Download

Get DashyNMS from the [latest release](https://github.com/DashyNMS/desktop/releases/latest):

- **Windows**: `DashyNMS-Setup-<version>.exe`. It installs for your own Windows account, so you don't need admin rights.
- **macOS**: signed and notarised disk images for Apple silicon and Intel Macs.
- **Linux**: AppImages for 64-bit Intel/AMD (x64) and ARM64.

The user guide explains how to install, update and remove it on [Windows](docs/guide/installation/install-windows.md), [macOS](docs/guide/installation/install-macos.md) and [Linux](docs/guide/installation/install-linux.md).

## What you need

- Windows 10 (version 1809 or later) or Windows 11, macOS 15 or later, or Linux with a desktop.
- A LibreNMS server you can reach from your computer, with its API turned on, and an account on it with API access.

## Sign in

Open DashyNMS, enter your server's address and choose **Sign in with LibreNMS**. You sign in on your server's own page, the same way you normally do, and DashyNMS creates its API token for you. This needs LibreNMS 26.4 or later and an https address.

You can paste an API token instead, which you'll need on older servers or without https. In LibreNMS, open the settings menu, choose **API → API Tokens** and create one. If you don't have access, your LibreNMS administrator can make one for you.

To sign DashyNMS Mobile in to the same server, open **Settings → Server**, choose **Show QR code** under **Sign in DashyNMS Mobile** and scan the code with your phone's camera. The phone asks before it signs in. It shares this computer's token, so if you want to revoke them separately, create a separate token for the phone.

On Windows and macOS, closing the window keeps DashyNMS running in the notification area or menu bar so it can still notify you. [Getting started](docs/guide/getting-started.md) walks through your first sign-in.

## Help and feedback

Found a bug or have an idea? [Open an issue](https://github.com/DashyNMS/desktop/issues). For common problems, see [troubleshooting](docs/guide/reference/troubleshooting.md).

Enjoying DashyNMS? You can [buy me a coffee](https://buymeacoffee.com/thomaspickup) to support its development.

## Contributing and accessibility

See [CONTRIBUTING.md](CONTRIBUTING.md) to report problems, propose changes and validate them, and [ACCESSIBILITY.md](ACCESSIBILITY.md) for known barriers and supported environments. Everyone taking part follows [the code of conduct](CODE_OF_CONDUCT.md). Report vulnerabilities privately as described in [SECURITY.md](SECURITY.md). Technical notes are in the [developer guide](docs/DEVELOPMENT.md).

---

<sub>DashyNMS isn't affiliated with LibreNMS or Graylog. LibreNMS and Graylog are trademarks of their respective owners.<br>
Project-owned code and assets are MIT licensed; see [LICENSE](LICENSE) and [notices](NOTICES.md).</sub>
