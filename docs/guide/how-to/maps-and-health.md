# Use maps and health readings

Maps help you follow connections and locations. Health helps you compare sensors and wireless across the network, Ports every port and port group, and Routing every BGP session, OSPF neighbour and VRF.

## Follow a fault on the network map

1. Open **Maps** and choose the network map.
2. Below 100% zoom, only down, selected and hovered devices are labelled so dense maps stay readable; zoom in to 100% or higher (using the scroll wheel, `+`/`-` keys or the top-right controls) to show all non-overlapping labels.
3. Hover over any node to preview its address, location and status in a floating card, or use the fixed legend at the bottom-left to read device states and link types (solid lines for active links; dashed red lines for links to down devices).
4. Find the device involved in the alert, follow its links to identify neighbouring devices worth checking, and press `Enter` or double-click a node to open it.
5. Switch to **List** in the toolbar to browse, search, sort and open every device on the map with a keyboard or screen reader. On the map canvas, use the arrow keys to move between nodes (`Ctrl` or `Shift` + arrows to pan), `Enter` to open the selected device, `Esc` to clear selection and `0` to fit the whole map in view.

![Network map showing devices and their links](../../screenshots/network-map.png)

While the map is open, a device that changes state fades to its new colour, and one that goes down swells once so you can spot it. Custom maps do the same.

The map depends on the neighbours LibreNMS has discovered. An absent link does not prove that two devices are disconnected. Check their neighbour data and discovery status.

## Use the geographical map

1. Open **Maps** and choose **Geographical**. The map opens with every pin in view. Each pin is a location: the number is its devices, and the ring shows how many are up, down, in maintenance or disabled.
2. Choose a pin, or a location in the **Locations** list, to see its devices. Locations with devices down are listed first. Choose a device to open it, **Show in Devices** to filter the Devices tab to that location, or **All locations** to go back.
3. To find a location, type its name or the name of a device there in **Find location or device**.
4. Scroll or use the **+** and **-** buttons to zoom, and drag to pan. **Fit to pins** brings every pin back into view.

Locations too close together to draw apart share one pin, labelled with how many there are. Double-click it to zoom in, or choose it to see each location's devices. Where names would overlap, some are hidden: rest the pointer on a pin to see its full name.

With the keyboard, press **Tab** to reach the pins, then use the arrow keys, or **Page Up** and **Page Down**, to move between them. **Enter** shows a pin's devices, **Esc** goes back, **+** and **-** zoom, and **0** fits every pin.

If some devices have no pin, the side panel says how many are **without coordinates**. **Show locations to fix** opens **Devices → Locations** filtered to locations with missing or shared coordinates, where you can add them. **Show devices** lists the ones that have no location at all. If a device is in the wrong place, check the coordinates of its location.

Place names are part of the map images, in the language your tile server uses.

In **Settings → Maps**, you can change the map tile server. Leave it blank to use the default OpenStreetMap tiles. Enter an address with `{z}/{x}/{y}` placeholders, or paste a plain tile host such as LibreNMS's `leaflet.tile_url` setting. Your computer needs access to that tile service as well as to LibreNMS. Custom maps with a geographical background use the same tile server.

Use **Settings → Window and start-up → Default map** to choose which map opens when you click Maps. Custom maps, where present, are also available in that choice.

## See what depends on what

Open **Maps** and choose **Dependencies**. The map draws each device below the ones it depends on, starting with the roots, and lays itself out.

![Dependencies map with a switch selected, and the devices it depends on and those behind it highlighted](../../screenshots/dependency-map.png)

1. Choose a device to highlight what it depends on and everything behind it. The card says how many devices that is. Choose **Open details**, or double-click the device, to open it.
2. Choose **Dots** or **Cards**. DashyNMS remembers which.
3. To fold a branch away, choose **Hide what's behind it**. A number under the device says how many are hidden. The buttons on the right fold or unfold everything.
4. Narrow the map to a device group or location. What those devices depend on stays, faded, so nothing is left hanging.

A down device whose parents are all down too is **Unreachable**, with a dashed outline, rather than another fault in red. Dashed amber lines close a loop. Devices with no parent are listed at the side.

With the keyboard, use the arrow keys to move between devices, **Space** to fold, **Enter** to open and **Esc** to clear the selection. **List** shows the same devices as a table. **Manage dependencies** opens **Devices → Dependencies**, where you can change parents.

