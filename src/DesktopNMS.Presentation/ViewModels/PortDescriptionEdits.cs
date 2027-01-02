using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The port descriptions changed since a page last started loading (#839). A
/// load under way may have read the ports before the change, and would put the
/// old text back, so it's given the new one before it's shown.
/// </summary>
internal sealed class PortDescriptionEdits
{
    private readonly Dictionary<int, string?> _edits = [];

    /// <summary>A load that starts now reads what LibreNMS has, including every change so far.</summary>
    public void LoadStarted() => _edits.Clear();

    public void Add(int portId, PortDescriptionEdit edit) => _edits[portId] = edit.Text;

    public void ApplyTo(IEnumerable<Port> ports)
    {
        if (_edits.Count == 0)
        {
            return;
        }

        foreach (var port in ports)
        {
            if (_edits.TryGetValue(port.PortId, out var text))
            {
                port.IfAlias = text;
            }
        }
    }
}
