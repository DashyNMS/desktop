using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Rendered graphs a view has fetched, so going back to a window, or turning
/// series on and off, needs no new request (#20, #749). Keyed by Core's
/// <see cref="GraphImageKey"/>, so the comparison, connection, target, size
/// and window are all part of what makes two graphs the same. Only the most
/// recent <see cref="Capacity"/> are kept; a view owns one and uses it on the
/// UI thread.
/// </summary>
public sealed class GraphImageCache
{
    private readonly Dictionary<GraphImageKey, LinkedListNode<(GraphImageKey Key, GraphImage Image)>> _entries = new();
    private readonly LinkedList<(GraphImageKey Key, GraphImage Image)> _order = new();

    public GraphImageCache(int capacity = 64)
    {
        Capacity = capacity;
    }

    public int Capacity { get; }

    public int Count => _entries.Count;

    /// <summary>The graph for <paramref name="request"/>, fetched only when it isn't kept already.</summary>
    /// <remarks>
    /// A preset range follows "now", so it's fetched again each time - only a
    /// fixed window is kept. Without a connection nothing is kept either.
    /// </remarks>
    public async Task<GraphImage> GetAsync(ILibreNmsClient client, GraphImageRequest request, CancellationToken cancellationToken = default)
    {
        var key = client.Connection is { } connection && request.Range.IsFixed ? GraphImageKey.For(connection, request) : null;
        if (key is not null && _entries.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Image;
        }

        var image = await client.Graphs.GetImageAsync(request, cancellationToken).ConfigureAwait(true);
        if (key is not null && !_entries.ContainsKey(key))
        {
            _entries[key] = _order.AddFirst((key, image));
            if (_entries.Count > Capacity && _order.Last is { } oldest)
            {
                _entries.Remove(oldest.Value.Key);
                _order.RemoveLast();
            }
        }

        return image;
    }

    public void Clear()
    {
        _entries.Clear();
        _order.Clear();
    }
}
