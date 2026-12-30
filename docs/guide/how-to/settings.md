# Change your connection and desktop settings

Open Settings from the gear button, or on macOS from **DashyNMS → Settings…** (**Cmd+,**), **About DashyNMS**, or **Check for Updates…** in the menu bar. Use the search box (`Ctrl+F`, or **Cmd+F** on macOS) at the top of the sidebar to jump straight to any settings page. Changes are tracked in the footer bar (**1 unsaved change**); choose **Save** to apply and store them, or **Revert** to discard them. Press **F1** for help with the section you have open.

## Change the server address or token

1. Open **Settings → Server**.
2. Enter the server address. Keep any path prefix your LibreNMS installation requires.
3. To change your API token, choose **Replace** beside the saved token banner and paste the new token.
4. Choose **Save**. DashyNMS checks the connection before saving the change.

For a new sign-in, follow [Getting started](../getting-started.md). **Sign out**, at the bottom of **Settings → Server**, removes local settings and saved credentials, so it is not the first step for a temporary connection problem.

## Add a backup address

Enter **Backup address** under **Settings → Server**. It must be another route to the same LibreNMS server, rather than a separate network or installation.

DashyNMS uses the backup after the main address fails twice in a row, and stays on it until you switch back. While on the backup address, an amber swap icon appears in the title bar; open its menu and choose **Switch back to the server address** to return to the main address. Check that your computer can reach both routes and that HTTPS certificates are valid for your setup.

## Change refresh timing

Open **Settings → Polling** and adjust **Refresh interval** or **Request timeout**. The refresh interval also applies to Devices and Health after you have opened those tabs.

A shorter interval asks LibreNMS for data more often. It does not make LibreNMS poll equipment faster. If readings are stale on both the website and the app, [check that polling is keeping up](polling.md).

## Choose your appearance and opening tab

- In **Settings → Theme**, choose **Dark**, **Light** or **Match the system**, pick an accent swatch or custom hex colour (primary button fills darken automatically so white text stays WCAG AA readable, with a live contrast readout), and toggle **Show device logos**.
- In **Settings → Window and start-up**, choose **Tab to show at startup**, **Default log** and **Default map**.
- In **Settings → Devices**, choose whether a device's Ports view shows a table or cards, how many recently viewed devices to remember, whether pinning is enabled, and how Network Search formats MAC addresses. See [ports as a table or cards](devices.md#see-ports-as-a-table-or-cards).
- On supported systems, choose whether to start at sign-in and whether closing the window leaves DashyNMS running in the tray.

See [platform differences](../reference/platform-differences.md) for the behaviour on your operating system.

### Turn animations off

DashyNMS briefly animates what changes: new and cleared alerts, acknowledgements, devices going up or down, and dashboard counts. It follows your system's own setting for less motion:

- **Windows:** turn off **Settings → Accessibility → Visual effects → Animation effects**.
- **macOS:** turn on **System Settings → Accessibility → Motion → Reduce motion**.
- **Linux (GNOME):** turn on **Settings → Accessibility → Seeing → Reduce Animation**. Reopen DashyNMS for it to take effect.

Changes then appear at once. A new alert, or a device whose status changed, keeps a still tint for a few seconds so you can still spot it.

## Choose an update channel

1. Open **Settings → Updates**.
2. Under **Update preferences**, choose an **Update channel**. DashyNMS checks it straight away.
3. Choose whether to leave **Download updates automatically** on. With it off, DashyNMS still checks and notifies you, and you can download and install an update when you choose.
4. Choose **Save** to keep your choices.

| Channel | What you're offered |
| --- | --- |
| **Stable** | Finished releases. The default, and best for most people. |
| **Nightly** | A build each night there are changes, as well as releases. Newer features, and sometimes new problems. |
| **Edge** | A build of every change, as well as releases. For testing: it may not work, and the page says so while Edge is chosen. Choose Stable for everyday use. |

Your settings stay as they are when you switch. Moving from Nightly or Edge to Stable doesn't go back a version: you keep the build you have until a newer release. To go back sooner, install the release over it from the [releases page](https://github.com/DashyNMS/desktop/releases).

## Sign in DashyNMS Mobile

1. Open **Settings → Server**.
2. Choose **Show QR code** under **Sign in DashyNMS Mobile**.
3. Scan the code with your phone's camera and confirm on the phone.
4. Choose **Hide now** when finished. The code also hides after a minute or when you leave the page.

The code contains your API token. Keep it out of screenshots and shared screens. The phone shares this computer's token, so revoking that token signs out both. Enter a separate token on the phone if you need to revoke its access independently.

## App information, server details and diagnostics

- **Settings → Vulnerability definitions** manages the declarative feed that maps LibreNMS operating systems and firmware version formats to NVD CPE products. Refreshing definitions downloads static public files only and sends zero device data. You can keep automatic refreshes on, choose a custom HTTPS GitHub repository, or layer a local JSON override file on top of the bundled or remote feed; see [Configure vulnerability definitions and custom local mappings](devices.md#configure-vulnerability-definitions-and-custom-local-mappings) for the JSON format and setup steps. Choose **Browse definitions** to [see what's covered](devices.md#see-what-vulnerability-checks-cover).
- **Settings → About** shows component versions, **View what's new**, release notes and open-source licences. In **What's new**, choose **Show more** to read a long change in full.
- **Settings → Server information** shows read-only version details reported by your connected LibreNMS server.
- **Settings → Diagnostics** lets you open the log folder, start a pre-filled bug report, and turn **Send crash reports** and **Share usage and performance metrics** on or off. Both sharing options are off by default and exclude network data; see the [privacy notice](../../../PRIVACY.md).
