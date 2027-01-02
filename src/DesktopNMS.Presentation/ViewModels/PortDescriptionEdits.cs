using System.Diagnostics;
using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The port descriptions changed from a page (#839). A load that began before
/// a change may have read the ports before it too, and would put the old text
/// back, so it's given the new one before it's shown.
/// </summary>
internal sealed class PortDescriptionEdits
{
    private readonly Dictionary<int, (string? Text, long At)> _edits = [];

    public void Add(int portId, PortDescriptionEdit edit) => _edits[portId] = (edit.Text, Stopwatch.GetTimestamp());

    /// <param name="ports">What the load read.</param>
    /// <param name="started">The <see cref="Stopwatch.GetTimestamp"/> when it began: it read every change before that itself.</param>
    public void ApplyTo(IEnumerable<Port> ports, long started)
    {
        if (!_edits.Values.Any(e => e.At > started))
        {
            return;
        }

        foreach (var port in ports)
        {
            if (_edits.TryGetValue(port.PortId, out var edit) && edit.At > started)
            {
                port.IfAlias = edit.Text;
            }
        }
    }
}
