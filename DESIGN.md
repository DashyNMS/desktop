---
name: DashyNMS Desktop
description: A calm, dense LibreNMS desktop client where only faults and the next action carry colour.
colors:
  # Accent, both themes (defaults; the user can change it)
  accent: "#3B82F6"
  accent-fill: "#2563EB"
  accent-fill-hover: "#1D4ED8"
  accent-fill-pressed: "#1E40AF"
  accent-foreground: "#FFFFFF"
  system-accent-light-1: "#5895F8"
  system-accent-light-2: "#76A8F9"
  system-accent-light-3: "#93BBFB"
  system-accent-dark-1: "#326ED1"
  system-accent-dark-2: "#295BAC"
  system-accent-dark-3: "#214787"
  # Dark theme (default)
  background: "#11141A"
  surface: "#171B23"
  surface-alt: "#1E2430"
  surface-hover: "#262E3C"
  border: "#2C3442"
  text-primary: "#E6EAF0"
  text-secondary: "#98A2B3"
  link: "#6CA8FF"
  scrollbar-thumb: "#333C4C"
  scrollbar-thumb-hover: "#4A5568"
  logo-tile: "#DDE2E9"
  ok-text: "#5FD078"
  warning-text: "#F2C14E"
  critical-text: "#FF8A87"
  maintenance-text: "#8CBCFF"
  dialog-scrim: "#05070A99"
  # Light theme
  light-background: "#F5F6F8"
  light-surface: "#FFFFFF"
  light-surface-alt: "#EEF1F5"
  light-surface-hover: "#E3E7ED"
  light-border: "#D8DDE5"
  light-text-primary: "#1A1F29"
  light-text-secondary: "#6B7280"
  light-link: "#1D4ED8"
  light-scrollbar-thumb: "#C7CCD4"
  light-scrollbar-thumb-hover: "#AAB1BC"
  light-logo-tile: "#FFFFFF"
  light-ok-text: "#14532D"
  light-warning-text: "#78350F"
  light-critical-text: "#7F1D1D"
  light-maintenance-text: "#1E3A8A"
  light-dialog-scrim: "#0B101873"
  # Severity, both themes
  critical: "#DA3633"
  warning: "#DB9A04"
  ok: "#2EA043"
  maintenance: "#4C9AFF"
  critical-soft: "#DA363329"
  warning-soft: "#DB9A0429"
  ok-soft: "#2EA04329"
  maintenance-soft: "#4C9AFF29"
  danger-border: "#DA363380"
  on-severity-dark: "#11141A"
typography:
  page-title:
    fontFamily: "Sora"
    fontSize: "20px"
    fontWeight: 700
  heading:
    fontFamily: "Sora"
    fontSize: "16px"
    fontWeight: 700
  table-cell:
    fontFamily: "IBM Plex Sans"
    fontSize: "15px"
    fontWeight: 400
  body:
    fontFamily: "IBM Plex Sans"
    fontSize: "13px"
    fontWeight: 400
  label:
    fontFamily: "IBM Plex Sans"
    fontSize: "12px"
    fontWeight: 600
  subtle:
    fontFamily: "IBM Plex Sans"
    fontSize: "12px"
    fontWeight: 400
  mono:
    fontFamily: "IBM Plex Mono"
    fontSize: "12px"
    fontWeight: 400
rounded:
  segment: "4px"
  control: "5px"
  card: "6px"
  panel: "8px"
  dialog: "10px"
  tag: "11px"
  chip: "12px"
  filter-chip: "14px"
spacing:
  xxs: "2px"
  xs: "4px"
  sm: "6px"
  md: "8px"
  lg: "12px"
  xl: "14px"
  page: "20px"
  dialog: "24px"
