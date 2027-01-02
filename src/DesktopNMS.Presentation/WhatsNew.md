# 27.1.0

## New
- **See what changed.** New alerts, acknowledgements, device status and dashboard counts now animate briefly when LibreNMS updates them. {bell}
- **What vulnerability checks cover.** See which operating systems and products are checked, and when a result may be incomplete. {shield}
- **Polling health.** The new Server section shows pollers that have gone silent and devices overdue a poll. {clock}
- **Device dependencies.** Set what each device depends on, get suggestions, and see it all on a map. {map}
- **Ports and wireless.** The new Ports section lists every port and what it's connected to. Health lists every wireless device. {ports}
- **Port groups.** See what a group of ports, such as every uplink, carries in total, and choose what's in it. {ports}
- **Routing.** See every BGP session, OSPF neighbour and VRF in one place, with problems first, or grouped by AS, router or VRF. {routing}
- **Configuration backups.** With Unimus connected, see which devices lack a recent backup and compare their configurations. {copy}
- **Dynamic device groups.** Create and edit groups that LibreNMS fills by rule. {device}
- **Maintenance for a group or location.** Schedule one window for every device in it, and acknowledge the alerts already open. {clock}
- **Poller groups.** See which groups have lost their pollers, and put their devices into maintenance while they're off. {clock}

## Improved
- **Adding and editing devices.** Mistakes are marked under the field, and you can choose how ports are matched and stronger SNMPv3. {device}
- **Tidier sidebar.** Neighbours is now under Ports, and Alerts is straight after Dashboard. {grid}
- **Settings.** Saved Unimus and Graylog credentials now show as saved, and Sign out is under Server. {settings}
- **macOS menu bar.** The DashyNMS menu now has About, Settings and Check for Updates. {desktop}
- **.NET 11.** DashyNMS runs on Microsoft's latest .NET. There's nothing for you to install. {package}
