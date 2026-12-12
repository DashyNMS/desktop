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