components:
  button:
    backgroundColor: "{colors.surface-alt}"
    textColor: "{colors.text-primary}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "7px 14px"
  button-hover:
    backgroundColor: "{colors.surface-hover}"
  button-primary:
    backgroundColor: "{colors.accent-fill}"
    textColor: "{colors.accent-foreground}"
    rounded: "{rounded.control}"
    padding: "7px 14px"
  button-primary-hover:
    backgroundColor: "{colors.accent-fill-hover}"
  button-primary-pressed:
    backgroundColor: "{colors.accent-fill-pressed}"
  button-destructive:
    backgroundColor: "{colors.critical}"
    textColor: "{colors.accent-foreground}"
    rounded: "{rounded.control}"
    padding: "7px 14px"
  button-icon:
    textColor: "{colors.text-secondary}"
    rounded: "{rounded.card}"
    size: "36px"
  input:
    backgroundColor: "{colors.surface-alt}"
    textColor: "{colors.text-primary}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "6px 8px"
  status-filter:
    backgroundColor: "{colors.surface-alt}"
    textColor: "{colors.text-primary}"
    rounded: "{rounded.filter-chip}"
    padding: "0 10px"
    height: "28px"
  state-tag-up:
    backgroundColor: "{colors.ok-soft}"
    textColor: "{colors.ok-text}"
    typography: "{typography.label}"
    rounded: "{rounded.tag}"
    padding: "0 8px"
    height: "22px"
  state-tag-down:
    backgroundColor: "{colors.critical-soft}"
    textColor: "{colors.critical-text}"
    typography: "{typography.label}"
    rounded: "{rounded.tag}"
    padding: "0 8px"
    height: "22px"
  card:
    backgroundColor: "{colors.surface-alt}"
    rounded: "{rounded.card}"
    padding: "12px 14px"
  dashboard-widget:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.panel}"
  nav-item:
    textColor: "{colors.text-secondary}"
    typography: "{typography.body}"
    rounded: "{rounded.panel}"
    height: "40px"
  dialog-small:
    backgroundColor: "{colors.background}"
    width: "420px"
  dialog-medium:
    backgroundColor: "{colors.background}"
    width: "560px"
  dialog-large:
    backgroundColor: "{colors.background}"
    width: "760px"
  dialog-extra-large:
    backgroundColor: "{colors.background}"
    width: "1080px"
---

# Design System: DashyNMS Desktop

This describes the design as it shipped in 2.1.0. The tokens come from `src/DesktopNMS.Avalonia/Themes/Palette.axaml` and the shared styles from `src/DesktopNMS.Avalonia/Themes/Styles.axaml`. When this file and those disagree, the XAML is right and this file needs updating.

Colours here use CSS order (`#RRGGBBAA`). XAML puts alpha first, so `critical-soft` is `#29DA3633` there. Names without a prefix are the dark theme; the light theme's have `light-` in front. In XAML both share one key, such as `SurfaceAltBrush`.

## Overview

**Creative North Star: "The Night Shift Console"**

DashyNMS is what an engineer looks at when something might be wrong. The room is quiet, the panel is dark, and most of what is on it is fine. Near-black navy surfaces and grey text keep the healthy network in the background, so a red tag or an amber dot is the first thing the eye finds.

It is dense because its users scan long lists for a living. Tables, tags and two-line rows do most of the work, and every page is laid out the same way so nobody has to look for the search box during an incident. Depth comes from small steps in surface tone and one-pixel borders, not from shadow or decoration.

The light theme is the same console with the lights on: same layout, same roles, same severity colours.

**Key Characteristics:**

- Four tonal surfaces separated by one-pixel borders.
- One accent, chosen by the user, for action, selection and focus.
- Four status colours that only ever mean status.
- 13 px interface text, with monospaced figures for addresses, times and readings.
- The same header, toolbar and table order on list pages.

## Colors

Cool navy greys do almost all the work; blue says "you can act here" and the status colours say "look here".

### Primary

- **Signal Blue** (`accent`): focus rings, selected icons, checked-chip borders, progress bars and chart lines. It is not a background for text.
- **Deep Signal Blue** (`accent-fill`): the fill behind white text on primary buttons, selected segments, count pills and the selected settings page. `accent-fill-hover` and `accent-fill-pressed` are its darker states.
- **Accent tint** (`AccentSubtleBrush`, the accent at 16% opacity): selected rows, the selected navigation item, active filter chips and the bulk-action bar.
- **Link Blue** (`link`, `light-link`): text links, selected sub-pages and other accent-coloured text.

The user can pick another accent in **Settings → Theme**. `ThemeSetup.cs` then derives the fill, its states and the link colour, so white on a fill and links on any surface always reach 4.5:1. It also recalculates the `system-accent` steps, which only Avalonia's own controls use.

### Neutral

- **Console Black** (`background`): the window and page background, and the table body.
- **Panel Navy** (`surface`): title bar, navigation, status bar, table headers, dashboard widgets, menus and dialog headers.
- **Raised Navy** (`surface-alt`): buttons, inputs, chips, settings cards and tooltips.
- **Lifted Navy** (`surface-hover`): hover on almost anything clickable.
- **Seam** (`border`): dividers, control outlines and table lines.
- **Readout White** (`text-primary`): names, values and anything being read.
- **Quiet Grey** (`text-secondary`): labels, metadata, placeholders and icons at rest.
- **Logo tile** (`logo-tile`): the light tile behind device logos, many of which are drawn in black.

