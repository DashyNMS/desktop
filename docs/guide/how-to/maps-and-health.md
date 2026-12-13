# Use maps and health readings

Maps help you follow connections and locations. Health helps you compare sensor readings across the network.

## Follow a fault on the network map

1. Open **Maps** and choose the network map.
2. Below 100% zoom, only down, selected and hovered devices are labelled so dense maps stay readable; zoom in to 100% or higher (using the scroll wheel, `+`/`-` keys or the top-right controls) to show all non-overlapping labels.
3. Hover over any node to preview its address, location and status in a floating card, or use the fixed legend at the bottom-left to read device states and link types (solid lines for active links; dashed red lines for links to down devices).
4. Find the device involved in the alert, follow its links to identify neighbouring devices worth checking, and press `Enter` or double-click a node to open it.
5. Switch to **List** in the toolbar to browse, search, sort and open every device on the map with a keyboard or screen reader. On the map canvas, use the arrow keys to move between nodes (`Ctrl` or `Shift` + arrows to pan), `Enter` to open the selected device, `Esc` to clear selection and `0` to fit the whole map in view.

![Network map showing devices and their links](../../screenshots/network-map.png)

The map depends on the neighbours LibreNMS has discovered. An absent link does not prove that two devices are disconnected. Check their neighbour data and discovery status.

## Use the geographical map

Choose the geographical map from Maps to see devices by location. If a device is missing or misplaced, check the location and coordinates recorded in LibreNMS.

In **Settings → Maps**, you can change the map tile server. Leave it blank to use the default OpenStreetMap tiles. Enter an address with `{z}/{x}/{y}` placeholders, or paste a plain tile host such as LibreNMS's `leaflet.tile_url` setting. Your computer needs access to that tile service as well as to LibreNMS. Custom maps with a geographical background use the same tile server.

Use **Settings → Window and start-up → Default map** to choose which map opens when you click Maps. Custom maps, where present, are also available in that choice.

## Build or import a custom map

1. Open **Maps** and choose **Custom Maps**.
2. Start a map. With no map open, choose **Create map** for a blank canvas, **Choose group** to lay out a device group's devices for you, or **Import…** to open a LibreNMS `.map` file. The **+** beside **Custom maps** also starts a blank map.
3. A new map isn't saved until you choose **Save**. Until then its title says "not saved yet", and **Cancel** discards it without leaving anything behind.
4. To change a saved map, choose **Edit**. Add nodes and links, then arrange the layout. Name the map, then set its canvas, link and legend options under **Canvas**, **Links** and **Legend**.
5. Choose **Save** to keep your changes. Custom maps are saved locally on your computer.

While editing, you can use the keyboard:

- **V**, **N** and **L** choose **Select**, **Add node** and **Add link**, and **Ctrl+S** saves.
- With the map focused, **Tab** and **Shift+Tab** move between nodes. Past the last node, Tab moves on to the rest of the page.
- Arrow keys move the selected node, and **Shift** with an arrow key moves it one pixel.
- **Enter** places a node in the middle of the map with **Add node**, or links to the selected node with **Add link**.
- **Delete** removes the selection, and **Esc** returns to **Select**.

## Check readings across the network

1. Open **Health**. Each category opens filtered to **Critical** and **Warning** sensors first, sorted by severity, so faults appear at the top without scrolling past healthy readings.
2. Choose the sensor category you need: **dBm**, **Signal**, **Temperature**, **Fan speed** or **State**.
3. Choose **All** to view every sensor in that category, or toggle individual status chips (**Critical**, **Warning**, **OK**, **No data**). Shift-click a status chip to show only that status, or search by device or sensor description.
4. Compare each **Value** against its **Healthy range** column (sensors classified as **No data** display `–` instead of a raw sentinel value; hover to inspect the raw reading or threshold bounds).
5. Open a device to compare a concerning reading with its history.

![Health readings across devices](../../screenshots/health.png)

### Sensor state definitions

State sensors show names and colours for numeric states using independently updated definitions. They are on by default and come from the official repository, checked at most once a day.

In **Settings → Sensor definitions**, you can turn them off (applying that removes downloaded definitions), switch to a custom public GitHub repository you trust, or choose **Update definitions** to check straight away. Your choice stays with this installation after signing out.

## Understand warning and critical colours

Open **Settings → Health thresholds** to review the bands for each sensor type. By default, a sensor's own limits from LibreNMS take precedence for the bounds it defines. App thresholds fill in bounds the sensor leaves unset.

Enable **Always use these app thresholds, ignoring each sensor's own configured limits** only if you want the app's bands to decide every reading's colour. Apply your changes and check a known sensor to confirm the result.

Intelligence judges sensors with the same thresholds and the same choice. A saved change applies from the next question. Anything still being looked up with the old thresholds is discarded rather than mixed into the answer. If a band can't be used because its values are out of order, Intelligence names the section to correct rather than guessing.

These colours help you scan Health. Changing them does not edit LibreNMS alert rules. Use limits suited to the equipment; a fan's normal speed or an optical receiver's acceptable power depends on the hardware.

To keep a reading visible, [add it to your dashboard](dashboard.md#keep-a-sensor-in-view).
