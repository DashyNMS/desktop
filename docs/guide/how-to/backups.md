# Check and compare configuration backups

**Backups** shows whether every device's configuration is backed up, what changed lately, and how one device's configuration differs from another's.

It reads the backups Unimus keeps, so [connect Unimus](integrations.md#connect-unimus) first. Backups then appears under **Devices** in the sidebar.

## Find devices without a good backup

Open **Devices → Backups**. Devices that need attention come first.

![Backups: every device with its last backup, those that failed or are overdue first, and one device's details beside the list](../../screenshots/backups.png)

- **Failed:** the last backup job didn't work. The date is the last one that did.
- **Overdue:** the last backup is more than 7 days old. Change the number of days under **Settings → Unimus**.
- **No backup:** Unimus has the device but has never backed it up.
- **Several matches:** more than one device in Unimus has this device's address or name. DashyNMS doesn't guess which is right.
- **Not found:** no device in Unimus has this device's address or name.

**Last backup** is when the configuration was last fetched, and **Config changed** is when it was last different. Choose a number at the top to list only those devices, search, or use **Filters** for a device group or location. **Export** saves the rows showing as a CSV file.

The page reads the backups again every 15 minutes while it's open. Choose **Refresh now** to do it sooner.

## Back up devices now

- For one device, select it and choose **Back up now**.
- For several, tick them and choose **Back up now…**. You're told how many will start and asked first.

DashyNMS then says how many backups were started and how many were refused. If any may have started, the page refreshes a minute later. A backup is usually refused because one is already running for that device.

## See what changed

**Recent changes** lists the configurations that changed in the last 7 days, newest first. Choose **See what changed** to compare the new configuration with the one before it.

For the last change to any device, however old, select it under **Devices** and choose **See what changed**. **Backup history** opens every version in Device Details.

## Compare devices

Compare two switches that should be set up the same, or check several against one you know is right.

1. Tick up to 20 devices and choose **Compare**. The first of them becomes the **Reference**, and **Change reference…** picks another. You can also select one device, choose **Compare with…** and add others.
2. Choose a device on the left to see how it differs from the reference. Lines marked **−** are only in the reference, and lines marked **+** are only in the other device.
3. Use the arrows to move between changes.

![Comparing three devices with a reference: how many changes each has on the left, and the lines that differ on the right](../../screenshots/backup-compare.png)

- Each side shows its device and the date of its configuration. Choose the date to compare an older version instead.
- **Only changed lines** hides long runs that are the same. Choose one to show it, or untick the box to see everything.
- **Export…** saves the comparison as a `.diff` file, and **Copy** copies the lines on screen.

Some devices are backed up as a binary file rather than text. DashyNMS says so, as there are no lines to compare.

Configurations often contain passwords and keys, so take care where you save or paste them. DashyNMS doesn't keep a copy, and never writes configuration text to its log.
