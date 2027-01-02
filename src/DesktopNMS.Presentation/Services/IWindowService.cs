using System;
using System.Collections.Generic;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;

namespace DesktopNMS.Services;

/// <summary>
/// Window and dialog operations a view model needs, kept behind an interface so
/// view models never touch Window types directly.
/// </summary>
public interface IWindowService
{
    /// <summary>Shows the main window, restoring and activating it if it is already open.</summary>
    void ShowMain();

    /// <summary>Hides the main window to the notification area.</summary>
    void HideMain();

    /// <summary>Shows the main window with the Devices tab selected.</summary>
    void ShowDevicesTab();

    /// <summary>
    /// Shows the main window with the Alerts tab selected, filtered to the
    /// given device. Used by the device view's "Show alerts" action, routed
    /// through here rather than a direct reference so the alerts and device
    /// view models do not depend on each other.
    /// </summary>
    void ShowAlertsForDevice(int deviceId, string deviceName);

    /// <summary>
    /// Shows a device's detail window, non-modal. Reuses and activates the
    /// existing window if this device's is already open, rather than opening
    /// a second one.
    /// </summary>
    void ShowDeviceDetail(int deviceId);

    /// <summary>
    /// Shows a device's detail window (see <see cref="ShowDeviceDetail"/>)
    /// on its Graphs section with this graph selected - the Dashboard Graph
    /// widget's click-through, so the graph opens full size in context.
    /// </summary>
    void ShowDeviceGraph(int deviceId, string graphName);

    /// <summary>Shows a device's detail window on its Graphs section with one port's graph - a click on one under the Neighbours table.</summary>
    void ShowDevicePortGraph(int deviceId, string ifName, string graphType);

    /// <summary>
    /// As <see cref="ShowDevicePortGraph(int, string, string)"/>, showing
    /// <paramref name="window"/> - a window explored to under a ports table (#749).
    /// </summary>
    void ShowDevicePortGraph(int deviceId, string ifName, string graphType, DesktopNMS.Core.Models.GraphTimeRange window)
        => ShowDevicePortGraph(deviceId, ifName, graphType);

    /// <summary>Shows a device's detail window on its Wireless section (#55) - the Dashboard Wireless widget's click-through.</summary>
    void ShowDeviceWireless(int deviceId);

    /// <summary>Opens Device Details on its Ports section with one port picked - from a Top widget.</summary>
    void ShowDevicePort(int deviceId, int portId);

    /// <summary>Opens Device Details on its Transceivers section with the module at <paramref name="entityPhysicalIndex"/> picked - from the at-risk optics list (#755).</summary>
    void ShowDeviceTransceiver(int deviceId, int? entityPhysicalIndex) => ShowDeviceDetail(deviceId);

    /// <summary>Opens Device Details on its Ports section - a custom map node's "Open ports" (#784).</summary>
    void ShowDevicePorts(int deviceId) => ShowDeviceDetail(deviceId);

    /// <summary>Opens Device Details on its Graphs section - a custom map node's "Open graphs" (#784).</summary>
    void ShowDeviceGraphs(int deviceId) => ShowDeviceDetail(deviceId);

    /// <summary>Opens Device Details on its Event log section - from the Event log widget (#202) - with <paramref name="eventId"/> selected if given (#304).</summary>
    void ShowDeviceEventLog(int deviceId, int? eventId = null);

    /// <summary>Opens Device Details on its Alerts section - current alerts and the alert history (#270) - with alert log entry <paramref name="alertLogId"/> selected if given (#304).</summary>
    void ShowDeviceAlerts(int deviceId, int? alertLogId = null);

    /// <summary>Opens Device Details on its configuration backups (#870).</summary>
    void ShowDeviceBackups(int deviceId) => ShowDeviceDetail(deviceId);

    /// <summary>Opens Device Details on its Vulnerabilities section (#748), selecting <paramref name="cveId"/> if given.</summary>
    void ShowDeviceVulnerabilities(int deviceId, string? cveId = null);

