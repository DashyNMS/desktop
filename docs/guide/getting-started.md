# Getting started

## What you need

- A computer running one of these:
  - Windows 10 (version 1809 or later) or Windows 11, on a 64-bit Intel or AMD processor.
  - macOS 15 Sequoia or later, on an Apple silicon or Intel Mac.
  - Linux with a desktop, on a 64-bit Intel, AMD or ARM processor.

  An Intel or AMD processor needs to support x86-64-v2. Nearly all of them since about 2013 do.
- A LibreNMS server that your computer can reach, with its API turned on.
- An account on that server that's allowed to use the API.

## Install DashyNMS

Follow the guide for your system:

- [Windows](installation/install-windows.md)
- [macOS](installation/install-macos.md)
- [Linux](installation/install-linux.md)

## Sign in

1. Open DashyNMS.
2. Type your LibreNMS server's address, for example `https://librenms.example.net`.
3. Choose **Sign in with LibreNMS**.
4. Sign in on your server's own sign-in page, the same way you do in your browser.

DashyNMS then creates an API token for itself, so you don't have to. This needs LibreNMS 26.4 or later and an `https` address.

### Using an API token instead

If your server is older, or **Sign in with LibreNMS** doesn't work for you, paste an API token:

1. In LibreNMS, open the settings menu and go to **API → API Tokens**, or choose **Open the API Tokens page** in DashyNMS.
2. Create a token and copy it.
3. In DashyNMS, choose **Use an API token instead**, paste the token and choose **Connect**.

Keep **Remember this token** ticked if you want DashyNMS to save it encrypted for your user account. If your server uses a self-signed certificate, tick **Allow an untrusted or self-signed certificate**. DashyNMS shows you the certificate and asks before trusting it.

If you can't create tokens, ask your LibreNMS administrator. It takes them a couple of minutes.

### Try the demo

Not ready to connect to a real server? Choose **Try the demo** on the sign-in window. DashyNMS restarts against a built-in example network in its own temporary folder, so none of your real settings or sign-ins are touched, and nothing is sent to any external server. To return to the sign-in window, open **Settings → Server** and choose **Leave the demo**.

## What happens next

DashyNMS opens on your dashboard. Use the sidebar on the left to move between pages. When the DashyNMS window is at least 1280 pixels wide, the sidebar starts expanded with page labels and active sub-pages visible; choose **Collapse** at the top to fold it to icons (your choice is remembered), where sub-pages open on hover or with the **Right** arrow key. The status bar at the bottom shows when the current page was last updated and carries the **Refresh now** button (or press **F5**):

- **Dashboard** shows your chosen widgets, or a welcome card with a starter layout on your first run.
- **Alerts** lists everything that's open right now, with **Rules** and **Templates** under it. A notification appears when an alert fires or clears.
- **Devices** lists every device on your network, with **Groups** and **Locations** under it. Open a device to see its ports, sensors, graphs and event log.
- **Ports** lists every port on the network, with **Port groups**, and **Neighbours**, what those ports are connected to, under it.
- **Routing** has the network's BGP sessions, OSPF neighbours and VRFs. It appears once LibreNMS has found some, or if your API token isn't allowed to read them.
- **Health** has sensor readings and wireless across the network, and **Maps** has network, geographical, dependency and custom maps.
- **Logs** brings the event log, the alert log and Graylog together.
- **Intelligence** (the sparkle icon) answers questions about your network using read-only tools.
- **Network Search** (the compass icon, or **Ctrl+Shift+F** / **Cmd+Shift+F**) finds where an IP address, subnet, MAC address or device is connected.
- **Help** (the question mark) is this guide, inside the app. Press **F1** on any page for help with it.
- **Server** shows whether LibreNMS's own pollers are keeping up, and which devices are overdue a poll.
- **Settings** (the gear icon) is where you choose which alerts notify you, the theme, and whether DashyNMS starts when you sign in to your computer.

On Windows and macOS, closing the window leaves DashyNMS running in the notification area or the menu bar, so it can still tell you about new alerts. To quit completely, use the icon there and choose **Exit**, or **Quit DashyNMS** on a Mac. On Linux, closing the window quits DashyNMS. [Differences between Windows, macOS and Linux](reference/platform-differences.md) explains why.

## Sign your phone in too

If you use DashyNMS Mobile, open **Settings → Server**, choose **Show** under **Sign in DashyNMS Mobile**, and scan the code with your phone's camera. Your phone asks before it signs in.

The phone uses the same API token as this computer. If you'd like to be able to cancel them separately, create a second token for the phone instead.

## Try your first everyday tasks

1. [Investigate an alert](how-to/alerts.md) and leave an acknowledgement note.
2. [Pin a device](how-to/devices.md#find-and-pin-a-device) you check often.
3. [Build your dashboard](how-to/dashboard.md) with its graphs or sensors.
4. [Choose your notifications](how-to/notifications.md) before leaving the app running.

If something does not work, start with [Troubleshooting](reference/troubleshooting.md).
