# Investigate a device

Start with its status, then compare the measurements and events around the time of the problem.

![A device overview with status, resources and traffic](../../screenshots/device-overview.png)

## Find and pin a device

1. Open **Devices** and search for the device.
2. Use the status chips (**All**, **Up**, **Down**, **Maintenance**, **Disabled**) or **Filters** (type, location and device group, with **Apply** and **Reset**) to narrow a large network. Use **Columns** to show or hide columns, **Recent** to jump back to recently viewed devices, and click a column heading to sort the list.
3. Open the device to see its details, or select a row to inspect it in the side pane and use **Open device**, **Show alerts for this device**, or **More** for grouping, pinning, rediscovery and maintenance.
4. To keep a device nearby, click the star beside it in the list, or choose **Pin** from the right-click menu or the detail pane's **More** menu.

When a device goes down, recovers, or enters or leaves maintenance, its state fades to the new colour and its row is briefly tinted.

Pinned devices appear at the top of the list and can appear in a [dashboard widget](dashboard.md). To remove a pin, click the star again or choose **Unpin**.

If your LibreNMS account has permission to add devices, use **Add device** in the page header to add one device (optional settings such as port, transport, SNMPv3 algorithms, port matching, location, poller group and force-add sit under **Advanced**), or **Bulk add…** beside it to add several devices at once. **Add several…** in the corner of the Add device dialog switches to bulk add too. In **Bulk add devices**, set shared SNMP or ping options on the left, then either **Paste a list** of hostnames or IP addresses or choose **Import a CSV** (**Save template…** exports a sample file). Only the `hostname` column is required; filled CSV cells override the shared settings. If any entries fail, fix them and choose **Retry failed**.

A value that isn't right, such as a hostname with a space or a port above 65535, is marked under its field when you leave it. Choosing **Add device** marks everything left to fix, including what's missing, and moves to the first. Bulk add checks the shared settings this way, and each device's own in its row.

**Match ports by** sets how LibreNMS recognises a port after the device renumbers its ports: by `ifIndex`, `ifName`, `ifDescr` or `ifAlias`. Leave it on **Server default** unless graphs have ended up on the wrong port after a restart or upgrade. `ifAlias` only works if every port has its own description. In a CSV, use the `port_association_mode` column. It can only be set while adding; afterwards, change it in LibreNMS.

A device's **Overview** opens with four tiles: availability, uptime, ports up and active alerts. For a device that's down, the uptime tile shows how long it's been down and since when, plus its last uptime. **Active alerts** comes first among the cards. Choose **Acknowledge** on an alert to acknowledge it until it clears, or **View alert history** for the rest. **Sensors** lists the readings worth a look first, worst first. Each sensor shows its full name over what it measures and its reading, and a tag marks any that aren't OK.

Device Details shows each device's logo from LibreNMS in its header by default. You can turn this off under **Settings → Theme → Show device logos**.

## Check a busy or failing interface

1. Open the device's **Ports** view.
2. Find the interface by its name or description.
3. Compare its status and traffic with what you expect for that link.
4. Open the relevant graphs and choose a time range covering the incident.
5. Compare the graph with the device's Event log and Alert history.

![Device ports and traffic](../../screenshots/device-ports.png)

### See ports as a table or cards

The Ports view shows a table by default, with every detail in columns you can sort. To scan a long list of ports at a glance, choose **Cards** above the list. Your choice is remembered for every device. You can also set it in **Settings → Devices** under **Ports layout**.

To narrow the list, choose **Up**, **Down** or **Errors** beside the search box. Each shows how many ports the device has in that state. A port with errors is counted under **Errors** whether it's up or down, so the numbers add up to **All**. **Other** appears when the device has ports that are disabled, not monitored or in an unknown state.

Each card shows the port's name and description, its status, traffic in and out, errors, speed and VLANs. The status tag matches the table's Status column, which sorts and groups by the same status:

- **Up · errors**, **Down · errors** or **Errors** in red: errors were counted in either direction, on a port that is up, down, or in another state such as testing. The whole card is tinted red, and its errors say which side they are on, such as **4 in**.
- **Down** in amber: the port is enabled, its link is down and no errors were counted.
- **Up** in green: the link is up with no errors.
- **Disabled**, **Not monitored** or **Unknown** in grey: someone shut the port down, LibreNMS doesn't poll it or ignores it, or its state isn't known. **Up · readings unavailable** is also grey, because without error readings the port can't be called healthy.

