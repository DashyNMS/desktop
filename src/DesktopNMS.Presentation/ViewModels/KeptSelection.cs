using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// The row chosen in a table whose rows are filtered and replaced underneath
/// it. The grid drops its selection, or moves it to another row, whenever it
/// reads its rows again. This keeps what the user chose, finds it again among
/// the new rows, and gives it back to the grid once its row is there.
/// </summary>
public sealed class KeptSelection<T> : ObservableObject where T : class
{
    private readonly FilteredView _view;
    private readonly Func<T, int> _id;
    private readonly Action _changed;

    private T? _chosen;
    private bool _isRefreshing;

    /// <param name="id">What tells a row is the same one after a refresh.</param>
    /// <param name="changed">Runs when another row is chosen, or the chosen one has new figures.</param>
    public KeptSelection(FilteredView view, Func<T, int> id, Action changed)
    {
        _view = view;
        _id = id;
        _changed = changed;
    }

    /// <summary>What the user chose, whether or not a filter hides its row at the moment.</summary>
    public T? Chosen
    {
        get => _chosen;
        set
        {
            if (Set(value))
            {
                OnPropertyChanged(nameof(Row));
            }
        }
    }

    /// <summary>For the grid's selected item: the chosen row, or null while it's hidden.</summary>
    public T? Row
    {
        get => !_isRefreshing && _view.Contains(_chosen) ? _chosen : null;
        set
        {
            // While the rows are read again, whatever the grid selects isn't the user's doing.
            if (!_isRefreshing)
            {
                Set(value);
            }
        }
    }

    /// <summary>Runs <paramref name="refresh"/>, which reads the grid's rows again, then finds the chosen one among <paramref name="rows"/>.</summary>
    public void Keep(Action refresh, IEnumerable<T> rows)
    {
        _isRefreshing = true;
        try
        {
            refresh();

            // Undoes the grid's own choice, and makes the row below news to it.
            OnPropertyChanged(nameof(Row));
        }
        finally
        {
            _isRefreshing = false;
        }

        if (_chosen is { } chosen)
        {
            Set(rows.FirstOrDefault(r => _id(r) == _id(chosen)));
            OnPropertyChanged(nameof(Row));
        }
    }

    private bool Set(T? value)
    {
        if (!SetProperty(ref _chosen, value, nameof(Chosen)))
        {
            return false;
        }

        _changed();
        return true;
    }
}
