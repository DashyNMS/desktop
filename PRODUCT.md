# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Avalonia 12 on .NET 11: a native desktop app for Windows, macOS and Linux. `Platform` above says `web` only because Impeccable has no desktop value; the app is not a website, and phone or tablet guidance does not apply to it.

## Users

- **Primary:** Network engineers and sysadmins running LibreNMS. They keep DashyNMS open or in the tray through the working day, need to know when something breaks, and then need to find out what is affected and why.
- **Secondary:** Homelab and self-hosted operators running LibreNMS.

## Product Purpose

DashyNMS puts a user's LibreNMS network on their desktop, without a browser tab to keep open. It notifies them when an alert fires or clears, shows devices, alerts, maps, logs, graphs and sensor health in one window, and lets them act on what they find. Success is getting from "something is wrong" to the affected device, port or rule quickly and with confidence in the data.

## Positioning

- **A desktop app, not a wrapped website:** tray icon, native notifications with **Acknowledge** where the system supports it, keyboard shortcuts, and separate windows for devices and graphs.
- **Direct and private:** it connects to the user's own LibreNMS server, and to Graylog, Unimus or an Intelligence provider only if they set one up. There is no DashyNMS account and no relay. The app also contacts GitHub for updates, sensor definitions and help pages, and a map tile server for map backgrounds; `PRIVACY.md` lists everything.
- **Read-only AI over real network data:** Intelligence answers through DashyNMS's read-only network tools, using the user's own ChatGPT plan, an agent on their computer or a model on their own server. Each answer shows what it checked.

## Operating Context

- Every surface in the app is Operate mode: people come to complete a task, often during an incident. Help is the one place they come to read.
- Used on large monitors and laptops alike. The first-run window is 1280 × 800 and the smallest is 900 × 480.
- Data comes from LibreNMS polling and DashyNMS's own refresh interval, so freshness matters: the status bar says when data was last updated and offers **Refresh now**.
- Companion to the LibreNMS web interface and to DashyNMS Mobile. It works with any LibreNMS server, but some features need a recent version.

## Capabilities and Constraints

- **Monitoring:** dashboards with widgets, active alerts, devices, groups, locations, neighbours, network and geographical maps, custom maps, health sensors, event and alert logs, graphs, network search and firmware vulnerability checks.
- **Actions:** acknowledge alerts, add, edit and delete devices, schedule maintenance, rediscover, and edit alert rules and templates. What a user can do follows their LibreNMS permissions.
- **Optional integrations:** Graylog, Unimus and Intelligence. With Unimus: configuration backups for the whole network, and comparisons between devices.
- **Platforms:** Windows 10 1809 or later, macOS 15 or later, and Linux with a desktop session. Tray, notification and update behaviour differ between them; see `docs/guide/reference/platform-differences.md`.
- **Architecture:** view models and services live in `src/DesktopNMS.Presentation` with no UI framework. Views, themes and platform adapters live in `src/DesktopNMS.Avalonia`. Shared code comes from the `DashyNMS.Core` package.
- **Telemetry:** error reports and usage and performance metrics are optional and off until the user turns them on. They never contain monitored network data; see `PRIVACY.md`.
- **Terminology:** use LibreNMS's own words (device, port, sensor, alert rule, poller) so the two interfaces agree.

## Brand Commitments

- **Name and tagline:** DashyNMS, "Your LibreNMS network, right on your desktop."
- **Affiliation:** not affiliated with LibreNMS or Graylog, whose names are trademarks of their owners.
- **Voice:** British English, plain and specific. Say what happened, what it affects and what to do next. State consequences before destructive or data-sharing actions.
- **Assets:** the app icon and the IBM Plex Sans, IBM Plex Mono and Sora fonts in `src/DesktopNMS.Avalonia/Assets`. The fonts keep their SIL Open Font License terms, recorded in `NOTICES.md`.

## Evidence on Hand

- User guide in `docs/guide`, also shown in the app as Help.
- Demo mode (`--demo`), an example network that uses `example.net` names and documentation addresses. Use it for screenshots and design work; never use a real network's data.
- Privacy and accessibility statements in `PRIVACY.md` and `ACCESSIBILITY.md`.
- **Do not invent:** there are no published testimonials, case studies, user counts, benchmarks or accessibility audit results.

## Product Principles

- **Faults first.** What is down or alerting, and why, comes before everything else.
- **Honest data.** Show how fresh data is, what a count measures, and what could not be read. Never let a missing reading look healthy.
- **Dense, but readable.** Experts scan long lists; make them fit without clipping names, times or values.
- **Hard to do damage.** Destructive actions state their consequence, and editors ask before discarding work.
- **Private by default.** Data about the monitored network goes only between the user's computer and their own servers, unless they turn on something that shares it. The app says what will be sent first.

## Accessibility & Inclusion

- No formal conformance audit has been completed, and the project does not claim WCAG conformance (`ACCESSIBILITY.md`).
- Working targets for new and changed UI: at least 4.5:1 contrast for text, an accessible name on every icon-only control, full keyboard use, and respect for the system's reduced-motion setting.