### Status

- **Fault Red** (`critical`), **Caution Amber** (`warning`), **Healthy Green** (`ok`) and **Maintenance Blue** (`maintenance`): dots, bars, rings and filled count pills.
- The `-soft` versions are tag and notice backgrounds, and the `-text` versions are the text on them. The `-text` colours change with the theme; the others do not.
- `on-severity-dark` is the ink on amber, green and blue fills, where white does not reach 4.5:1. White is correct on `critical`.

### Named Rules

**The Fill Is Not the Accent Rule.** White text goes on `accent-fill` (5.17:1), never on `accent` (3.68:1).

**The Status Means Status Rule.** Red, amber, green and maintenance blue report network state or the outcome of an action. They are never decoration or branding.

**The Two Signals Rule.** Status never relies on colour alone. Pair the dot or tag with a word, an icon or a count.

**The Tag Text Rule.** Status words use the `-text` colours. The plain status colours are for shapes, and most fall below 4.5:1 as text in the light theme.

## Typography

**Display Font:** Sora Bold
**Body Font:** IBM Plex Sans, Regular and SemiBold
**Mono Font:** IBM Plex Mono Regular

**Character:** Plex is an engineer's typeface: plain, open and clear at small sizes. Sora appears only in headings and on the large counts in dashboard widgets.

These are the only weights the app ships. Asking for another, such as Plex Mono SemiBold, gives a synthesised one.

### Hierarchy

- **Page title** (Sora 700, 20 px): one per page, in the page header.
- **Heading** (Sora 700, 16 px): dialog titles and settings page titles.
- **Table cell** (Plex Sans 400, 15 px): the default for table cells, inherited from Avalonia's Fluent theme. Many views set their own size, usually 12 to 14 px.
- **Body** (Plex Sans 400, 13 px): the window default. Buttons, inputs, menus and navigation.
- **Label** (Plex Sans 600, 12 px): field labels, section labels, table headers and tags.
- **Subtle** (Plex Sans 400, 12 px, `text-secondary`): subtitles, hints and metadata.
- **Mono** (Plex Mono 400, usually 12 px): IP and MAC addresses, times, durations and readings that line up in a column.

Larger sizes belong to single figures, such as a widget's count at 24 px.

### Named Rules

