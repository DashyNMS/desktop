# 2.1.0

## New
- **Firmware vulnerabilities, notifications and dashboard widgets:** Opt in under Devices → Vulnerabilities or Device Details to match reported firmware against NIST NVD and CISA KEV, opt into once-per-match advisory notifications and lock-screen privacy under Settings → Notifications, inspect unsupported OS types and configure local mapping overrides in Settings → Vulnerability definitions, and pin configurable Vulnerabilities widgets (severity totals, critical CVEs, newly detected matches, affected devices and firmware coverage) to any dashboard. Ask Intelligence which devices a CVE affects and what to look at first. {shield}
- **Dashboard builder:** Describe a dashboard and Intelligence builds it from live widgets, sized for your screen and checked before anything is applied. {grid}
- **See problems at a glance in a honeycomb.** Custom widgets can show device states or sensor readings as coloured cells, problems first; select one to open the device. {grid}
- **Spotlight any widget on a site.** Keep status, alerts, top talkers, wireless or sensors to a group or location, and put two sites side by side. {grid}
- **Several dashboards.** Keep a dashboard for each job and switch between them from the title, or export one to share. {grid}
- **Zoom, pan and compare a previous period.** Drag across a graph to zoom, step back a period at a time, and see last week's traffic dashed beside this week's on LibreNMS 26.12 or later. {chart}
- **Custom maps on dashboards.** Pin a live custom map to a dashboard as a widget or a full-page dashboard, with nodes coloured by device status and links by traffic. {map}
- **Explore custom maps.** Hover for a device's state or a link's traffic, right-click a node to open its device, ports or graphs, and hide names before taking a screenshot. {map}
- **Draw custom maps your way.** Bend links or run them at right angles, move and restyle several nodes together, and choose from 22 icons and your own legend colours. {map}
- **See what happened on a graph.** Outages, reboots, port changes and alerts are marked along a device's graphs, with Graylog and Unimus changes where you use them. {chart}
- **Discards and PoE on each port.** Port graphs show the latest discards, broadcast and multicast, a PoE draw graph appears where the switch keeps one, and a PoE budgets widget shows which switches are nearly full. {ports}
- **Check optics and spot those at risk.** Device Details lists each transceiver with its light levels lane by lane, Health ranks dBm readings by how close they are to a limit, and an At-risk optics widget keeps watch. {health}

## Improved
- **Chats you can tell apart.** Intelligence shows longer chat titles and when you last used each one, and Settings masks the email you're signed in with. {intelligence}
- **Help that's easier to follow.** Longer pages list their contents, suggest what to read next, and let you enlarge screenshots. {help}
- **Alert history you can read.** A device's past alerts each say what happened in one line, with the raw values under Details and chips to filter by state. {bell}
- **See how long a device has been down.** A down device's Overview leads with its down time and alerts, ready to acknowledge in place. {device}
- **A device's sensors in one table.** Worst first, with status chips, grouping by measurement or component, and like sensors told apart by their index. {health}
- **Spot locations with missing or stacked pins.** Locations flags any without coordinates or sharing them, so map pins land where they should. {map}
- **See at once whether Graylog and Unimus connect.** Test connection shows its result beside the button, with what to fix if it fails. {link}
- **Clearer Groups page.** Filter static or dynamic groups in one click, read each rule on one line, and find every action under More. {device}
- **Start a custom map from a device group.** Lay a group's devices out in one click, and nothing is saved until you press Save. {map}
- **Alert templates with a live preview.** Pick a template to see its rules beside it, and insert variables while a preview shows how the alert will read. {bell}
- **See which disk is filling up.** A device's Resources page lists its fullest file systems first and marks any over its limit, and Inventory leaves out the sensors until you want them. {device}
- **Find the ports with errors in one click.** A device's Ports page now filters by Up, Down or Errors, and switches between cards and a table in place. {ports}
- **See the way to any address.** Network Search now draws the path from router to switch to port, ready to open or copy, and says what each source found. {networksearch}
- **Alert rules you can read at a glance.** Each rule now says what it checks in plain words, with the SQL a click away and delete tucked safely behind More. {bell}
- **Readable accent swatches, grouped notifications and threshold summaries.** Settings → Theme now pairs accent swatches and custom hex with a live WCAG AA button contrast readout, Notifications groups into Which alerts, How and Other events, and Health thresholds shows current bands on each header. {look}
- **Simpler Settings with search, 760 px layout and one Save bar.** Settings now has a sidebar search box, caps controls at 760 px, replaces Apply / Apply & Save with a single Save and Revert bar showing unsaved changes, and shows saved API token state with Replace. {settings}
- **Faster-feeling Neighbours with reconciled counts and MAC copy.** Neighbours now loads with a table skeleton, reconciles header and view counts, clamps multi-line descriptions to equal-height expandable rows, labels New view, and adds one-click MAC copying. {link}
- **Cleaner Graylog with Newer/Older paging and level tags.** Graylog now pages with Newer/Older controls, hides unbounded totals without a time filter, keeps monospace timestamps unclipped with semantic level tags, and moves Live/Paused controls into the toolbar. {logs}
- **Scannable Alert log with state tags and expandable detail.** Alert log now shows unclipped timestamps, middle-truncated device names, semantic state pills, and key-value details that expand inline for raw OIDs and fields. {logs}
- **Clearer Event log with Live/Paused toggle and filter chips.** Event log timestamps now stay unclipped in monospace, auto-updating is visible as a Live/Paused control with its interval, active filters show as removable chips, and Load older sits in a sticky footer. {logs}
- **Every site in view on the geographical map.** The map opens fitted to all your pins, with a searchable list of locations beside it and a link to fix devices without coordinates. {map}
- **Readable network map with legend and list view.** Network map now hides overlapping labels with alerting-first priority, adds a hover card, status and link legend, named zoom controls and keyboard navigation, and pairs the canvas with a searchable List view. {map}
- **Add widgets from a side drawer while editing.** Open the right-hand picker drawer beside your dashboard grid, filter with category chips, and add multiple widgets at once from the count-aware button. {grid}
- **Clearer, clip-free Dashboard.** Dashboard now shows its title, last-updated time and a labelled Edit dashboard button, keeps widgets unclipped at every window and sidebar width, and gives empty widgets direct next actions. {grid}
- **Alerting-first Health with healthy ranges.** Health now opens on critical and warning sensors with a one-click All chip, shows each sensor's healthy range, and hides sentinel values on No data rows. {health}
- **Group alerts by rule and acknowledge together.** Switch between a flat list and per-rule groups, tick rows to use the bulk action bar, and filter device groups with Apply and Reset. {bell}
- **Labelled sidebar and unified status bar.** Wide windows now open with page labels and sub-pages visible, an alert count that never covers the label, and a labelled Refresh now button in the status bar. {desktop}
- **Clearer Devices page.** Filter devices with segmented status chips and a draft Filters popover, pick columns and recent devices cleanly, and find extra actions under More. {device}
- **Consistent dialogs that keep your edits.** Every dialog shares one size, title and button order, and editors ask before Esc throws away unsaved changes. {grid}
- **Safer device editing and deletion.** Edit now pins an unsaved-changes save bar at the bottom and asks you to type a device's name before deleting it. {shield}
- **Higher contrast and screen-reader names.** Primary buttons, links and severity pills meet WCAG AA contrast across themes, and icon buttons and search boxes expose clear accessible names. {look}
- **Website and support.** Find the project at dashynms.net and email support@dashynms.net for help. {link}
