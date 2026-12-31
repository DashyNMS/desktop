# Connect Graylog and Unimus

DashyNMS connects directly to these services. You need to reach them from your computer and provide credentials for each service, even if LibreNMS already uses them.

## Connect Graylog

1. Open **Settings → Graylog** and enable **Enable Graylog integration**.
2. Enter the API server address and port, for example `https://graylog.example.net`.
3. Choose the Graylog version. If your search API uses a different path, choose **Other** and enter its **Base URI**.
4. Enter the username and password. For a Graylog access token, enter the token as the username and the word `token` as the password.
5. Choose **Test connection**. The result appears beside the button: **Connected** with the number of streams, or **Not connected** with what to fix. It clears when you change the details it tested.
6. Choose **Save**, then open Graylog under **Logs**.

You can copy the connection details from LibreNMS's **Settings → External → Graylog**, but credentials still need entering in DashyNMS.

### Match messages to devices

The **Query field** is the message field matched against device addresses. LibreNMS's default is `source`. Enable **Match any address** if messages identify devices by addresses beyond the hostname and primary address.

If network-wide searches work but a device has no messages, compare the message's source field with the device's addresses. Check spelling and domain names before changing the query field.

Set **Display time zone**, for example `Europe/London`, if you want Graylog's UTC timestamps shown in that zone. The device Graylog defaults for level and row count can also be changed on the device view itself.

## Connect Unimus

1. Open **Settings → Unimus** and enable **Enable Unimus integration**.
2. Enter the **Unimus URL** and **API token**. Generate a token in Unimus under **User management → API tokens**.
3. If LibreNMS uses a `mydomain` discovery setting, enter it in **LibreNMS discovery domain (optional)** to help match devices.
4. Choose **Test connection** and check that **Connected** appears beside the button.
5. Choose **Save**, then open a device's **Unimus** section in Device Details to view its configuration backups, compare two revisions, or trigger a backup on demand.

**Backups** also appears under **Devices**, with every device's last backup in one list. See [Check and compare configuration backups](backups.md).

**Backup overdue after** sets how many days old a device's last backup can be before that page marks it. It starts at 7. If Unimus backs up your devices less often, raise it to match.

If the connection test succeeds but a device has no backup, check that Unimus has a backup for that device and that its identity matches the LibreNMS entry. Devices Unimus doesn't have, or has more than once, are listed under **Unmatched** in **Devices → Backups**.

## Keep or replace stored credentials

When a Unimus token or Graylog password is stored, its settings page shows a banner with a **Saved** tag instead of an empty box.

- To change it, choose **Replace**, enter the new one and choose **Save**. **Keep existing** goes back to the stored one.
- To remove it from this computer, choose **Clear** and confirm.

**Test connection** uses the stored credential unless you have entered a new one.

For an internally issued certificate, use the untrusted-certificate option only after checking the certificate shown by the connection test.

See [where your data is kept](../reference/your-data.md) for local credential storage, and [troubleshooting](../reference/troubleshooting.md) if a connection fails.