    /// <summary>Puts a port's graph on the dashboard as a Graph widget (#285).</summary>
    void AddPortGraphToDashboard(int deviceId, string ifName, string graphType, string title);

    /// <summary>Opens Device Details on its Graylog section - from the Graylog widget (#203) - with <paramref name="message"/> selected and its details shown if given (#304).</summary>
    void ShowDeviceGraylog(int deviceId, DesktopNMS.Core.Models.GraylogMessage? message = null);

    /// <summary>Shows the main window on Logs › Graylog with <paramref name="message"/> selected - a Graylog message from a source that isn't a known device (#304).</summary>
    void ShowGraylogMessage(DesktopNMS.Core.Models.GraylogMessage message);

    /// <summary>This release's "What's new" (#227), which then counts as seen. False when this build has none.</summary>
    bool ShowWhatsNew();

    /// <summary>Settings › About › Open-source licences (#266).</summary>
    void ShowLicences();

    /// <summary>Shows the main window on a Neighbours view (#55), with this neighbour selected if one is named and listed - the MAC picks out which of several unnamed ones.</summary>
    void ShowNeighbour(string viewId, string? name, string? mac = null);

    /// <summary>Shows the main window on every neighbour, with this one chosen: a "Connected to" link in All ports.</summary>
    void ShowNeighbour(Neighbour neighbour);

    /// <summary>The Neighbours tab's New neighbourhood (<paramref name="existing"/> null) or Edit neighbourhood dialog - the saved neighbourhood, or null if cancelled.</summary>
    NeighbourViewDefinition? ShowNeighbourViewEditor(NeighbourViewDefinition? existing);

    /// <summary>Closes a device's detail window if it is currently open - a no-op otherwise.</summary>
    void CloseDeviceDetail(int deviceId);

    /// <summary>
    /// Shows the main window with the Devices tab selected and every filter
    /// reset except Location, which is isolated down to just this one value -
    /// used by the device view's Location link, routed through here rather
    /// than a direct reference so the device detail and device list view
    /// models do not depend on each other.
    /// </summary>
    void ShowDevicesFilteredByLocation(string location);

    /// <summary>Same, for several locations at once - the Geographical map's "show in Devices" for a pin covering more than one location.</summary>
    void ShowDevicesFilteredByLocations(IReadOnlyCollection<string> locations);

    /// <summary>Same as <see cref="ShowDevicesFilteredByLocation"/>, but isolating the Group facet instead - used by the device view's Device Groups section.</summary>
    void ShowDevicesFilteredByGroup(string groupName);

    /// <summary>The Devices tab showing only devices in <paramref name="state"/> - from the Dashboard's Device status counts.</summary>
    void ShowDevicesWithState(DesktopNMS.Core.Models.DeviceState state);

    /// <summary>The Devices tab filtered to an explicit set of device IDs - e.g. unsupported/missing-version devices from Vulnerabilities (#782).</summary>
    void ShowDevicesByIds(IReadOnlyCollection<int> deviceIds) { }

    /// <summary>The Locations tab showing the locations with missing or shared coordinates - the Geographical map's way to fix devices it can't place (#689).</summary>
    void ShowLocationsNeedingCoordinates() { }

    /// <summary>Shows the main window on Devices -> Vulnerabilities and optionally applies a filter (#751, #782).</summary>
    void ShowVulnerabilities(DesktopNMS.ViewModels.VulnerabilityNavigationFilter? filter = null) { }

    /// <summary>Opens a native file picker for choosing a local JSON file (such as custom vulnerability mappings, #782).</summary>
    System.Threading.Tasks.Task<string?> PickJsonFileAsync(string title, string? initialPath = null) => System.Threading.Tasks.Task.FromResult<string?>(null);

    /// <summary>The Alerts tab showing one severity's unacknowledged alerts, or every alert for null - from the Dashboard's Alerts gauge.</summary>
    void ShowAlertsWithSeverity(DesktopNMS.Core.Models.AlertSeverity? severity);

