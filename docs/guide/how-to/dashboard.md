# Build your dashboard

Make the dashboard the first place you check during a shift. Start with open alerts and device status, then add the graphs and sensors you use most.

![Dashboard with monitoring widgets](../../screenshots/dashboard.png)

## Add and arrange widgets

On your first run, the Welcome card offers **Use the starter dashboard** for a ready-made layout, or **Choose widgets…** to pick your own.

1. Open **Dashboard** and choose **Edit dashboard** in the page header. The header also shows when the dashboard last updated and how often it refreshes.
2. Choose **Add widgets** to slide open the right-hand widget drawer beside your layout, which makes room for it. Filter by search or category chips, select one or more widget cards, and choose **Add N widgets**.
3. Configure the widget where it asks for a device, graph or time range.
4. Drag a widget's title bar to move it, or drag its bottom-right corner to resize it. With a widget selected, use the arrow keys to move it and **Shift+Arrow** keys to resize it.
5. Choose **Done** to finish editing.

Use **Undo** while editing to reverse a change, or **Cancel** to abandon the editing session. **Arrange** → **Tidy up** closes gaps in the layout without resizing widgets. Each widget's **⋯** menu lets you choose **Set up…**, **Rename** (**F2**), **Size**, **Duplicate** (**Ctrl+D**) or **Remove** (**Delete**), whether or not edit mode is on.

A useful first layout pairs **Alert totals** and **Device status** near the top with **Active alerts** and a traffic graph underneath. Leave room for the event log so you can compare an alert with recent changes.

