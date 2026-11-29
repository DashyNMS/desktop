<p align="center">
  <img src="https://dashynms.pckp.net/assets/img/favicon.svg" alt="" width="96" height="96">
</p>

<h1 align="center">DashyNMS</h1>

<p align="center">
  <strong>Your LibreNMS network, right on your desktop.</strong><br>
  For Windows, macOS and Linux.
</p>

<p align="center">
  <a href="https://dashynms.pckp.net/desktop/">Website</a> ·
  <a href="https://github.com/DashyNMS/desktop/releases/latest">Download</a> ·
  <a href="https://dashynms.pckp.net/desktop/privacy/">Privacy</a>
</p>

---

Keep an eye on your network without living in a browser tab. Sign in once and DashyNMS watches your LibreNMS server from the notification area, tells you as soon as an alert check spots a change, and gives you a full desktop app for devices, alerts, rules, maps and graphs when you need to dig in.

It works with any [LibreNMS](https://www.librenms.org/) server, and has a companion app for your phone, [DashyNMS Mobile](https://github.com/DashyNMS/mobile).

![The DashyNMS dashboard: live alerts, alert and device counts, pinned sensors, a traffic graph, pinned and recently viewed devices, top interfaces and the event log](docs/screenshots/dashboard.png)

No server to hand? Choose **Try the demo** on the sign-in window to look around an example network first.

## What you can do

**Know when something's wrong**
A desktop notification when an alert fires or clears, with **Acknowledge** right on it on Windows, macOS and supported Linux desktops (see [platform differences](docs/guide/reference/platform-differences.md#notifications)). Choose which alerts notify you: leave out the noisy rules, or only hear about the ones that matter, on every device or just one. Choose how insistent each severity is, and set quiet hours. The tray icon turns amber or red with the number of open alerts, and a click on it shows the worst of them without opening the app.

**See what matters first**
Build your own dashboard from widgets: open alerts, device status, sensor readings, graphs, the event log, Graylog messages, pinned and recently viewed devices. Spotlight an event log or Graylog card on some devices, a group or a location to see only their entries. Drag and resize the widgets however you like, or start from a ready-made one.

**Get to the bottom of it**
Open any alert to see exactly why it fired and what its rule is looking for. Acknowledge it with a note so your team knows you're on it, and filter, search or export the list.

**Every device, in detail**
A sortable, filterable list of your whole network. Open a device to see its status, hardware, ports, sensors, neighbours, VLANs, MAC and ARP tables, graphs and event log. Pin the ones you check most so they're always at the top.

**Take action**
Add devices one at a time or in bulk, put them into maintenance, ask LibreNMS to check them again, or connect straight to them over SSH, Telnet or the web.

**Manage your alerting**
A full alert rule editor, as on the LibreNMS website: build conditions, import from another rule or an SQL query, and choose which devices, groups and locations a rule covers. Edit alert templates and see which rules use each one.

**Every log in one place**
The Logs tab brings LibreNMS's event log and alert log for your whole network together with Graylog. Search and filter them, turn on auto-update, go back up to 1,000 entries, and double-click an entry to open its device. Copy or save CSV from the network event and alert logs, Graylog, and each device's Event log and Alert history. Exports include the current Graylog page or the loaded log entries, with the current search and row sort order applied.

**See how it all connects**
Network and geographical maps, maps of your own, and a view of each device's neighbours. Health brings temperature, fan, optical power and signal readings from across your network into one place.

**Find anything on the network**
Search an IP address, subnet, MAC address or device name from one box with Network Search (**Ctrl+Shift+F**, or **Cmd+Shift+F** on macOS). See which switch port and VLAN an endpoint plugs into, which routers know it, any conflicts, and which sources could not be read.

**Ask about your network with Intelligence**
Ask questions in plain words using your own ChatGPT plan or a local agent (Codex, Claude Code, GitHub Copilot or Gemini). Agents run with only DashyNMS's read-only network tools, show what they checked, and can export answers as PDF or Markdown.

**More when you need it**
Connect Graylog to search its messages under Logs and alongside each device, and Unimus to see each device's configuration backups. If your server has a backup address, DashyNMS switches to it when the main one stops answering. Read the full [user guide](docs/guide/README.md) offline inside the app from **Help** in the sidebar or by pressing **F1**.

**At home on your desktop**
Dark or light, with your choice of accent colour. It checks for new versions and offers the update available for your platform.

<table>
  <tr>
    <td><img src="docs/screenshots/alerts.png" alt="Alerts: every open alert with its severity, device, rule, state and age"></td>
    <td><img src="docs/screenshots/devices.png" alt="Devices: the whole network in one list, with pinned devices at the top"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/device-overview.png" alt="A device's overview: availability, uptime, ping graph, resources, sensors, neighbours and busiest ports"></td>
    <td><img src="docs/screenshots/device-graphs-temperature.png" alt="A device's temperature graph over the last day, each sensor in its own colour with its current reading beside it"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/network-map.png" alt="The network map, drawn from each device's neighbours"></td>
    <td><img src="docs/screenshots/alert-rules.png" alt="Alert rules, with how many alerts each has raised and its condition"></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/logs.png" alt="Logs: the event log for the whole network, with search and filters"></td>
    <td><img src="docs/screenshots/health.png" alt="Health: temperature readings from across the network"></td>
  </tr>
</table>

## Private by design

DashyNMS talks to your own LibreNMS server, and to Graylog, Unimus or an Intelligence provider only if you set them up. There's no DashyNMS account to create. Optional error reports and usage and performance metrics stay off until you choose to share them. Your API token never leaves your computer except to go to your server, or to your phone if you show it the sign-in QR code. Read the full [privacy notes](PRIVACY.md).

## Get the app

Download DashyNMS from the [latest release](https://github.com/DashyNMS/desktop/releases/latest):

- **Windows**: `DashyNMS-Setup-<version>.exe`. Installs for your own Windows account, so you don't need admin rights.
- **macOS**: signed and notarised disk images for Apple silicon and Intel Macs.
- **Linux**: AppImages for 64-bit Intel/AMD (x64) and ARM64.

The [user guide](docs/guide/README.md) explains how to install, update and remove it on each system.

## What you need

- Windows 10 (version 1809 or later) or Windows 11, macOS 13 or later, or Linux with a desktop.
- A LibreNMS server you can reach from your computer, with its API turned on, and an account on it with API access.

Open DashyNMS, enter your server's address and choose **Sign in with LibreNMS**. You sign in on your server's own page, however it signs people in, and DashyNMS creates its API token for you. That's it. This needs LibreNMS 26.4 or later and an https address.

You can paste an API token instead: in LibreNMS, open the settings menu, then **API → API Tokens**, and create one. If you don't have access, your LibreNMS administrator can make one for you in a couple of minutes.

To sign DashyNMS Mobile in to the same server, open **Settings → Server**, choose **Show** under **Sign in DashyNMS Mobile** and scan the code with your phone's camera. The phone asks before it signs in. It shares this computer's token, so a separate token for the phone is the better choice if you'd rather revoke them separately.

On Windows and macOS, closing the window keeps DashyNMS running in the notification area or menu bar, so it can still tell you when something needs attention. [Getting started](docs/guide/getting-started.md) walks through the first sign-in.

## Help and feedback

- Found a bug or have an idea? [Open an issue](https://github.com/DashyNMS/desktop/issues). Planned work is tracked there too, under the [milestones](https://github.com/DashyNMS/desktop/milestones).

---

<sub>DashyNMS isn't affiliated with LibreNMS or Graylog. LibreNMS and Graylog are trademarks of their respective owners.<br>
Project-owned code and assets are MIT licensed; see [LICENSE](LICENSE) and [notices](NOTICES.md).<br>
Found a security problem? See [SECURITY.md](SECURITY.md). Technical notes are in the [developer guide](docs/DEVELOPMENT.md).</sub>


## Contributing and accessibility

See [CONTRIBUTING.md](CONTRIBUTING.md) for reports, proposed changes and validation,
[ACCESSIBILITY.md](ACCESSIBILITY.md) for barriers and supported environments, and
[the code of conduct](CODE_OF_CONDUCT.md) for community participation.
Report vulnerabilities privately under [SECURITY.md](SECURITY.md).