The map shows the parents set in LibreNMS, not discovered links. To fill in the gaps, see [Say what each device depends on](devices.md#say-what-each-device-depends-on).

## Build or import a custom map

1. Open **Maps** and choose **Custom Maps**.
2. Start a map. With no map open, choose **Create map** for a blank canvas, **Choose group** to lay out a device group's devices for you, or **Import…** to open a LibreNMS `.map` file. The **+** beside **Custom maps** also starts a blank map.
3. A new map isn't saved until you choose **Save**. Until then its title says "not saved yet", and **Cancel** discards it without leaving anything behind.
4. To change a saved map, choose **Edit**. Add nodes and links, then arrange the layout. Name the map, then set its canvas, node, link and legend options under **Canvas**, **Nodes**, **Links** and **Legend**.
5. Choose **Save** to keep your changes. Custom maps are saved locally on your computer.

#### Shape a link

Select a link to change it in the panel on the right.

- **Bend it:** choose **Add bend**, then drag the round handle on the map. Drag one of the smaller handles between bends to pull out another. Double-click a bend to remove it, or use the **X** beside its position in the panel.
- **Right angles:** under **Route**, choose **Right angles** to run the link across and down instead of straight between its points.
- **Arrows:** **Arrows** follows the map's own setting unless you choose inwards, outwards or none for this link.
- **Put it back:** **Reset route** makes the link straight again. **Recentre** puts the midpoint back halfway. Where several links join the same two nodes, it sets them side by side.
- **Ends:** change **From** and **To** to move the link to other nodes, or swap them with the button beside them. The link keeps its port and still shows the same traffic.
- **Port:** the list offers ports from the devices at both ends. To use a port on another device, choose that device under **List ports from**.

Traffic colours and labels follow the bends.

A map with bends, right angles or a link's own arrows needs DashyNMS 2.1 or later. Earlier versions don't open it, so they can't lose those settings. Other maps still open in earlier versions.

#### Change several nodes at once

Hold **Ctrl** (or **Cmd** on macOS) and click nodes to select several, or press **Ctrl+A** with the map focused to select them all. Drag one to move them together. The panel changes the style, size, font and colours of all of them, and says **Mixed** where they differ. **Delete** removes them with their links.

#### Set how new nodes and links look

In the map's settings, choose **Edit node defaults** under **Nodes** or **Edit link defaults** under **Links**. Nodes and links already on the map don't change. The arrow beside a colour puts it back to its default.

#### Choose icons and legend colours

Set a node's **Style** to **Icon** to choose a router, switch, firewall, server, cloud, radio tower, satellite dish, battery and more. Icons look the same on Windows, macOS and Linux. **Image (circular)** crops your own picture to a circle.

To colour links in steps instead of a gradient, open **Legend** in the map's settings and turn on **Use my own colour steps**. Set the colour for **Unknown**, **Down** and each percentage, and choose **Add step** for more.

#### Edit with the keyboard

While editing, you can use the keyboard:

- **V**, **N** and **L** choose **Select**, **Add node** and **Add link**, and **Ctrl+S** saves.
- With the map focused, **Tab** and **Shift+Tab** move between nodes, then links. Past the last link, Tab moves on to the rest of the page.
- Arrow keys move the selected nodes, or the selected link's midpoint or bend. **Shift** with an arrow key moves them one pixel.
- **Page Up** and **Page Down** pick a bend on the selected link, and **Ctrl+A** selects every node.
- **Enter** places a node in the middle of the map with **Add node**, or links to the selected node with **Add link**.
- **Delete** removes the selected bend, link or nodes, and **Esc** returns to **Select**.

### Read a custom map

A node linked to a device shows that device's state: green for up, red for down, blue for maintenance, amber for a device that rebooted in the last day, and grey for disabled, ignored or unknown. A node linked to another map shows the worst state on that map, including any maps it links to in turn, and a device in a maintenance window doesn't count as down. The colour isn't the only cue: a down node has a cross on its corner, maintenance shows pause bars, a recent reboot shows **!**, and a grey node has a dashed outline.

Nodes that aren't linked keep the colours you gave them. To keep a linked node in its own colours, set its **Colours** to **Own colours**. To do that for every node on a map, open the map's settings and set **Nodes** to **Own colours**. **Label position** on a link puts its label level, or along the line above, on or below it.

While viewing a map:

- Rest the pointer on a node to see its name and state, or on a link to see its port, speed and traffic in and out.
- Select a link with a port to show it in the details panel, and double-click it to open the port.
- Right-click a node to open its device, ports or graphs, copy its name, or open the map it links to. Right-click a link to open its port, or empty space to fit, zoom or edit the map. With a node selected, the **Menu** key or **Shift+F10** opens its menu.
- **+** and **-** zoom, **F** or **0** fits the whole map, and **1** shows it at actual size. Double-click empty space to fit the map.
- **Hide names** replaces device names with "Node 1", "Node 2" and so on, and hides link labels, so you can share a screenshot. Traffic figures stay.

To show a map on a dashboard, choose **Add to dashboards**. See [Show a custom map on a dashboard](dashboard.md#show-a-custom-map-on-a-dashboard).

## Check readings across the network

1. Open **Health**, which starts on **Sensors**. Each category opens filtered to **Critical** and **Warning** sensors first, sorted by severity, so faults appear at the top without scrolling past healthy readings.
2. Choose the sensor category you need: **dBm**, **Signal**, **Temperature**, **Fan speed** or **State**.
3. Choose **All** to view every sensor in that category, or toggle individual status chips (**Critical**, **Warning**, **OK**, **No data**). Shift-click a status chip to show only that status, or search by device or sensor description.
4. Compare each **Value** against its **Healthy range** column (sensors classified as **No data** display `–` instead of a raw sentinel value; hover to inspect the raw reading or threshold bounds).
5. Open a device to compare a concerning reading with its history.

In **dBm**, readings within each status are ordered by **Margin**, the distance to the nearest warning limit (or the critical one when there's no warning limit), so the optics closest to trouble come first. A reading past its limit shows how far past. A note at the bottom says how many readings have no limits of their own and are judged by your thresholds in Settings. Right-click a reading and choose **Open transceiver** to see its module on the device.

![Health readings across devices](../../screenshots/health.png)

### Sensor state definitions

State sensors show names and colours for numeric states using independently updated definitions. They are on by default and come from the official repository, checked at most once a day.

In **Settings → Sensor definitions**, you can turn them off (applying that removes downloaded definitions), switch to a custom public GitHub repository you trust, or choose **Update definitions** to check straight away. Your choice stays with this installation after signing out.

## Find a busy or failing port

Open **Ports** to see every port on every device in one table. Ports with errors come first, then ports that are down, then the busiest.

![Ports across the network, with the graphs of the one selected underneath](../../screenshots/ports.png)

1. Choose **Up**, **Down**, **Errors** or **Other** to list only those ports. **Other** covers ports that are disabled, not monitored or in an unknown state.
2. Search by device, port, description or neighbour, or choose **Filters** to narrow the table to a device group or location.
3. Choose a column heading to sort by it. **Used** is the busier direction as a share of the port's speed, and **Errors** adds both directions together. Rest the pointer on a figure to see more. **Columns** shows or hides columns, including **Speed**, which starts hidden.
4. Select a port to see its traffic, packets and errors underneath. The pencil beside its name [changes its description](devices.md#change-a-ports-description) in LibreNMS.
5. Choose a port or device name to open it. Double-clicking a row opens the port too.
6. Choose a name under **Connected to** to see that neighbour on the [Neighbours](devices.md#follow-the-connection-to-another-device) page.

**Connected to** is what LibreNMS sees on the port over LLDP or CDP. **+2** means there are two more, which the pointer lists. **Was** means LibreNMS no longer sees it there, and an empty cell that it has seen nothing.

**Device down** means LibreNMS can't reach the device, so its ports show **–** for traffic, use and errors. **Speed** is the last one LibreNMS read. **Export** saves or copies the ports shown as CSV.

The figures are from LibreNMS's last poll. The page refreshes itself while it's open.

## Group ports together

Open **Ports → Port groups** to see the port groups in LibreNMS, such as every uplink or every WAN circuit. Each row gives the group's ports, how many are down, and the traffic and errors they add up to.

![Port groups, with the combined traffic and ports of the one selected underneath](../../screenshots/port-groups.png)

1. Select a group to see its combined traffic and its ports underneath. Ports with errors come first, then ports that are down, then the busiest.
2. Choose a time range, or drag across the graph to zoom in.
3. Choose a port or device name to open it.

To make a group, choose **New group** and give it a name. Then choose **Add ports…** on its row, search by device, port or description, tick the ports and choose **Add**. To take a port out, choose the **X** on its row. A port can be in more than one group.

LibreNMS lets other apps create port groups and change their ports, but not rename or delete a group. Select the group and choose **Rename or delete in LibreNMS** to do that in your browser.

Ports that are down aren't counted in a group's traffic. Rest the pointer on a figure to see how many were. **–** means LibreNMS has no reading, or didn't say which ports are in the group. You see only the ports your account is allowed to see, so a group can look empty when it isn't.

LibreNMS draws the graph. Depending on its version, it shows the group's total in and out, or each port stacked on the next.

If your API token isn't allowed to make a change, its button is turned off once LibreNMS has refused it, and says why.

## Check routing across the network

Open **Routing** to see the BGP sessions, OSPF neighbours and VRFs on every device. Each has its own page, and only the ones LibreNMS has found on your network are listed. One your API token isn't allowed to read is listed too, and its page says so. If there are none to list, **Routing** isn't in the sidebar.

![BGP sessions across the network, with the details of the one selected beside the table](../../screenshots/bgp.png)

1. Choose **BGP**, **OSPF** or **VRFs**. BGP and OSPF list what needs attention first.
2. Choose a state such as **Down**, **Reset recently** or **Not full** to list only those, search, or choose **Filters** to narrow the table to a device group or location.
3. Select a row to see its details, such as a session's last error or the interfaces in a VRF.
4. Choose a device name, or double-click a row, to open that device.

To see what belongs together, switch from **Flat list** to **Group by AS** on **BGP**, **Group by neighbour** on **OSPF** or **Group by VRF** on **VRFs**. There is a card for each AS, neighbouring router or VRF, with how many devices it's on. **BGP** and **OSPF** cards also give their worst state, and those that need attention come first; VRFs are in order of name. Choose a card to open it, then a row in it to see its details. The states, search and **Filters** still apply.

![BGP sessions grouped by AS, with two groups open](../../screenshots/bgp-grouped.png)

Each page starts as a flat list when you open DashyNMS.

**Reset recently** means a BGP session came up within the last hour. **Shut down** means someone turned the session off on purpose, so it isn't counted as down.

**OSPF** lists OSPFv3 as well. A neighbour that stays at **Two way** is healthy: it's how two routers that aren't the designated or backup router normally settle on a shared segment.

**Device down** means LibreNMS can't reach the device, so its details are the last ones LibreNMS read.

DashyNMS checks which kinds of routing the network has when you connect, and about every 10 minutes after that.

## Check wireless across the network

Open **Health → Wireless** to see every wireless controller, access point and radio link that LibreNMS has readings for, with its APs, clients and signal. Devices that are down come first, then any with a reading outside its limits.

![Wireless devices across the network, with everything one access point reports beside the table](../../screenshots/wireless.png)

1. Choose **Down** or **Outside limits** to list only those devices, search by device or location, or choose **Filters**.
2. Select a device to see all its readings, their limits and the last 24 hours. The limits are the ones set in LibreNMS.
3. Choose the graph to open it full size, or **Open wireless details** to see the device's own Wireless page.

**Signal** is the weakest signal the device reports: its RSSI if it has one, otherwise its RSRP, then its received power. A device that is down shows its last readings.

The totals at the top add up what each device reports. If a controller and its access points are both in LibreNMS, their clients count twice.

## Understand warning and critical colours

Open **Settings → Health thresholds** to review the bands for each sensor type. By default, a sensor's own limits from LibreNMS take precedence for the bounds it defines. App thresholds fill in bounds the sensor leaves unset.

Enable **Always use these app thresholds, ignoring each sensor's own configured limits** only if you want the app's bands to decide every reading's colour. Apply your changes and check a known sensor to confirm the result.

Intelligence judges sensors with the same thresholds and the same choice. A saved change applies from the next question. Anything still being looked up with the old thresholds is discarded rather than mixed into the answer. If a band can't be used because its values are out of order, Intelligence names the section to correct rather than guessing.

These colours help you scan Health. Changing them does not edit LibreNMS alert rules. Use limits suited to the equipment; a fan's normal speed or an optical receiver's acceptable power depends on the hardware.

To keep a reading visible, [add it to your dashboard](dashboard.md#keep-a-sensor-in-view).
