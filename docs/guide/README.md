# DashyNMS user guide

<img src="https://dashynms.net/assets/img/favicon.svg" alt="DashyNMS" width="80" height="80">

**Your LibreNMS network, right on your desktop.**

Find an alert, check a device, follow its traffic and keep the information you need on your dashboard. This guide walks you through the jobs you do in DashyNMS.

[Website](https://dashynms.net/desktop/) · [Downloads](https://github.com/DashyNMS/desktop/releases) · [Report a problem](https://github.com/DashyNMS/desktop/issues)

![DashyNMS dashboard with alerts, device status, pinned sensors and traffic](../screenshots/dashboard.png)

You can read this guide in DashyNMS too: choose **Help** in the sidebar, or press **F1** for help with the page you're on.

These pages cover DashyNMS 27.1 for Windows, macOS and Linux. Some controls depend on your LibreNMS permissions and the data your server collects.

## Start here

- [Getting started](getting-started.md): requirements, first sign-in and a tour of the app.
- [Install on Windows](installation/install-windows.md)
- [Install on macOS](installation/install-macos.md)
- [Install on Linux](installation/install-linux.md)

**Try the demo** on the sign-in window if you want to explore before connecting your server.

## Everyday tasks

- [Build your dashboard](how-to/dashboard.md): add widgets, pin sensors and focus log cards on a site.
- [Investigate and acknowledge alerts](how-to/alerts.md): find what fired, record a note and export a handover list.
- [Choose which alerts notify you](how-to/notifications.md): reduce noise and set quiet hours.
- [Investigate a device](how-to/devices.md): check ports, compare graphs and follow neighbours.
- [Check and compare configuration backups](how-to/backups.md): find devices without a good backup, and see how configurations differ.
- [Schedule maintenance and rediscover devices](how-to/maintenance.md): plan work on one device or a selection.
- [Search and export logs](how-to/logs.md): trace events and save the entries you have loaded.
- [Find anything with Network Search](how-to/network-search.md): see which switch port, VLAN and router an address or MAC address is on.
- [Use maps and health readings](how-to/maps-and-health.md): find related devices and check sensor limits.
- [Check that polling is keeping up](how-to/polling.md): spot a silent poller, and devices LibreNMS is missing.
- [Ask about your network with Intelligence](how-to/intelligence.md): set up ChatGPT, Codex, Claude Code, GitHub Copilot or Gemini, choose who answers, and give Dashy a personality.

## Set up your tools

- [Manage alert rules](how-to/alert-rules.md): review conditions and targets before changing shared alerting.
- [Connect Graylog and Unimus](how-to/integrations.md): add messages and configuration backups to device investigations.
- [Change your connection and desktop settings](how-to/settings.md): set a backup address, appearance and start-up behaviour.

## Help and reference

- [Troubleshooting](reference/troubleshooting.md): connection failures, missing data, notifications and useful bug reports.
- [Where DashyNMS keeps your data](reference/your-data.md): saved settings, credentials and how to start again.
- [Differences between Windows, macOS and Linux](reference/platform-differences.md): tray behaviour, updates and how passwords are kept.

If a task is missing from this guide, [open an issue](https://github.com/DashyNMS/desktop/issues) with what you were trying to do. For a security problem, use the [security reporting instructions](../../SECURITY.md).