A reading LibreNMS hasn't sent says **Unavailable** rather than zero, and traffic shows a dash while a port is not up. VLANs come from the memberships LibreNMS reports for the device. If it reports none, a port's own VLAN is shown as its access/native VLAN. If it reports them but not for this port, the card says **VLANs not reported**.

Search, the state filter, **Group by**, export and the graphs under the list work the same with cards. Group by **VLAN** follows the VLANs each card shows: a **Trunk** group first for ports carrying more than one VLAN, then one group per VLAN in number order for ports carrying only that VLAN, and **No VLAN** last for ports with none to show. Select a card, or move to it with Tab and press Enter or Space, to show that port's graphs.

**VLANs**, **FDB** and **ARP** say how many rows they have beside the search box, such as "3 of 24 VLANs" while you're searching. **Export** saves the rows shown.

A graph shows the history collected by LibreNMS. An empty graph can mean the device or measurement is new, or that LibreNMS has no samples for the selected period.

Under each graph are its values as of LibreNMS's last poll, in and out: traffic, unicast packets, broadcast and multicast, and errors with **Discards**, the packets the port dropped without errors, usually because a queue was full. Discards show the total, the change since the poll before (highlighted when it rose) and the rate. LibreNMS stores these rates as whole numbers, so a slow trickle can show **0/s** while the change still shows it. **–** means LibreNMS doesn't report that value, and **reset** means the counter went back since the last poll, after a restart or a cleared counter. The values are read once when you pick the port, so the port list doesn't wait for them.

A fifth graph, **PoE draw**, appears where the switch keeps Power over Ethernet history for the port: consumption, peak, allocated and available watts. Most switches don't, so most ports show four graphs. A switch's own PoE budget is under **Resources**, and the **PoE budgets** dashboard widget compares switches.

### Change a port's description

1. Select the port, then choose the pencil beside its name, above the graphs. It's also on **Ports → All ports** and **Ports → Neighbours**, where it changes the switch port the neighbour is on.
2. Enter a description of up to 255 characters and choose **Save**. To go back to the device's own description, leave it empty.

This changes LibreNMS, not the device. LibreNMS keeps your description and stops updating it from the device until you clear it. After that, the port has no description until LibreNMS next polls the device and fills it in. LibreNMS can't store `0` or `repoll` as a description.

If your API token isn't allowed to change descriptions, the pencil is turned off once LibreNMS has refused it, and says why. Many LibreNMS versions, including 26.12, allow it only for admins. Notes on a port can't be changed here, because LibreNMS doesn't let other apps read them.

## Check resources and hardware

Open **Resources** under **Hardware** to see how much of its processors, memory, storage and Power over Ethernet budget a device is using. **Storage** lists the three fullest file systems first. Select **Show all** to see the rest, and **View graph** on a card for its history.

A bar is amber from 80% and red from 90%. If LibreNMS has a warning limit for that memory pool, processor or file system, the bar turns amber there instead, and a limit above 90% also moves red to 95%. A processor without a limit in LibreNMS turns red from 90% but never amber. Point at a processor, memory or storage bar to see its limits. **Overview** uses the same colours. The **Storage** card is outlined in the same colours when a file system is over its limit, and says how many are.

Open **Inventory** to see what the device is made of: chassis, power supplies, fans, modules and their serial numbers. **Hide sensors** and **Hide ports** start on, because **Sensors** and **Ports** list those in more detail. Turn either off to see them in the tree, and to include them in a search. The line above the tree counts every entry, hidden or not.

## Check a transceiver

Open **Transceivers** under **Hardware** to see a device's pluggable optics, worst first. Each row shows its port and whether the link is up, the module's type, vendor, model, serial number, wavelength, reach and connector where the module reports them, and its receive and transmit power. Search by port, vendor, model or serial number, and use **Export** to copy or save the rows shown as CSV.

Select a module to see its diagnostics: receive and transmit power, bias current, temperature and supply voltage, with units, status and healthy range. A module with several lanes lists each lane apart. Select the graph button beside a reading to open its history. A module LibreNMS couldn't place in a port is still listed, without a port link, and one without diagnostics says so. Readings LibreNMS files under a transceiver that no single module claims are listed under **Readings not matched to a module** rather than being shown on the wrong module.

**Transceivers** needs LibreNMS 26.12 or later. On older servers it doesn't appear, and **Inventory** shows the device's hardware as before.

## Check a device's sensors

Open **Sensors** under **Health** to see every reading LibreNMS has for the device, worst status first.