Counts and rings move briefly to their new values when LibreNMS changes them, and alerts come and go as they do on the Alerts page. To stop this, see [Turn animations off](settings.md#turn-animations-off).

## Describe a dashboard or widget

**Edit dashboard** → **Ask…** always works on the dashboard you have open. Describe what you need to spot, or ask what the layout misses. To start fresh, choose **New dashboard** from the dashboard switcher, name it and choose **Describe a dashboard…** or **Add widgets**. Ask and Describe appear only when Intelligence is enabled and you have accepted its data sharing notice.

For one widget, choose **Add widgets** → **Create widget…**. Switch between **Describe** and **Build** without losing your prompt or edits.

On an empty dashboard, choose **Generate dashboard**. Intelligence is told how much of your screen the dashboard has and what each built-in widget can show, so it uses a built-in widget whenever one fits, keeps it to a group or location if you name one, and builds a custom view only for something no built-in can show, such as a honeycomb you ask for. For example, it can pair the fleet's **Active alerts** with **Alert totals** for one group. Describe how it should look in your own words, such as "compact", "large graphs", "make alerts prominent" or "readable across the room".

Blue hexagons fill the empty dashboard while Intelligence works. DashyNMS then works out each widget's size from what it shows: counts stay compact, graphs wide, and lists, rankings and logs tall enough to read. It gives your main goal the most room, keeps related widgets together and uses the whole width of your screen. When the layout is ready, each widget's frame and title appear where it will stay, then the animation fades into the real widgets, which load one by one. Choose **Undo** to remove the whole layout in one step.

If Intelligence couldn't cover part of your request, a widget needs checking, or the widgets can't all stay readable on one screen, the layout opens for review instead of being applied. Nothing is added until you choose **Apply selected changes**.

To resize and rearrange an existing layout, choose **Edit dashboard** → **Arrange** → **Fit to canvas**. It uses the same sizing as generation. If the widgets can't fit at a readable size, they keep it, the dashboard scrolls and a message says how far it runs. **Undo** restores the previous sizes and positions. Resizing the window never rearranges your widgets.

On a dashboard with widgets:

1. Choose **Ask Intelligence** or press **Ctrl+Enter**. The proposal opens beside the dashboard. New widgets are outlined where they will go. Widgets to be replaced show their new size and position, and labels say which widgets will be removed or move. Select a proposed change to inspect it. Edit its settings and choose **Update preview**. Uncheck changes you want to skip.
2. To revise the proposal, describe what to change and choose **Refine proposal**. Intelligence receives the original goal and the selected changes, including your edits. While it works, only the widgets it may replace are animated.
3. Choose **Apply selected changes** or **Cancel**. The dashboard stays unchanged until you apply the proposal, and **Undo** reverses all of it in one step.

You can ask for changes to what a widget shows, where it sits, its size, its scope or its priority, for example "make optical readings prominent", "move alerts right", "restrict only alerts to North site" or "use the available space". Your other widgets keep their positions, graph ranges and filters. When a widget grows or moves, only the widgets in its way move, straight down, and they're labelled. "Use the available space" or "rearrange" lays the whole dashboard out again.

Before you see a proposal, DashyNMS checks it against LibreNMS:

- A change marked **Needs attention** refers to a device, group, location or graph LibreNMS doesn't have, or one it couldn't check. It starts unselected and says why. DashyNMS never keeps such a widget to the whole network instead.
- A note under a change says what DashyNMS corrected, such as a built-in widget used in place of a matching custom one, a widget reused from your Library, or a size changed to fit the screen. A note also tells you if a group has no devices yet, so the widget will start empty.
- **Requests Intelligence couldn't cover** lists anything it couldn't provide, and widgets left out because the dashboard already shows them. Choose it to see the list.

If a refinement fails or you stop it, your proposal and edits stay as they were.

**Pause animation** stops the motion without interrupting the request. It starts paused when your system asks for less motion: **Animation effects** off on Windows, **Reduce motion** on macOS, or animations turned off in GNOME. **Stop request** returns to your draft and keeps your edits. If you change a draft while Intelligence is working, its reply is set aside so it can't overwrite your edits. Refine again to include them.

### One widget at a time

Creating a widget, or choosing **⋯** → **Set up…** on a custom widget, opens the builder beside the dashboard. The other widgets stay visible, keep refreshing and can still be moved, resized or opened.

1. Describe the widget and choose **Ask Intelligence**. The animation runs only where the widget will go. To redesign a custom widget, choose **Describe**, then **Refine widget**. Only that widget is animated.
2. The live preview appears in place at its proposed size. **Refine** takes you to the request box and **Edit** to the widget's settings. The builder stays open while Intelligence refines it, so you can keep typing your next request. The buttons to accept or discard the preview stay at the bottom of the builder.
3. Nothing is saved until you choose **Add widget** or **Apply changes**. **Discard** removes the preview and leaves a redesigned widget as it was. Switching to another dashboard stops the request and discards the preview.

If there isn't room on screen for the new widget, its preview stays in the builder rather than moving other widgets. **Add widget** then places it below them.

The first time you send a request from the builder, it asks you to confirm sharing your request, widget draft, dashboard layout, saved widget definitions and a sample of network data with your provider. The sample can include names, sensor details, alert rules and recent alert activity. Sensor warning counts cover this session only. Choose **Allow and send** once and future requests send directly, or choose **Back** to return to your request without sending anything.

## Build and reuse a custom widget

Choose **Edit dashboard** → **Add widgets** → **Create widget…**. Choose **Build** if Intelligence is on. Otherwise the form opens directly. Choose devices, ports, alerts or sensors, then select a table, count, tiles, bars or honeycomb. Leave the device scope blank to include all devices.

Separate multiple **Device groups** or **Locations** with commas. A device can match any name in a field. If you fill in both fields, it must match both. An exact name containing a comma takes priority. If a location name doesn't exist, DashyNMS also checks for a group with that name.

For a temperature overview, choose **Sensors**, **Honeycomb**, **Reading** and the **Temperature** sensor class. The honeycomb shows problems first and uses your Health thresholds. Cells and text resize to fit the widget without scrolling. Lower **Cells per page** to make readings larger. The summary covers every matching reading. Select a cell to open the device details.

Choose **Update preview**, then **Add widget**. DashyNMS saves custom widgets in **Add widgets** → **Library**, including those you accept from Intelligence. Adding a saved widget creates an independent copy. Use **⋯** → **Set up…** to change it without affecting other dashboards.

## Keep several dashboards

Keep separate layouts for different jobs, such as a wall-screen overview and a working view for one team.

1. Choose the dashboard's name in the page header to open the switcher.
2. Choose **New dashboard**, type a name, and press **Enter**.
3. Choose **Add widgets** on the empty dashboard to start filling it.

Choose any dashboard in the switcher to show it. The one marked **Opens at start** appears when DashyNMS starts. Switching isn't available while you're editing, so choose **Done** or **Cancel** first.

The **⋯** menu beside **Edit dashboard** acts on the dashboard you're looking at:

- **Rename** (**F2**) changes its name in the header.
- **Duplicate** copies it with every widget and opens the copy with its name ready to type, so you can try a variation.
- **Open at start** makes it the dashboard DashyNMS opens with.
- **Move up** and **Move down** change its place in the switcher.
- **Export…** saves it as a `.dashboard` file. The file holds only the layout and widget settings, never your server address or credentials.
- **Delete…** removes it after you confirm. You can't delete your only dashboard. If it's the one that opens at start, the confirmation says which dashboard will open instead.

To use a dashboard someone has shared, open the switcher, choose **Import dashboard…** and pick the `.dashboard` file. A Sensors or Graph widget from another LibreNMS server may need to be set up again, because sensors and devices are identified by that server's own numbers.

## Show a custom map on a dashboard

You can put any saved [custom map](maps-and-health.md#build-or-import-a-custom-map) on a dashboard. It stays live: nodes show their status, links show their traffic, and editing the map on the Custom maps tab updates the dashboard when you save.

**As a widget:** choose **Custom map** under **Maps** in the widget picker, then pick the map in **Set up…**. **Fit the whole map to the tile** keeps the whole map in view as you resize it. If you zoom, fitting stops until you double-click empty space or press **F**. Turn off **Show names and traffic labels** and **Show the traffic legend** to make a small diagram into a compact status tile. Rest the pointer on a node or link for details, double-click to open it, and right-click for its menu or **Edit map**.

**As a whole dashboard:** open the switcher and choose **New dashboard from custom map…**, then pick a map. You can also choose **Add to dashboards** while viewing the map under Maps, Custom. The map fills the dashboard, with **Fit**, zoom and **Edit in Custom maps** in the page header. Map dashboards show a map icon in the switcher, and can be renamed, reordered, set to open at start, exported or deleted like any other. Deleting the dashboard doesn't delete the map.

If a map is deleted, its widget or dashboard says so instead of going blank. Choose another map from **Set up…**, or from the dashboard itself. An exported map dashboard refers to its map by an ID. If you import it on another computer, import the `.map` file there too, or choose another map.

## Keep a sensor in view

1. Open **Health → Sensors** so DashyNMS has loaded the available sensors.
2. Return to the dashboard and add a Sensors widget, or open an existing Sensors widget's **⋯** menu and choose **Set up…**.
3. Choose **Add sensor** and search by device or sensor description.
4. Add the readings you want and choose **Done**.

If a sensor cannot be found, check whether it appears in Health. DashyNMS can only offer readings that LibreNMS supplies.

## Watch PoE budgets

Add **PoE budgets** to see how much of its Power over Ethernet budget each switch is using, fullest first. A stack or a switch with several power supplies has a bar for each, and the count of powered devices shows where the switch reports it. A switch that reports only the power it uses shows its watts without a bar. Switches without PoE readings aren't listed. The widget uses the sensors the dashboard already reads, so it adds no load on LibreNMS. Select a switch to open it. A bar is amber from 80% and red from 90%.

## Watch optics at risk

Add **At-risk optics** to see the network's optical power readings closest to trouble: critical first, then warning, then the healthy readings nearest a limit. Each shows its device, reading and margin, and readings with no data are counted rather than listed. After a failed refresh, the widget keeps the last readings and says when they were taken, and an account that can't read sensors is told so. The widget uses the sensors the dashboard already reads, so it adds no load on LibreNMS. Select a reading to open its transceiver on the device.

## Watch firmware vulnerabilities and coverage

Add **Vulnerabilities** from **Devices** in the widget picker to keep firmware CVE findings and coverage visible on any named dashboard. One configurable widget serves five views from the same scoped advisory snapshot without triggering extra NVD or CISA scans per widget:

- **Severity totals:** distinct CVE counts across **Critical**, **High**, **Medium** and **Low** (plus a **KEV** badge when CISA KEV matches are present). Select any severity tile or the KEV badge to open **Devices → Vulnerabilities** filtered to that bucket.
- **Critical CVEs:** top critical CVEs ranked with KEV and highest CVSS first, labelled by affected device count. Select a row to open that CVE in **Devices → Vulnerabilities**.
- **Newly detected:** CVE matches ordered by when DashyNMS first detected them (not CVE publication date), labelled by affected device count.
- **Affected devices:** devices with known CVE matches, worst first, labelled by CVE count. Select a device to open **Device Details → Vulnerabilities**.
- **Firmware coverage:** assessed versus unsupported OS, missing firmware version and uncertain device counts. Select a coverage gap to inspect those devices in **Devices → Vulnerabilities**.

Switch between the five views using the compact mode buttons at the bottom of the widget; your selection is saved per widget across restarts. When vulnerability checks are turned off, stale or unavailable, the widget states that clearly instead of showing zero vulnerabilities.

## Focus a widget on a site

Keep a widget to some devices, a group or a location with its Spotlight. **Device status**, **Active alerts**, **Alert totals**, **Top interfaces**, **Top errors**, **Top devices**, **Wireless**, **PoE budgets**, **At-risk optics**, **Vulnerabilities**, **Sensors**, **Event log** and **Graylog** each have their own, so you can put two **Device status** widgets side by side to compare two sites.

1. Open the widget's **⋯** menu and choose **Set up…**.
2. Under **Spotlight**, choose **Add**.
3. Select the devices, group or location you want the widget to cover. Add more to cover several.
4. Check the summary of what the widget will show, then choose **Done**.

The widget shows **Spotlight:** and what it covers under its title. Counts, rankings and limits apply within the Spotlight, so **Top 5** is the five busiest ports there. Group members are read again when you refresh the dashboard. If a group has no devices, the widget says so. If LibreNMS can't be reached to work out the Spotlight, the widget keeps what it last showed and says so, rather than showing the whole network.

A **Sensors** widget with a Spotlight also shows every reading of one kind on those devices, such as optical power, as devices come and go. Choose the kind under **From the Spotlight**.

Choose **Show the whole network** in the widget's setup to remove the Spotlight. Graylog widgets need a working [Graylog connection](integrations.md#connect-graylog).

## Keep favourite devices nearby

Pin devices from the [Devices list](devices.md#find-and-pin-a-device), then add a **Pinned devices** widget — or choose **Go to Devices** from its empty state to pin your first device. Recent devices are useful for investigations where you move between several hosts.

Next, [choose which alerts notify you](notifications.md) so your desktop notifications match the work you follow on the dashboard.
