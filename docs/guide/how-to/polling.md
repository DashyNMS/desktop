# Check that polling is keeping up

When LibreNMS stops polling a device, its graphs stop and its status goes stale without an alert. The **Server** pages show whether LibreNMS's pollers are running, and which devices they're missing.

You need LibreNMS 26.4 or later. The pages use two separate permissions in LibreNMS, viewing pollers and viewing all devices, so one can work without the other.

## See whether your pollers are reporting

1. Open **Server → Poller Status**. Pollers that have gone silent are listed first.
2. Select a poller to see its details on the right.

![Poller Status with one poller not reporting](../../screenshots/poller-status.png)

A poller is **Not reporting** when nothing has been heard from it for a fifth longer than its polling interval, so six minutes for the usual five. Check that its server is on and that the LibreNMS service is running there.

- **Groups** are the poller groups it polls for.
- **Devices** is how many it polled in its last run, and **Pending** is how many were still waiting when it reported.
- **Load** is how much of its workers' time polling used. Near 100% there's little room for more devices. Over 100%, polling doesn't finish in time and devices are polled late.
- **Primary**, beside a poller's name in its details, marks the one that hands out the cluster's maintenance work.

If LibreNMS polls from cron rather than with its dispatcher service, it doesn't report groups, pending devices or load. Those show an en dash (–), and the details say how long the last run took.

When a poller's groups have overdue devices, **Show its overdue devices** lists them in Poller Performance.

### See them by poller group

Choose **Group by poller group** to see which sites are affected. Each group shows how many of its pollers are reporting and how many devices are overdue, and groups with problems come first. **All pollers off** means nothing is polling that group. DashyNMS remembers which view you chose.

![Poller Status grouped, with every poller in one group off](../../screenshots/poller-status-grouped.png)

Select a group's heading to open or close it. Open, it lists the group's pollers and overdue devices. A poller that serves several groups is listed under each.

## Quiet a group whose pollers are off

When a site loses power or its connection, every device its pollers look after can raise an alert. You can put them all into maintenance from the group's card. DashyNMS never does this by itself.

1. Open **Server → Poller Status** and choose **Group by poller group**.
2. On a group marked **All pollers off**, choose **Put into maintenance…**. The button isn't there while any of its pollers is still reporting.
3. Check how many devices and alerts are affected, then set the duration and alert behaviour.
4. Leave **Acknowledge existing alerts** ticked to acknowledge the group's open alerts, and new ones until the window ends. Each gets a note naming the maintenance.
5. Choose **Schedule**.

The card then shows when the window ends and how many devices are covered. If some devices couldn't be put into maintenance, it names them. Choose **Try again** for those.

- **Keep DashyNMS open:** New alerts are only acknowledged while DashyNMS is running. It catches up when you open it again.
- **When the window ends:** DashyNMS removes its acknowledgements, so alerts that are still open become active again. If it isn't opened within a day of the end, they stay acknowledged until they clear or you remove them.
- **If the pollers come back early:** The devices stay in maintenance until the window ends. Only LibreNMS's web interface can end it sooner.
- **Stop acknowledging:** This leaves new alerts active. Alerts already acknowledged stay that way until the window ends, and so does the maintenance.
- **Devices added later:** Each device gets its own window, so one that joins the group afterwards isn't covered.

## Find overdue and slow devices

Open **Server → Poller Performance** for every device LibreNMS polls, with when it was last polled and how long that took. Overdue devices come first, then the slowest.

![Poller Performance with overdue devices first](../../screenshots/poller-performance.png)

- **Overdue** means LibreNMS should have polled the device by now.
- **Never polled** devices have been added but not polled once. LibreNMS leaves them out of its own list of unpolled devices.
- Choose a chip to show only those devices, or search by device or poller group. Select a device's name to open it.
- **Export** copies or saves the devices shown as CSV.

Disabled and ignored devices aren't listed. A device that takes far longer than others like it is worth a look: it may be slow to answer, or have a lot of ports.

Both pages refresh themselves while they're open, at the **Refresh interval** in **Settings → Polling**.
