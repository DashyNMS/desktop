# Build your dashboard

Make the dashboard the first place you check during a shift. Start with open alerts and device status, then add the graphs and sensors you use most.

![Dashboard with monitoring widgets](../../screenshots/dashboard.png)

## Add and arrange widgets

On your first run, the Welcome card offers **Use the starter dashboard** for a ready-made layout, or **Choose widgets…** to pick your own.

1. Open **Dashboard** and choose **Edit dashboard** in the page header. The header also shows when the dashboard last updated and how often it refreshes.
2. Choose **Add widgets** to open the right-hand widget drawer beside your layout. Filter by search or category chips, select one or more widget cards, and choose **Add N widgets**.
3. Configure the widget where it asks for a device, graph or time range.
4. Drag a widget's title bar to move it, or drag its bottom-right corner to resize it. With a widget selected, use the arrow keys to move it and **Shift+Arrow** keys to resize it.
5. Choose **Done** to finish editing.

Use **Undo** while editing to reverse a change, or **Cancel** to abandon the editing session. **Tidy up** closes gaps in the layout. Each widget's **⋯** menu lets you choose **Set up…**, **Rename** (**F2**), **Size**, **Duplicate** (**Ctrl+D**) or **Remove** (**Delete**), whether or not edit mode is on.

A useful first layout pairs **Alert totals** and **Device status** near the top with **Active alerts** and a traffic graph underneath. Leave room for the event log so you can compare an alert with recent changes.

## Describe a dashboard or widget

**Edit dashboard** → **Ask…** always works on the dashboard you have open. Describe what you need to spot, or ask what the layout misses. To start fresh, choose **New dashboard** from the dashboard switcher, name it and choose **Describe a dashboard…** or **Add widgets**. Ask and Describe appear only when Intelligence is enabled and you have accepted its data sharing notice.

For one widget, choose **Add widgets** → **Create widget…**. Switch between **Describe** and **Build** without losing your prompt or edits.

On an empty dashboard, choose **Generate dashboard**. Intelligence can combine built-in widgets, saved widgets and custom views. For example, it can pair the fleet's **Active alerts** with a temperature honeycomb for one group. Blue hexagons fill the empty dashboard while Intelligence works. When the layout is ready, each widget's frame and title appear where it will stay, then the animation fades into the real widgets, which load one by one. DashyNMS arranges the widgets for your window immediately. Choose **Undo** to remove the whole layout in one step.

To resize and rearrange an existing layout, choose **Edit dashboard** → **Fit to canvas**. If the widgets cannot fit at their minimum size, the dashboard scrolls. **Undo** restores the previous sizes and positions.

On a dashboard with widgets:

1. Choose **Ask Intelligence** or press **Ctrl+Enter**. The proposal opens beside the dashboard. New widgets are outlined where they will go. Widgets to be replaced show their new size and position, and labels say which widgets will be removed or move. Select a proposed change to inspect it. Edit its settings and choose **Update preview**. Uncheck changes you want to skip.
2. To revise the proposal, describe what to change and choose **Refine proposal**. Intelligence receives the original goal and the selected changes, including your edits. While it works, only the widgets it may replace are animated.
3. Choose **Apply selected changes** or **Cancel**. The dashboard stays unchanged until you apply the proposal.

**Pause animation** stops the motion without interrupting the request. On Windows it starts paused when **Animation effects** are off. **Stop request** returns to your draft and keeps your edits. If you change a draft while Intelligence is working, its reply is set aside so it can't overwrite your edits. Refine again to include them.

### One widget at a time

Creating a widget, or choosing **⋯** → **Set up…** on a custom widget, opens the builder beside the dashboard. The other widgets stay visible, keep refreshing and can still be moved, resized or opened.

1. Describe the widget and choose **Ask Intelligence**. The animation runs only where the widget will go. To redesign a custom widget, choose **Describe**, then **Refine widget**. Only that widget is animated.
2. The live preview appears in place at its proposed size. **Refine** takes you to the request box and **Edit** to the widget's settings. The builder stays open while Intelligence refines it, so you can keep typing your next request. The buttons to accept or discard the preview stay at the bottom of the builder.
3. Nothing is saved until you choose **Add widget** or **Apply changes**. **Discard** removes the preview and leaves a redesigned widget as it was. Switching to another dashboard stops the request and discards the preview.

If there isn't room on screen for the new widget, its preview stays in the builder rather than moving other widgets. **Add widget** then places it below them.

The first time you send a request after opening the builder, choose **Allow and send** to share your request, widget draft, dashboard layout, saved widget definitions and a sample of network data with your provider. The sample can include names, sensor details, alert rules and recent alert activity. Sensor warning counts cover this session only. Cancel to keep editing without sending anything.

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

## Keep a sensor in view

1. Open **Health** so DashyNMS has loaded the available sensors.
2. Return to the dashboard and add a Sensors widget, or open an existing Sensors widget's **⋯** menu and choose **Set up…**.
3. Choose **Add sensor** and search by device or sensor description.
4. Add the readings you want and choose **Done**.

If a sensor cannot be found, check whether it appears in Health. DashyNMS can only offer readings that LibreNMS supplies.

## Focus a log widget on a site

1. Add an Event log or Graylog widget, or open an existing one's **⋯** menu and choose **Set up…**.
2. Under **Spotlight**, choose **Add**.
3. Select the devices, group or location you want the card to cover.
4. Check the summary of what the card will show, then choose **Done**.

Choose **Show the whole network** in the widget's setup to remove that focus. Graylog widgets need a working [Graylog connection](integrations.md#connect-graylog).

## Keep favourite devices nearby

Pin devices from the [Devices list](devices.md#find-and-pin-a-device), then add a **Pinned devices** widget — or choose **Go to Devices** from its empty state to pin your first device. Recent devices are useful for investigations where you move between several hosts.

Next, [choose which alerts notify you](notifications.md) so your desktop notifications match the work you follow on the dashboard.