    /// <summary>Shows the settings dialog. Returns true if the user saved.</summary>
    bool ShowSettingsDialog(DesktopNMS.ViewModels.SettingsSection? section = null);

    /// <summary>Shows the main window on a tab - the welcome card's shortcuts (#233).</summary>
    void ShowMainTab(DesktopNMS.ViewModels.MainTab tab);

    /// <summary>Opens Settings on a section, with everything Settings normally refreshes on close - the welcome card's setup links (#233).</summary>
    void ShowSettingsSection(DesktopNMS.ViewModels.SettingsSection section);

    /// <summary>Opens Settings on the viewer of the vulnerability definitions in use, filtered to <paramref name="operatingSystem"/> if given (#823).</summary>
    void ShowVulnerabilityDefinitions(string? operatingSystem = null) => ShowSettingsSection(DesktopNMS.ViewModels.SettingsSection.VulnerabilityDefinitions);

    /// <summary>
    /// Shows the Devices tab's Type/Location/Group filter dialog, modal to
    /// the main window. Every checkbox inside it filters the device list
    /// live, so unlike the other dialogs here there is nothing to report
    /// back once it closes.
    /// </summary>
    void ShowDeviceFiltersDialog();

    /// <summary>Network Search's filters (#57) - live, like the Devices tab's, so nothing to report back.</summary>
    void ShowNetworkSearchFiltersDialog();

    /// <summary>Shows the sign-in dialog. Returns true if a session was established.</summary>
    bool ShowSignInDialog();

    /// <summary>Shows the "Add device" dialog (which can hand over to "Bulk add devices"). Returns true if any device was added.</summary>
    bool ShowAddDeviceDialog();

    /// <summary>Shows "Bulk add devices". Returns true if any device was added.</summary>
    bool ShowBulkAddDevicesDialog();

    /// <summary>Shows the "New group" dialog, for a static or dynamic group. Returns true if the groups may have changed.</summary>
    bool ShowAddDeviceGroupDialog();

    /// <summary>Shows the "Edit group" dialog for an existing group of either type. Returns true if it may have changed.</summary>
    bool ShowEditDeviceGroupDialog(DeviceGroup group);

    /// <summary>Shows the "Add to group" dialog for a Devices-grid multi-selection (issue #39). Returns true if the devices were added.</summary>
    bool ShowAddDevicesToGroupDialog(IReadOnlyList<int> deviceIds);

    /// <summary>Shows the "New port group" dialog (#837). Returns the new group's name, or null if none was created.</summary>
    string? ShowNewPortGroupDialog() => null;

    /// <summary>Shows the dialog that changes or clears a port's description in LibreNMS (#839). Returns what it is now, or null if it wasn't changed.</summary>
    DesktopNMS.ViewModels.PortDescriptionEdit? ShowEditPortDescriptionDialog(int portId, string portName, string deviceName) => null;

    /// <summary>Shows the dialog that adds some of these ports to a port group (#837). Returns true if any were added.</summary>
    bool ShowAddPortsToGroupDialog(PortGroup group, IReadOnlyList<DesktopNMS.ViewModels.FleetPortItemViewModel> ports) => false;

    /// <summary>Shows the dialog that sets or adds to what these devices depend on (#306). Returns true if it was saved.</summary>
    bool ShowEditParentsDialog(IReadOnlyList<int> deviceIds, ParentChangeKind kind) => false;

    /// <summary>Shows Suggest parents (#307). Returns true if any were set.</summary>
    bool ShowSuggestParentsDialog() => false;

    /// <summary>Shows the "Add location" dialog. Returns true if a location was created.</summary>
    bool ShowAddLocationDialog();

    /// <summary>Shows the "Edit location" dialog for an existing location. Returns true if it was saved.</summary>
    bool ShowEditLocationDialog(Location location);

    /// <summary>Shows the "Add rule" dialog. Returns true if a rule was created.</summary>
    bool ShowAddRuleDialog();

    /// <summary>Shows the "Edit rule" dialog for an existing alert rule. Returns true if it was saved.</summary>
    bool ShowEditRuleDialog(AlertRule rule);

