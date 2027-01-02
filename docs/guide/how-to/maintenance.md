# Schedule maintenance and rediscover devices

These actions change your LibreNMS server. Your account needs permission for the action, and other users of the server can see the result.

## Schedule a maintenance window

1. Open **Devices** and select the device you will work on.
2. Right-click and choose **Maintenance…**.
3. Choose **Now**, or **At a scheduled time** for work later.
4. Check the start date, time and duration in the dialog. Scheduled times use a 24-hour clock, such as `17:30`.
5. Add a title or notes for your team, and choose **Alert behaviour**: skip alerts (the default, so rules are not evaluated during the window), mute alerts (rules still run, without notifications), or run alerts normally.
6. Tick **Acknowledge existing alerts** if you also want the alerts already open on the device acknowledged.
7. Choose **Schedule** and check the result before starting work. Once active, the device shows as in maintenance on the **Devices** list.

For several devices, select them together first. The menu shows how many devices the maintenance action covers. Check that count and your selection before submitting.

### Acknowledge the alerts already open

Maintenance doesn't change alerts that are already open. **Acknowledge existing alerts** acknowledges them when you schedule the window. Each gets a note saying the maintenance did it, with the window's title, length, alert behaviour and notes. It's off unless you tick it, and only available for maintenance that starts now. If you select several devices and leave the title blank, their windows share the title shown in the box.

The alerts stay acknowledged until they clear, or until you remove the acknowledgement in **Alerts**.

### Cover a whole group or location

One window can cover everything in a device group or at a location:

1. Open **Devices → Groups** or **Devices → Locations**.
2. Open **More actions** (**…**) on its row and choose **Schedule maintenance…**.
3. Check how many devices it covers. That's the number LibreNMS reports now. Devices that join the group or move to the location during the window are covered too, and ones that leave no longer are.
4. Set the start, duration, alert behaviour and **Acknowledge existing alerts** as you would for a device, then choose **Schedule**.

To cover the devices of a poller group whose pollers are all off, see [Quiet a group whose pollers are off](polling.md#quiet-a-group-whose-pollers-are-off).

Locations need LibreNMS 25.10 or later. The action is off for a group or location with no devices, and if LibreNMS has refused your API token permission. Hover over it to see which.

Maintenance changes how LibreNMS handles the selected devices during the window. Confirm the window covers the expected work, including recovery checks. Your local [quiet hours](notifications.md#set-quiet-hours) are a separate setting and do not put devices into maintenance.

You cannot cancel a scheduled window through DashyNMS. To end one early, use LibreNMS's web interface.

## Ask LibreNMS to rediscover a device

Use rediscovery after changes that affect the device information LibreNMS discovers, such as added interfaces.

1. Open the device and choose **Rediscover** in its header.
2. A banner under the header shows that rediscovery was requested, on every section, while LibreNMS works through its queue.
3. When LibreNMS reports a newer discovery, the banner says so. Choose **Refresh details** to show what it found, or ✕ to dismiss the banner.

You can also right-click a device in **Devices** and choose **Rediscover**. With several devices selected, the action is **Rediscover all**. DashyNMS then confirms the request, without a banner to follow it. A successful request means LibreNMS accepted it; it does not mean that discovery has already finished.

If information stays out of date, check discovery and polling on the LibreNMS server. Increasing the app's refresh frequency does not make LibreNMS collect new samples sooner.

## Check the network after the work

Open the affected devices, compare their status and ports, and review [alerts](alerts.md) and [logs](logs.md). An acknowledgement is a record of who is handling an alert; it is not evidence that maintenance succeeded.
