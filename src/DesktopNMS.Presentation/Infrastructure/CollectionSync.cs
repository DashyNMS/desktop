using System.Collections.ObjectModel;

namespace DesktopNMS.Infrastructure;

/// <summary>Brings a bound collection in line with a new list, touching only what differs.</summary>
internal static class CollectionSync
{
    /// <summary>Items that stay keep their controls, and so the keyboard focus and anything open in them, which a clear and refill loses.</summary>
    public static void SyncTo<T>(this ObservableCollection<T> collection, IReadOnlyList<T> items)
        where T : class
    {
        var wanted = items.ToHashSet();
        for (var i = collection.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(collection[i]))
            {
                collection.RemoveAt(i);
            }
        }

        for (var target = 0; target < items.Count; target++)
        {
            if (target < collection.Count && ReferenceEquals(collection[target], items[target]))
            {
                continue;
            }

            var current = collection.IndexOf(items[target]);
            if (current >= 0)
            {
                collection.Move(current, target);
            }
            else
            {
                collection.Insert(target, items[target]);
            }
        }
    }
}
