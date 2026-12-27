# Choose which alerts notify you

Notification settings control what this computer tells you. Alerts you leave out still appear in the app and still count. To change when LibreNMS raises an alert for everyone, [edit the alert rule](alert-rules.md) instead.

## Set up your notification selection

1. Open **Settings → Notifications**.
2. Turn on **Show notifications**.
3. Under **Which alerts**, choose the mode that matches what you want. Read its description to check whether the list includes rules or excludes them.
4. If that mode uses a list, choose a rule and select **Add rule**. A rule added here applies to every device.
5. Choose whether critical and warning alerts should notify you, and set their persistence options.
6. Choose **Apply & Save**.

For a choice limited to one device, right-click that device's alert on the Alerts page and use its notification options. You can also right-click a rule on the Rules page to add or remove it for every device. Review the resulting list in Settings. If you choose to notify only for listed rules and leave the list empty, nothing will notify you.

## Set quiet hours

1. In **Settings → Notifications**, enable **Suppress notifications overnight**.
2. Set the starting and ending hours.
3. Decide whether to enable **Still notify for critical alerts during quiet hours**.
4. Apply and save your changes.

Quiet hours suppress desktop notifications. They do not stop monitoring or remove alerts from LibreNMS.

## Avoid a burst when you start work

Enable **Stay quiet about alerts that were already open at start-up** to avoid notifications for the existing backlog when the app first polls. Review the Alerts page at the start of your shift so you still see that backlog.

## Hide details on lock screens

Under **Settings → Notifications → Other events**, turn on **Hide device and sensitive details in notifications** if you do not want device hostnames, alert rule names or CVE identifiers shown on lock screens or shared displays. DashyNMS still notifies you with the severity and opens the matching alert or advisory when you click the notification.

## Notify for newly matched firmware advisories

Advisory notifications are off by default and work alongside the opt-in firmware vulnerability checks under **Devices → Vulnerabilities**.

1. Open **Settings → Notifications**.
2. Turn on **Show notifications**.
3. Under **Firmware advisories**, turn on **Notify once for newly matched advisories**.
4. Choose a **Minimum severity** (for example **High & Critical** or **Critical only**).
5. Optionally enable **Only notify for CISA Known Exploited Vulnerabilities (KEV)**.
6. Choose **Save**.

Enabling vulnerability checks for the first time and repeated refreshes with no new findings stay quiet. Each newly matched CVE alerts once (matches discovered during quiet hours are skipped, just like alert notifications), and clicking the notification opens the affected finding in **Devices → Vulnerabilities** for the active account and server. Advisory notifications follow your quiet hours, lock-screen privacy setting and operating-system notification permissions.

## Keep monitoring while the window is closed

On Windows and macOS, check **Settings → Window and start-up** for the close-to-tray and start-up choices. DashyNMS must remain running to notify you. On Linux, closing the window quits the app.

If popups still do not appear, follow the [notification troubleshooting steps](../reference/troubleshooting.md#notifications-do-not-appear). Operating-system notification permissions and Do Not Disturb settings can also suppress them.
