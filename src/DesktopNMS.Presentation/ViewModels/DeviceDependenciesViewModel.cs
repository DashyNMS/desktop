using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>
/// A small piece of the Dependencies map on Device Details' Overview: what the
/// device depends on above it and what depends on it below. Picking either
/// moves the card there, so the tree can be walked up and down without leaving
/// the device; opening the one it stopped at is a separate choice.
/// </summary>
public sealed class DeviceDependenciesViewModel : ObservableObject, IDisposable
{
    /// <summary>Of the devices behind one, how many show until asked for the rest: a core switch can have hundreds.</summary>
    private const int MaxChildrenShown = 6;

    private readonly int _deviceId;
    private readonly IDependencies _dependencies;
    private readonly Dictionary<int, DependencyItemViewModel> _items = new();
    private int _childCount;
    private bool _showsAllChildren;

    /// <param name="open">Opens another device, as any link in the window does.</param>
    public DeviceDependenciesViewModel(int deviceId, IDependencies dependencies, Action<int> open)
    {
        _deviceId = deviceId;
        _dependencies = dependencies;
        Current = Item(deviceId);
        MoveCommand = new RelayCommand(p =>
        {
            if (p is DependencyItemViewModel item)
            {
                MoveTo(item.DeviceId);
            }
        }, p => p is DependencyItemViewModel item && _dependencies.Find(item.DeviceId) is not null);
        BackCommand = new RelayCommand(() => MoveTo(_deviceId));
        OpenCommand = new RelayCommand(() => open(Current.DeviceId), () => IsElsewhere);
        ShowAllChildrenCommand = new RelayCommand(() =>
        {
            _showsAllChildren = true;
            Refresh();
        });

        _dependencies.Changed += OnChanged;
        Refresh();
    }

    /// <summary>The card moved to another device, for the view to keep the keyboard's place.</summary>
    public event EventHandler? Moved;

    /// <summary>The device in the middle: this one until the card is moved.</summary>
    public DependencyItemViewModel Current { get; private set; }

    public IReadOnlyList<DependencyItemViewModel> Parents { get; private set; } = [];

    public IReadOnlyList<DependencyItemViewModel> Children { get; private set; } = [];

    public bool HasParents => Parents.Count > 0;

    public bool HasChildren => Children.Count > 0;

    /// <summary>Nothing to draw for a device that depends on nothing and has nothing behind it. Once moved, there's always the way back.</summary>
    public bool IsShown => _dependencies.Find(_deviceId) is not null && (HasParents || HasChildren || IsElsewhere);

    public bool IsElsewhere => Current.DeviceId != _deviceId;

    public string BackText => $"Back to {_dependencies.NameOf(_deviceId)}";

    public bool HasMoreChildren => Children.Count < _childCount;

    public string MoreChildrenText => $"Show all {_childCount:N0}";

    public RelayCommand MoveCommand { get; }

    public RelayCommand BackCommand { get; }

    public RelayCommand OpenCommand { get; }

    public RelayCommand ShowAllChildrenCommand { get; }

    public void Dispose() => _dependencies.Changed -= OnChanged;

    private void MoveTo(int deviceId)
    {
        if (deviceId == Current.DeviceId || _dependencies.Find(deviceId) is null)
        {
            return;
        }

        Current = Item(deviceId);
        _showsAllChildren = false;
        Refresh();
        Moved?.Invoke(this, EventArgs.Empty);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        // The one it had been moved to has been deleted.
        if (IsElsewhere && _dependencies.Find(Current.DeviceId) is null)
        {
            Current = Item(_deviceId);
        }

        Refresh();
    }

    private void Refresh()
    {
        var tree = _dependencies.Tree;
        var parents = Items(tree.ParentsOf(Current.DeviceId));
        var children = Items(tree.ChildrenOf(Current.DeviceId));
        _childCount = children.Count;
        if (!_showsAllChildren && children.Count > MaxChildrenShown)
        {
            // What's wrong comes first, or it could be among the ones not shown.
            children = children.OrderBy(c => c.IsDown ? 0 : c.IsUnreachable ? 1 : 2).Take(MaxChildrenShown).ToList();
        }

        Current.Refresh(_dependencies);

        // Only when they differ, so a refresh doesn't take the keyboard's place away.
        if (!Parents.SequenceEqual(parents))
        {
            Parents = parents;
            OnPropertyChanged(nameof(Parents));
        }

        if (!Children.SequenceEqual(children))
        {
            Children = children;
            OnPropertyChanged(nameof(Children));
        }

        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(HasParents));
        OnPropertyChanged(nameof(HasChildren));
        OnPropertyChanged(nameof(IsShown));
        OnPropertyChanged(nameof(IsElsewhere));
        OnPropertyChanged(nameof(BackText));
        OnPropertyChanged(nameof(HasMoreChildren));
        OnPropertyChanged(nameof(MoreChildrenText));
        OpenCommand.RaiseCanExecuteChanged();
        MoveCommand.RaiseCanExecuteChanged();
    }

    private List<DependencyItemViewModel> Items(IEnumerable<int> deviceIds)
    {
        var items = deviceIds.Where(id => id != Current.DeviceId).Select(Item).ToList();
        items.ForEach(item => item.Refresh(_dependencies));
        return items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private DependencyItemViewModel Item(int deviceId)
    {
        if (!_items.TryGetValue(deviceId, out var item))
        {
            _items[deviceId] = item = new DependencyItemViewModel(deviceId);
        }

        return item;
    }
}
