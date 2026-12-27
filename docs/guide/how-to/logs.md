# Search and export logs

Use logs to compare what happened before and after a fault. Start with a device if you know where the problem is, or with Logs for a network-wide search.

![Network event log with filters](../../screenshots/logs.png)

## Find events around an incident

1. Open **Logs** and choose **Event log** or **Alert log** from its sidebar menu.
2. Set the available filters and search for the device, message, rule or detail; active filters appear as removable chips with a count and **Clear all**.
3. Switch between **Live** and **Paused** (and choose an interval beside it) when you want the log to refresh automatically while keeping your filters and selection.
4. Choose **Load older** in the footer bar if the period you need is not visible. The network log views support up to 1,000 entries.
5. In **Alert log**, expand a row's **Detail** chevron to inspect the full raw fault fields (including OIDs and indexes) inline, or hover a middle-truncated device name to see its full name.
6. Double-click an entry to open that device's log in Device Details and compare its status and graphs.

For one device, open its **Event log** or **Alerts** section in Device Details. These keep the investigation focused on that device.

**Alerts** in Device Details lists what's active now, each with **Acknowledge**, above the device's alert history. Each history entry says in one line what the alert was about. Choose **Details** to see the values LibreNMS recorded, and use the **All**, **Alerted**, **Acknowledged** and **Recovered** chips to show one state. **Alerted** entries record when an alert fired; it may have recovered since.

Search filters the entries the view has loaded. If you cannot find an older event, widen the available filters or load more history before concluding that it is absent.

## Search Graylog messages

1. [Connect Graylog](integrations.md#connect-graylog) if you have not set it up.
2. Choose **Graylog** under **Logs**, or open a device's **Graylog** view.
3. Adjust the time range, severity, stream and search controls in the toolbar. On the fleet **Graylog** view, switch between **Live** and **Paused** (and choose an update interval beside it) to refresh the newest messages automatically.
4. Page through results with **Newer** and **Older** in the footer bar (up to 1,000 pages deep). Pick a bounded time range when you want a total message count; **All time** hides the total.
5. If nothing matches, the message names the filters in use. Choose **Clear filters** to remove them all, including the severity level a device's Graylog view starts with.
6. Check the device match if messages appear in the network view but not under the device.

Graylog uses its own server, credentials and stored messages. A working LibreNMS connection does not establish a Graylog connection.

## Copy or save the entries

In the network **Event log** or **Alert log**, in **Graylog**, or in a device's **Event log** or **Alert history**, open the export menu (the share icon) and choose **Copy as CSV** or **Save as CSV…**.

- Graylog exports the current page of messages.
- Event logs and alert logs export the loaded entries.
- The current search, filters and row sort order apply to these exports.

An export is not a full archive of the server's logs. Check that the entries and period you need are loaded before sharing the file.

## Put useful logs on your dashboard

Add an Event log or Graylog widget and [set its Spotlight](dashboard.md#focus-a-widget-on-a-site) to a device, group or location. This is useful for a site you are watching during maintenance.
