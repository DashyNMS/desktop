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

## Find overdue and slow devices

Open **Server → Poller Performance** for every device LibreNMS polls, with when it was last polled and how long that took. Overdue devices come first, then the slowest.

![Poller Performance with overdue devices first](../../screenshots/poller-performance.png)

- **Overdue** means LibreNMS should have polled the device by now.
- **Never polled** devices have been added but not polled once. LibreNMS leaves them out of its own list of unpolled devices.
- Choose a chip to show only those devices, or search by device or poller group. Select a device's name to open it.
- **Export** copies or saves the devices shown as CSV.

Disabled and ignored devices aren't listed. A device that takes far longer than others like it is worth a look: it may be slow to answer, or have a lot of ports.

Both pages refresh themselves while they're open, at the **Refresh interval** in **Settings → Polling**.