    /// <summary>The Add rule editor, filled from an existing rule (#139) - saving creates a new one.</summary>
    bool ShowDuplicateRuleDialog(AlertRule rule);

    /// <summary>
    /// Shows the "Schedule maintenance" dialog for a device (issue #38).
    /// Returns LibreNMS's own confirmation message on success, or null if the
    /// dialog was cancelled or the request failed.
    /// </summary>
    string? ShowScheduleMaintenanceDialog(int deviceId, string deviceName);

    /// <summary>The same dialog for several devices at once (#271) - each gets the same window; returns a summary, failures included, or null if cancelled.</summary>
    string? ShowScheduleMaintenanceDialog(IReadOnlyList<ViewModels.MaintenanceTarget> devices);

    /// <summary>The same dialog for a whole device group or location (#838): one window in LibreNMS, after saying how many devices it covers.</summary>
    string? ShowScheduleMaintenanceDialog(ViewModels.MaintenanceScope scope);

    /// <summary>Shows the "Add alert template" dialog. Returns true if a template was created.</summary>
    bool ShowAddAlertTemplateDialog();

    /// <summary>Shows the "Edit alert template" dialog for an existing template. Returns true if it was saved.</summary>
    bool ShowEditAlertTemplateDialog(AlertTemplate template);

    /// <summary>
    /// Opens a page of the user guide (#604): in the main window when it can be
    /// used, otherwise - signing in, or over a dialog - in a window of its own.
    /// </summary>
    void ShowHelp(Help.HelpTopic topic);

    /// <summary>Opens a URL in the default browser.</summary>
    void OpenUrl(Uri url);

    /// <summary>
    /// "Open in" on Device Details: hands a web/telnet/ssh URI to whatever the
    /// OS has registered for its scheme (a browser, PuTTY, the built-in
    /// Telnet client if enabled, ...). Unlike <see cref="OpenUrl"/>, the URI
    /// here is one DashyNMS built itself from the device's own address, not a
    /// link handed over as-is from the LibreNMS server.
    /// </summary>
    void OpenExternalTool(Uri uri);

    void ShowError(string title, string message);

    void ShowInformation(string title, string message);

    /// <summary>
    /// Asks before an action goes ahead (#66). <paramref name="confirmLabel"/>
    /// names the action ("Delete", "Sign out"), never a bare OK/Yes. A
    /// <paramref name="destructive"/> action - one nothing in DashyNMS can
    /// undo - gets a red button, and Enter lands on Cancel rather than on it.
    /// See <see cref="Infrastructure.Confirmations"/> for when to ask at all.
    /// </summary>
    bool Confirm(string title, string message, string confirmLabel, bool destructive = false);

    /// <summary>
    /// Asks before a high-impact destructive action by requiring the user to type
    /// <paramref name="requiredText"/> verbatim before the confirm button enables (#668).
    /// </summary>
    bool ConfirmTyped(string title, string message, string confirmLabel, string requiredText, string inputPrompt = "Type the name to confirm");

    /// <summary>
    /// Shows a certificate the normal checks rejected and asks whether to trust
    /// it for <paramref name="service"/> ("LibreNMS", "Graylog", "Unimus") - #189.
    /// </summary>
    bool ConfirmTrustCertificate(string service, DesktopNMS.Core.Security.CertificateDetails certificate);

    /// <summary>
    /// Same as <see cref="Confirm"/>, but with a "don't ask me again"
    /// checkbox. Its state is returned separately from the confirm/cancel
    /// answer and regardless of it - the checkbox is a standalone "stop
    /// asking me" declaration, so callers should honour it even when the
    /// user cancels this particular prompt.
    /// </summary>
    (bool Confirmed, bool DontAskAgain) ConfirmWithOptOut(string title, string message, string confirmLabel, string dontAskAgainLabel = "Don't ask me again");

    /// <summary>Shuts the application down, including the tray icon.</summary>
    void Exit();
}