**The Twelve Pixel Rule.** New text is never smaller than 12 px. Icons may be. Some shipped text is still below the floor; see [Shipped, with gaps](#shipped-with-gaps).

**The Sora Is a Sign Rule.** Sora names a page, dialog or section, including headings in Help, or shows a headline count. Everything else is Plex. The one small use is the app name in the title bar, at 13 px.

## Layout

The shell has a 40 px title bar, a navigation rail on the left, the page, and a status bar at the bottom. The rail is 208 px wide with labels or 57 px with icons only. It starts expanded when the window is at least 1280 px wide, and the user's choice is remembered. The window opens at 1280 × 800 and can shrink to 900 × 480.

A list page reads from top to bottom:

1. **Header:** page title with a one-line summary of totals underneath, and the page's actions on the right with the primary one first. Padding is 20 px at the sides, 14 px above and 10 px below.
2. **Toolbar:** status filter chips on the left; search, **Filters** (with a count of active filters) and other tools on the right.
3. **Table:** fixed column widths, with one or two flexible columns to take up the slack. Headers and times are never clipped at 1280 px.
4. **Detail pane**, where there is one: 280 px wide on Devices and 340 px on Alerts, at the right. When nothing is selected it says what to choose.

The status bar carries the page's summary, when data was updated, and **Refresh now**.

Settings content stops at 760 px wide, so controls stay near their labels on large monitors.

Spacing is tight and even. Use 6 or 8 px between related controls, 12 or 14 px between groups, 20 px for page edges and 24 px inside dialogs.

## Elevation & Depth

Depth is tonal. A panel is one step lighter than what it sits on and has a one-pixel border. Shadows are kept for things that float over content.

### Shadow Vocabulary

- **Loading card** (`0 2 14 0 #40000000`): the busy card over a page.
- **Floating card** (`0 4 14 0 #38000000`): legends and controls over a map.
- **Toast** (`0 4 18 0 #73000000`): the message that confirms an action, with undo where there is one.
- **Dialog** (`0 8 24 0 #66000000`): confirmation and maintenance dialogs without system window chrome.

These are XAML values: offsets, blur, spread, then colour with alpha first.

### Named Rules

**The Flat Until It Floats Rule.** If something does not overlap other content, it has no shadow.

**The Scrim Rule.** A modal dialog dims the window that owns it with `dialog-scrim`.

## Shapes

Corners are gently rounded, and the radius grows with the size of the thing: 4 px for segments, 5 px for buttons and inputs, 6 px for cards and icon buttons, 8 px for widgets, menus and navigation items, and 10 px for dialogs. Chips and tags are full pills, with the radius set to half their height. The cards in the device window are larger and softer, at 12 px.

Borders are one pixel. Keyboard focus is an accent ring, 1 to 1.5 px wide, on navigation, status bar, map and compact segment buttons, and on some rows and cards. Other buttons and chips use the Fluent theme's own focus outline.

Icons are Fluent System Icons, usually 14 to 18 px, in the colour of the text beside them.

## Components

### Buttons

Compact and quiet, with one obvious choice.

- **Default:** Raised Navy with a one-pixel border, 5 px corners and 14 × 7 px padding.
- **Primary** (`Classes="primary"`): Deep Signal Blue with white SemiBold text. One per page header or dialog footer.
- **Destructive** (`destructive`): Fault Red with white text, for the button that carries out a deletion. It stays grey until the action is allowed.
- **Danger** (`danger`): a red outline, for the button that opens a destructive confirmation.
- **Icon** (`icon`, `glyph`, `mapControl`): no frame, 36, 28 or 32 px square. Each needs `AutomationProperties.Name`, and a button in a row names the row: "Pin core-sw-01".
- **Link** (`link`): Link Blue, underlined on hover.
- **Hover** moves to Lifted Navy. **Disabled** is 40% opacity.

### Chips and Segments

- **Status filter** (`statusFilter`): a 28 px pill with a dot, a SemiBold count and a word. When on, it has an accent border and the accent tint.
- **Segmented control** (`navTab`, `segmentedOption`): one choice from a few. The selected segment is filled with Deep Signal Blue.
- **Filter in force** (`filterChip`): an accent-outlined pill with its own remove button.

### State Tags

`stateTag` with `up`, `down`, `warn` or `maintenance`: a 22 px pill with a soft tint and SemiBold 12 px text, with an icon or dot in many views. Add `plain` when a tag with no state sits on a raised card.

### Cards and Notices

- **Settings card** (`card`): Raised Navy, 6 px corners, no border.
- **Dashboard widget:** Panel Navy, one-pixel border, 8 px corners, with a header strip and a menu.
- **Notice** (`errorNotice`, `warnNotice`, `okNotice`): a soft tint with a one-pixel border in the status colour.
- **Device stat tile:** a card with a 3 px coloured left edge, used only for the figures at the top of a device's overview.

### Inputs

Raised Navy, one-pixel border, 5 px corners, at least 30 px high. The border takes the accent on focus. Labels sit above in SemiBold 12 px. Search boxes have a magnifier inside and a placeholder that says what can be searched.

An input with a problem has a Fault Red border, and underneath an icon and a short line saying how to put it right. It appears when the field is left, not while typing, and goes as soon as the value is right. The form's main button stays available: pressing it marks every problem and moves to the first. Use `FieldErrors` in the view model and `FieldCheck.Field` on the input.

### Tables

Horizontal lines only, with 12 px SemiBold headers on Panel Navy. Hover is Raised Navy and selection is the accent tint, with secondary text raised to primary so it stays readable. Numbers and times align right. Tables with two-line cells put the name first and metadata below in Quiet Grey.

### Navigation

Items are 40 px high with an 18 px icon and a 13 px label. The current page has the accent tint, SemiBold text and an accent icon. Sub-pages are listed underneath while the rail is expanded, and open in a flyout when it is collapsed. The alert count sits at the right of its row, red when any alert is critical and amber otherwise.

### Dialogs

- **Widths:** 420 px for confirmations and short forms, 560 px for forms, 760 px for long content, and 1080 px for editors with two panes side by side. **Bulk add devices** is the one exception, at 1040 px.
- **Chrome:** a title and a close button, never minimise or maximise. Editors and long lists can be resized. Confirmation and maintenance dialogs have no window chrome, so they close from the footer or with Esc.
- **Footer:** secondary action on the left; **Cancel**, then the primary action, on the right. Filters have **Reset all** on the left.
- **Destructive confirmations** say what will be lost. Deleting a device or a group also needs its name typed.
- **Unsaved changes:** an editor asks before discarding them.

### Loading, Empty and Error States

- Tables of sensors and neighbours, and graphs, load with a skeleton at their final size. Other pages use a card with the heartbeat logo and a line saying what is loading.
- Changing Health category clears the old rows first, so stale readings never sit under a new heading.
- An empty state says what belongs there and what to do next.

### Motion

Motion shows where something went. The rail and sub-page lists slide in 150 ms and dashboard widgets settle in 240 ms, both easing out. Check `ReducedMotion.IsOn` before adding movement; the sub-page lists and dashboard already do.

Motion also shows that something in LibreNMS changed. The durations and easing (cubic ease out) are in `Infrastructure/Motion.cs`; use them rather than new ones.

| What changed | What moves | How long |
| --- | --- | --- |
| A row arrives, leaves or changes place (`RowMotionLayer`) | It opens, fades and closes up, or slides, and the rows below follow | 240 ms |
| A row has news | A tint in its status colour sweeps across from the left and leaves on the right | 900 ms |
| Several rows at once | Each starts 30 ms after the last, and never more than 120 ms after the first | |
| An alert or device changes state (`StateMotion`) | The old colour and word ease into the new, with an outline that fades | 240 ms, the outline 900 ms |
| A device goes down on a map (`MapStatusMotion`) | Its node swells once, up to 1.7 times, and settles | 500 ms |
| A count or ring changes (`CountText`, `RingArc`) | The count ticks through the values between; the ring sweeps | 240 ms |

- **Only news moves.** First loads, filters, searches and sorting are instant. An action animates once LibreNMS has accepted it.
- **The truth comes first.** The real value, text and layout are in place from the start and only the drawing moves, so anything can be clicked, read out or interrupted part-way.
- **Once, then still.** Nothing loops, and nothing plays back after being hidden or minimised.
- **Reduced motion** changes everything at once. A row with news keeps a still tint for 4 seconds instead of the sweep.

## Do's and Don'ts

### Do:

- **Do** use `DynamicResource` with a `Palette.axaml` key for every colour, so theme and accent changes repaint live.
- **Do** use the shared classes in `Styles.axaml` before writing a local style.
- **Do** check both themes, at 1280 × 800 and 1920 × 1080, with the rail expanded and collapsed.
- **Do** give each page a title, a summary line that adds up, and its primary action in the header.
- **Do** say what a count measures when two counts could look contradictory.
- **Do** name every icon-only control for screen readers.
- **Do** create new objects in memory and save them only when the user presses **Save**.

### Don't:

- **Don't** put white text on `accent`; use `accent-fill`.
- **Don't** use a status colour for anything that is not a status.
- **Don't** add text below 12 px, or clip a time, a name or a column header.
- **Don't** put `light-text-secondary` on `light-surface-alt` or `light-surface-hover` for text people must read: it is 4.27:1 and 3.90:1.
- **Don't** add a dialog width, or minimise and maximise buttons to a dialog.
- **Don't** add a shadow to anything that does not float.
- **Don't** mark a selected item with a coloured side bar. The main navigation dropped it in 2.1.0; the device window still has one.

### Shipped, with gaps

The shared rules S-01 to S-12 come from [#666](https://github.com/DashyNMS/desktop/issues/666). "Partly" means the rule stands for new work and the rest is planned, not current. Don't copy the gaps.

| Rule | As shipped in 2.1.0 |
|---|---|
| S-01 Filled accents reach 4.5:1 | Shipped, including custom accents. |
| S-02 Links reach 4.5:1 on raised surfaces | Shipped in both themes. |
| S-03 Icon buttons have names | Shipped. |
| S-04 Nothing clipped or below 12 px | Partly. Shared styles and table headers follow it, but some views still set 9.5 to 11.5 px text, including the device window, Network Search, Vulnerabilities and the tray flyout. |
| S-05 Alert count never covers its label | Shipped. |
| S-06 One dialog pattern | Shipped with a fourth width, 1080 px, for side-by-side editors. |
| S-07 Settings content stops at 760 px | Shipped. |
| S-08 Page header and toolbar | Partly. Health, Network Search, Intelligence and Help have no page title, and Devices, Groups, Locations, Neighbours and Port groups have no export. |
| S-09 Skeletons, and no stale rows | Partly. Health, Neighbours, device sensors and graphs have skeletons. Devices, Groups, Rules, Templates, the logs and Graylog use the loading card. |
| S-10 Nothing saved before **Save** | Shipped for custom maps. |
| S-11 Counts add up | Shipped for Neighbours and Network Search. |
| S-12 Columns fit from 1280 to 2560 px | Shipped as fixed widths with one or two flexible columns. |

`TableRowHeight` (40 px) and `TableRowHeightCompact` (36 px) are the intended row heights. In practice Devices rows are 40 px, and single-line rows on Alerts and Health are about 33 px.