- Select a status chip to show only those sensors, and select it again to show them all. Hold Shift or Ctrl as you select to combine statuses. Search narrows the list further.
- Use **Group by** to put sensors under headings. **Measurement** groups them by what they measure, such as temperature or state. **Component** groups them by the part they're on, such as a slot or power supply. Each heading shows how many sensors it has and the worst status, and folds with its arrow. DashyNMS remembers your choice for the devices you open next.
- Select a column heading to sort. Within groups, the sensors sort and the groups stay in order.
- Choose **Graphs** to open the history of one kind of sensor.
- Use the export button to copy or save the rows shown as CSV.

**No limits** means the sensor has a reading, but neither LibreNMS nor your [Health thresholds](maps-and-health.md) give it a limit to judge it against. **No data** means there is no usable reading. **Unknown state** appears only when a sensor reports a state DashyNMS can't judge. When sensors that measure the same thing share a name, each also shows its LibreNMS index, such as **Fan · 1.2**.

**Last change** is when the reading last changed, not when it was last checked. LibreNMS keeps the old time while a reading stays the same, so a steady sensor can show an old time and still be up to date.

![A device's sensors in a table with status chips and Group by](../../screenshots/device-sensors.png)

## Compare sensor history

1. Open the device's graphs and choose the sensor or graph type you need.
2. Set a time range that includes both normal operation and the problem.
3. Compare readings across the sensors, rather than judging one current value alone.

![Temperature history for several sensors](../../screenshots/device-graphs-temperature.png)

Use [Health](maps-and-health.md#check-readings-across-the-network) when you need to compare sensors on several devices.

## Explore a graph over time

Under a device's graphs, and the graphs under its ports, the bar beside the graph shows the period on screen and moves it:

- **Previous interval** and **Next interval** move by the whole period shown. Next stops at the present.
- **Zoom in** and **Zoom out** halve or double the period.
- **Back** and **Forward** return to the periods you looked at before, and **Reset** goes back to the range you chose.

You can also work on the graph itself:

- Drag across the graph to zoom to that stretch. Under the ports, all the graphs follow.
- Hold Shift and drag, or drag with the middle mouse button, to move earlier or later.
- Hold Ctrl and turn the mouse wheel to zoom around the pointer. Hold Shift and turn it to move earlier or later.
- Select the graph with Tab, then use the arrow keys to move, Shift and an arrow to step a whole period, + and - to zoom, Home to reset, and Alt and an arrow to go back or forward.
- On a device's graphs, press F for full screen and Esc to leave it. Under the ports, press Enter to open the graph there first.

Choose **Custom** for an exact period: pick a date and type a 24-hour time, such as 09:00, at each end. Times are in your computer's time zone. Once the period is in the past, the series list stops showing current readings, so they aren't read as values from that time.

### Compare with the previous period

On LibreNMS 26.12 or later, traffic graphs offer **Previous period**. It draws the period of the same length just before the one shown as dashed lines, in the colour of the line each one repeats. The series list names them **Previous in** and **Previous out** with the dates they cover, and you can hide them like any other series. Other graphs, and older LibreNMS versions, don't offer the comparison.

### See what happened on a graph

Under a device's graph, markers show what happened during the period on screen: the device going down and coming back, reboots, port and sensor changes, and alerts raised, acknowledged and recovered. Each marker sits at its time on the graph and stays there as you zoom, move or resize. Markers too close to tell apart become one, with a count.

![A traffic graph with event markers under it, one selected, and the events listed beside it](../../screenshots/device-graphs-events.png)

- **Events** turns the markers on or off.
- **LibreNMS** shows the event log, alert history and outages. **Graylog** and **Unimus** appear once they're set up in Settings, and add the device's log messages and the configuration changes Unimus saw. Each is read on its own, so a slow or failing one doesn't hold up the rest.
- The kinds button, such as **7 of 8 kinds**, chooses what to mark. Everything else in the event log, under **Other**, is off until you turn it on.
- Select a marker, or Tab to the markers and use the arrow keys, to see its events beside the graph. A line through the graph shows exactly when. **Show in event log**, **Show in alert history**, **Open Graylog** and **Compare in Config** take you to where each one came from.
- **List** shows every event in time order. The list also appears by itself when DashyNMS can't find a graph's time axis to place markers on.

On a port's graph, other ports' changes are left out. If a source couldn't be read in full, a note says how far back it reached and why, so a gap isn't mistaken for a quiet spell. A Unimus change is only called a change when an earlier backup is known; the first backup found is marked as a backup time.

## Follow the connection to another device

Open the device's **Neighbours** section to see the links LibreNMS knows about, or open **Ports → Neighbours** in the main sidebar for a network-wide list. Use **New neighbourhood** to save a filter, then choose it above the table whenever you need it. Right-click it to edit, move or delete it, or to show its neighbours on the network map. You can also expand a row's description chevron to read multi-line vendor banners in full, or copy a neighbour's MAC address directly from the table. Selecting a neighbouring device opens it in the same window; use the breadcrumbs or **Alt+Left** and **Alt+Right** to move back and forward. Switch to the network map for a wider view. Missing neighbours usually need checking in LibreNMS discovery and the devices' neighbour protocols.

## Open the device in another tool

Choose **Open in** and select **Web (HTTP)**, **Web (HTTPS)**, **SSH** or **Telnet**. DashyNMS hands the address to an external application. SSH and Telnet need a suitable handler installed on your computer.

## Work with device groups

Open **Groups** under **Devices** in the sidebar. The header counts your groups and how many are static and dynamic.

- Use **All**, **Static** or **Dynamic** to show one kind, or search by name, description or pattern.
- Choose a group's name to see its devices on the Devices page.
- A **static** group holds the devices you choose. Tick them in the list.
- A **dynamic** group holds every device that matches its conditions, and LibreNMS keeps it up to date. Each condition compares a field, such as `devices.hostname`, with a value. Use **Add group** to combine some with AND and others with OR, and drag the dots beside a condition to move it. The **Pattern** column shows the conditions on one line; hover over them to read them all.
- Choose **New group** to make either kind, or the pencil (**Edit group**) to change one. A group's type can't be changed here once it's made.
- If DashyNMS can't read all of a group's conditions, it shows them as text and leaves them alone when you save. Change those in LibreNMS.
- If LibreNMS can't apply your conditions, for example because a regular expression isn't valid, it still saves the group. The dialog stays open so you can correct them.
- Open **More actions** (**…**) on a group to **[Schedule maintenance…](maintenance.md#cover-a-whole-group-or-location)** for all its devices, **Rediscover devices**, **Copy pattern** (dynamic groups) or **Delete group…**. To delete, type the group's name to confirm. Its devices stay in LibreNMS.

## Work with locations

Open **Locations** under **Devices** in the sidebar. The header counts your locations, how many have no coordinates and how many share coordinates with another location.

- The **Coordinates** column says whether a location has a pin on the geographical map:
  - **Locked** keeps the coordinates as set.
  - **Not locked** lets a device's own reported position update them.
  - **No coordinates** means it has no pin.
- **Shared** marks a location with the same coordinates as another. Their pins stack on the map, which usually means coordinates were copied by mistake. Hover over the tag to see which locations they are.
- Choose **Missing or shared coordinates** to list only the locations that need attention, then use the pencil (**Edit location**) to fix them. Choose **New location** to add one.
- Choose a location's name to see its devices.
- Open **More actions** (**…**) on a location to **[Schedule maintenance…](maintenance.md#cover-a-whole-group-or-location)** for all its devices, or **Delete location…**. Deleting says how many devices use it first. The devices stay in LibreNMS without a location.

## Say what each device depends on

When a switch goes down, everything behind it goes quiet too. If LibreNMS knows which devices depend on which, it holds back a device's alerts while every one of its parents is down, so one fault doesn't fill the alert list.

Open **Dependencies** under **Devices** in the sidebar. The table shows each device's parents and how many devices are **Behind it**, directly or through others. Choose a row to see them listed at the side.

![Dependencies: every device with its parents and how many devices are behind it, and one device's details beside the list](../../screenshots/dependencies.png)

- **No parent**, **In a loop** and **Parent disabled or missing** find the gaps. A device that others depend on and that needs no parent itself is a **Root**, and isn't counted as a gap.
- **Unreachable** marks a device LibreNMS can't reach while everything it depends on is down, so you can tell it from the fault itself.
- To change one device, choose it and then **Edit parents…**. A device that would make a loop can't be ticked.
- To change several, tick them and choose **Set parents…** to replace what they have, **Add parent…** to keep it, or **Clear parents**.
- **Export** saves the rows showing as a CSV file.

If your account isn't allowed to edit devices, the buttons are off and say why.

### Let DashyNMS suggest parents

1. Choose **Suggest parents…**.
2. Under **Roots**, tick the devices your network starts from, such as core switches, firewalls or routers. The best guesses are ticked already.
3. Check each suggestion. **Why** says what it's based on, usually the port a device was seen on, and **Match** how sure it is.
4. Pick another parent from the drop-down, or untick any you don't want. A suggestion that would replace a parent you've already set, or move a root that other devices depend on, starts unticked.
5. Choose **Set parents**. You're asked before any are replaced.

![Suggest parents: roots on the left, and each device's suggested parent with the reason and how sure it is](../../screenshots/suggest-parents.png)

Suggestions come from the links LibreNMS discovered over LLDP and CDP, then from shared locations and subnets. Run it again whenever the network changes: it lists only what differs from what's set.

### Follow dependencies from a device

A device's **Overview** has a **Dependencies** card with its parents above it and the devices that depend on it below. Choose one to move the card up or down a level, **Open this device** to open the one it's on, or **Back to** the device you started from. To change the parents, choose **Edit**, then **Edit parents…**.

To see the whole network this way, choose **Show map** on the Dependencies page to open the [Dependencies map](maps-and-health.md#see-what-depends-on-what).

## Edit or delete a device

Open the device and choose **Edit** in its header to update its hostname, display name, type, description, location, contact, poller group, polling status, notes or SNMP settings. A sticky footer at the bottom of the form tracks unsaved changes and provides **Discard** and **Save changes** at any scroll position. Anything LibreNMS wouldn't accept is marked under its field, and nothing is saved until it's fixed.

**Rediscover** is in the device's header, whichever section is open. **Rediscover** and **Schedule maintenance…** also sit at the top of the Edit view. To permanently remove a device from LibreNMS, scroll to the **Danger zone** card at the bottom, choose **Delete device…**, and type the exact device name to confirm. Removing a device deletes its history and graphs and cannot be undone.

For planned work, [schedule maintenance](maintenance.md) before making changes to the device.

## Review potential CVEs

![Vulnerabilities: possible matches across the network with severity, device, firmware and location, and one open beside the list](../../screenshots/vulnerabilities.png)

Open **Vulnerabilities** under **Devices** in the sidebar for a fleet-wide view, or open **Vulnerabilities** in **Device Details** for a single device.

Vulnerability checks are off by default and send no requests until you accept the disclosure for that LibreNMS connection:

- DashyNMS sends only the mapped vendor, product and firmware version directly to NIST's National Vulnerability Database (NVD) and fetches CISA's Known Exploited Vulnerabilities (KEV) catalog.
- Because requests go directly from your computer, NVD and CISA see your connection's public IP address. Device names, IP addresses, locations and LibreNMS tokens stay local.
- Consent applies only to vulnerability checks for the active connection. Choose **Disable…** at any time to stop checks and clear the local advisory cache; signing out also clears cached advisory data.

Once enabled:

- Filter findings by **Severity** (**Critical**, **High**, **Medium**, **Low**), **Uncertain**, **KEV only**, search text, or **Filters** (**Manufacturer**, **OS** and **Location**). In the summary strip, **Affected devices**, **Distinct CVEs** and **KEV flagged** reconcile with all active filters (including severity, KEV, uncertain and search); **Assessed** and **Unsupported** reflect the Manufacturer, OS and Location scope; and **Last update** shows the last completed feed refresh.
- Select a finding to inspect installed firmware, applicable version ranges, CVSS score, publication date, summary, uncertainty or stale-data callouts, and NVD/CISA source links. A KEV flag describes known exploitation of the CVE in the wild, never proof that a device is compromised.
- Double-click a row or choose **Open device details** to jump straight to that device's **Vulnerabilities** section.
- Choose **Unsupported** in the summary strip (or inspect the breakdown card shown in the **No supported devices assessed** empty state) to see every unsupported LibreNMS OS / device type with its device count (for example `HP ProCurve (procurve) · 39`), alongside **Missing firmware version** and **Uncertain matches**. Select any row to inspect those devices, select the button beside an operating system to see whether [the definitions cover it](#see-what-vulnerability-checks-cover), or choose **Configure vulnerability definitions…** to open Settings.
- Choose **Export CSV** to save or copy the currently filtered rows as a formula-safe CSV file, or **Refresh** to retry lookups immediately. Cached advisory results are retained on disk across restarts and reused when NVD or CISA feeds are unreachable once your LibreNMS session is active.
- A result can come with **Why this result may be incomplete**, beside the finding and at the top of the device's **Vulnerabilities** section. It appears there even when nothing matched. See [what the caveats mean](#what-the-caveats-mean).

### See what vulnerability checks cover

![Settings, Vulnerability definitions: the products one operating system maps to, with the first one open to show its hardware, version pattern and caveat](../../screenshots/vulnerability-definitions.png)

1. Open **Settings → Vulnerability definitions** and choose **Browse definitions**.
2. Search by operating system, manufacturer or NVD product, or choose a caveat to list only what it affects. **Custom mappings** shows what comes from your own file. Those entries are marked **Custom** and replace the official definition.
3. Select an operating system to see the NVD products it maps to. Open a product for the hardware it applies to, other NVD names that are checked, the version patterns and any caveats.

To check one device's details, choose **Try a version** and enter its operating system, hardware and version as LibreNMS reports them. You'll see the product and release that would be checked, or why there's no match. This happens on your computer and sends nothing to NVD.

The list shows the definitions in use, including the bundled ones when you're offline, and updates when they refresh.

#### What the caveats mean

| Caveat | What it means |
| --- | --- |
| Few recent CVEs | NVD has few or no recent CVEs for the product, so no matches may only mean that nobody files them. |
| Single releases only | NVD's CVEs name single releases rather than ranges, so other affected releases can be missed. |
| Patch level not reported | LibreNMS doesn't report the patch level, so a device that has the fix can still show a CVE. |
| Product not certain | LibreNMS doesn't report enough to tell which of several products the device is. |
| Release not listed by NVD | NVD doesn't list the release, so its version was compared with the version ranges in the CVEs instead. |

### Configure vulnerability definitions and custom local mappings

DashyNMS maps LibreNMS operating systems and vendor firmware strings (such as Cisco IOS XE image prefixes, FortiOS build/GA suffixes and ArubaOS-Switch / `procurve` train prefixes) to NIST NVD CPE products using declarative vulnerability definitions.

Open **Settings → Vulnerability definitions** to manage how definitions are loaded:

- **Zero device data sent:** downloading vulnerability definitions fetches static public JSON files only. No device names, IP addresses, operating systems or firmware versions are sent when refreshing definitions. Actual NVD CVE lookups remain controlled separately by the opt-in toggle in **Devices → Vulnerabilities**.
- **Offline baseline and automatic refresh:** DashyNMS ships a bundled baseline that works offline immediately. Keep **Automatically refresh vulnerability definitions** turned on to check for updated definitions, or choose **Update definitions** to refresh on demand.
- **Custom repository:** switch to a compatible public HTTPS GitHub repository URL if your organisation maintains its own feed.
- **Custom local mappings:** layer a local JSON file on top of the bundled or remote feed to map internal hardware, niche vendors or custom SNMP firmware strings without waiting for an upstream release. Invalid or corrupt files are rejected safely without losing your working definitions or bundled baseline.

To add local custom mappings:

1. Create a JSON file on your computer (for example `custom-vulnerability-definitions.json`) using the structure below. Each key under `entries` is the normalised, lower-case LibreNMS `os` name (such as `procurve` or `custom-switch`), and each `versionPatterns` regex must include a named `(?<version>...)` capture group (with an optional `(?<update>...)` group):

```json
{
  "schemaVersion": 1,
  "feedVersion": "local-1",
  "entries": {
    "example-switch": {
      "displayName": "Example Switch OS",
      "manufacturer": "Example Networks",
      "products": [
        {
          "part": "o",
          "vendor": "example",
          "product": "switch_os"
        }
      ],
      "versionPatterns": [
        {
          "description": "Strip image prefix and build suffix (e.g. IMG-2.4.1-b12 -> 2.4.1)",
          "pattern": "^(?:IMG-)?(?<version>[0-9]+\\.[0-9]+\\.[0-9]+)(?:-b[0-9]+)?$"
        }
      ],
      "hardwareAliases": {
        "ex-48p": {
          "part": "h",
          "vendor": "example",
          "product": "ex_48p"
        }
      },
      "hardwareOverrides": {
        "ex-48p": [
          {
            "part": "o",
            "vendor": "example",
            "product": "ex_48p_firmware"
          }
        ]
      }
    }
  }
}
```

2. Open **Settings → Vulnerability definitions**, choose **Browse…** beside **Custom local mappings (optional)**, select your JSON file, and choose **Save**.
3. Confirm that **Active source** shows **+ custom local mappings**, then return to **Devices → Vulnerabilities** and choose **Refresh** to evaluate devices using your new mappings.
