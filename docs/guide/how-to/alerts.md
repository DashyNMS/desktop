# Investigate and acknowledge alerts

Use Alerts to work out what needs attention and leave a note for the next person. Acknowledging an alert records that you are handling it. It does not repair the device or change the rule's condition.

![Alerts with severity, device, state and age](../../screenshots/alerts.png)

## Find the alert you need

1. Open **Alerts**.
2. Search by host, rule, note or alert ID.
3. Use the **Critical** and **Warning** filter chips to change which severities appear. Shift-click a severity to show only that one.
4. Toggle **Acknowledged** if you are following up work already claimed.
5. Switch between **Flat list** and **Group by rule** when many devices trigger the same rule. Each rule group shows its count and lets you expand its alerts, **Filter** the flat list to that rule, or acknowledge every active alert for that rule together.
6. Select an alert to read its details.

Choose **Filters** to narrow the list by device group. It opens under the button, so you can still see the list, and shows the number of alerts in each group. Tick the groups you want, then choose **Apply** (or **Reset** to show every group again). Press Esc or click elsewhere to close it without changing anything. The **Filters** button shows a count badge while a group filter is active. Clear search and filters if an expected alert is missing. Counts and lists only cover devices your LibreNMS account can see, so an empty list on a restricted account does not guarantee the whole network is clear.

When the list refreshes, a new alert slides open with a brief tint in its severity's colour, and a cleared one closes up. If you've scrolled down, the rows you're reading stay where they are, so scroll up to see what's new. To stop the movement, see [Turn animations off](settings.md#turn-animations-off).

## Work out why it fired

1. Select the alert and read the rule and matched values in its details.
2. If matched values are missing, enable **Settings → Alert display → Show what triggered the selected alert** and apply the change.
3. Use **All values** if you need columns beyond those tested by the rule.
4. Choose **Open device** to compare ports, sensors, graphs and logs.
5. Choose **Open procedure** if the rule supplies a procedure link.

An alert can contain several faults, such as a rule firing on several sensors or cores of one device. Expand the row with its chevron to inspect each fault before taking action. You can acknowledge or return a single fault to active when the rule notifies per entity. If LibreNMS cannot act on one fault without changing the whole group, DashyNMS refuses that individual action and explains why.

## Acknowledge with a note

1. Select the alert.
2. Enter a note in the detail pane, such as `Investigating uplink errors; next check at 14:30`.
3. Choose **Acknowledge** (or press **Ctrl+A**).
4. Check the resulting state or action message before moving on.

The alert changes to **Acknowledged** once LibreNMS has accepted it. If the **Acknowledged** filter is off, you see the new state for a moment before the alert leaves the list.

When an alert is already acknowledged, **Return to active** becomes the primary action in the detail pane. An **Undo** action appears for supported acknowledgement changes. If the controls are unavailable, check your LibreNMS account's permissions.

For several alerts, tick their row checkboxes (or use the header checkbox, Ctrl-click or Shift-click) to open the bulk bar at the top of the list, then choose **Acknowledge** or **Add note…**. In **Group by rule** view, you can also tick a rule group or use its **Acknowledge** button directly. Review any bulk-action confirmation so you do not claim unrelated work. Press **F5** to refresh the list or **Ctrl+L** to clear active filters.

## Export a handover list

1. Apply the search and filters for the alerts you want to share.
2. Open **Export**.
3. Choose **Copy as CSV** or **Save as CSV…**.

Check the exported file before sending it; device names and notes may identify your network. To change desktop popups without changing shared alerting, use [notification settings](notifications.md).
