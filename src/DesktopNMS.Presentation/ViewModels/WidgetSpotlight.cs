using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// What a widget needs to keep itself to a Spotlight (#552, #762): the device
/// list to resolve locations against, the client the picker searches with,
/// and the one resolver the dashboard shares, so group members are read
/// once per refresh however many widgets use them.
/// </summary>
public sealed record WidgetSpotlightServices(IDeviceCache Devices, ILibreNmsClient Client, ISettingsStore Settings, SpotlightResolver Resolver, ILogger Logger);

/// <summary>
/// One widget's Spotlight (#552, #762): the devices, groups and locations it
/// is kept to, the picker that adds them, and the scope they last resolved
/// to. Shared by the log feeds and the native widgets so every widget picks,
/// saves and reports a Spotlight the same way. A scope that can't be worked
/// out is a <see cref="Failure"/>, never the whole network: a widget keeps
/// what it last showed rather than quietly widening.
/// </summary>
public sealed class WidgetSpotlight : ObservableObject
{
    /// <summary>As many as Intelligence's Spotlight holds.</summary>
    public const int MaxEntries = 32;

    private readonly IDashboardLayoutService _layout;
    private readonly string _widgetId;
    private readonly WidgetSpotlightServices _services;
    private readonly Action _changed;

    /// <summary>Entries of a kind a newer app added - not shown or used here, but kept when the Spotlight is saved.</summary>
    private List<SpotlightTarget> _otherTargets = new();

    private SpotlightScope? _scope;
    private string? _failure;

    /// <param name="changed">Called after the entries change and are saved, so the widget fetches again.</param>
    public WidgetSpotlight(IDashboardLayoutService layout, DashboardWidget model, WidgetSpotlightServices services, Action changed)
    {
        _layout = layout;
        _widgetId = model.Id;
        _services = services;
        _changed = changed;
        Load(model.Spotlight);
        Picker = new SpotlightPickerViewModel(services.Devices, services.Client, services.Settings, services.Logger, Add);
        RemoveCommand = new RelayCommand(parameter =>
        {
            if (parameter is SpotlightOption option && Entries.Remove(option))
            {
                Save();
            }
        });
        ClearCommand = new RelayCommand(() =>
        {
            Entries.Clear();
            Save();
        }, () => HasAny);
    }

    /// <summary>What the widget is kept to. Empty for the whole network.</summary>
    public ObservableCollection<SpotlightOption> Entries { get; } = new();

    /// <summary>Choosing what to spotlight - the same picker as Intelligence's.</summary>
    public SpotlightPickerViewModel Picker { get; }

    public RelayCommand RemoveCommand { get; }

    public RelayCommand ClearCommand { get; }

    public bool HasAny => Entries.Count > 0;

    /// <summary>
    /// "Core routers, edge-01" - with a group's or location's current name
    /// and "Unknown group" for one LibreNMS no longer has, once worked out;
    /// the saved names before that.
    /// </summary>
    public string Summary => _scope is { IsWholeNetwork: false } scope ? scope.Summary : SpotlightScope.Describe(Targets());

    /// <summary>The scope as last worked out, or null before then or after a failure.</summary>
    public SpotlightScope? Scope => _scope;

    /// <summary>
    /// Why the scope couldn't be worked out ("Couldn't reach LibreNMS…"), or
    /// null. While set, the widget shows nothing new rather than the whole network.
    /// </summary>
    public string? Failure
    {
        get => _failure;
        private set
        {
            if (SetProperty(ref _failure, value))
            {
                OnPropertyChanged(nameof(HasFailure));
            }
        }
    }

    public bool HasFailure => _failure is not null;

    /// <summary>The Spotlight resolved but covers no devices: an empty group, a location with nothing in it, or only entries LibreNMS no longer has.</summary>
    public bool IsEmpty => _scope is { IsWholeNetwork: false, DeviceIds.Count: 0 };

    /// <summary>What the widget's foot says when the Spotlight covers no devices, so an empty widget is never mistaken for a broken one.</summary>
    public string? EmptyNote => IsEmpty ? $"{Summary} has no devices in LibreNMS." : null;

    /// <summary>
    /// Spotlights <paramref name="option"/> - the picker's Spotlight button.
    /// False, keeping the picker open, once the Spotlight is full.
    /// </summary>
    public bool Add(SpotlightOption option)
    {
        if (option.Id <= 0 || option.Kind is not (SpotlightKind.Device or SpotlightKind.Group or SpotlightKind.Location))
        {
            return false;
        }

        if (Entries.Any(s => s.Kind == option.Kind && s.Id == option.Id))
        {
            return true;
        }

        if (Entries.Count >= MaxEntries)
        {
            return false;
        }

        Entries.Add(option);
        Save();
        return true;
    }

    /// <summary>
    /// The devices the Spotlight covers now. Null when it couldn't be worked
    /// out - <see cref="Failure"/> says why, and the caller must not fall back
    /// to the whole network. Resolution goes through the dashboard's shared
    /// resolver, which caches group members until the next refresh.
    /// </summary>
    public async Task<SpotlightScope?> TryResolveAsync()
    {
        if (Entries.Count == 0)
        {
            SetScope(SpotlightScope.WholeNetwork, null);
            return SpotlightScope.WholeNetwork;
        }

        try
        {
            var scope = await ResolveAsync().ConfigureAwait(true);
            SetScope(scope, null);
            return scope;
        }
        catch (Exception ex) when (ex is LibreNmsApiException or System.Net.Http.HttpRequestException or TimeoutException or OperationCanceledException)
        {
            _services.Logger.LogWarning(ex, "Could not work out a widget's Spotlight");
            SetScope(null, "Couldn't reach LibreNMS to work out the Spotlight, so this widget isn't showing the whole network instead.");
            return null;
        }
    }

    /// <summary>The devices the Spotlight covers now, letting LibreNMS errors through for a caller that reports them itself (the log feeds).</summary>
    public async Task<SpotlightScope> ResolveAsync()
    {
        if (Entries.Count == 0)
        {
            SetScope(SpotlightScope.WholeNetwork, null);
            return SpotlightScope.WholeNetwork;
        }

        // After the device list has loaded, so a location has devices to look among.
        if (!_services.Devices.IsLoaded)
        {
            await _services.Devices.EnsureCurrentAsync(Array.Empty<int>()).ConfigureAwait(true);
        }

        var scope = await _services.Resolver.ResolveAsync(Targets(), _services.Devices.All).ConfigureAwait(true);
        SetScope(scope, null);
        return scope;
    }

    /// <summary>Picks up a Spotlight changed outside the widget - Undo, or the builder replacing its settings.</summary>
    internal void SyncFrom(DashboardWidget model)
    {
        var incoming = model.Spotlight.Where(t => t.Kind is not null).Select(t => new SpotlightOption(t.Kind!.Value, t.Id, t.Name)).ToList();
        if (incoming.SequenceEqual(Entries))
        {
            return;
        }

        Load(model.Spotlight);
        SetScope(null, null);
        _changed();
    }

    private void Load(IEnumerable<SpotlightTarget> saved)
    {
        Entries.Clear();
        foreach (var target in saved)
        {
            if (target.Kind is { } kind)
            {
                Entries.Add(new SpotlightOption(kind, target.Id, target.Name));
            }
        }

        _otherTargets = saved.Where(t => t.Kind is null).Select(t => t.Clone()).ToList();
        RaiseEntriesChanged();
    }

    private void Save()
    {
        _layout.SetSpotlight(_widgetId, Targets().Concat(_otherTargets).ToList());

        // Until it's worked out again, describe it by the names it was saved with.
        SetScope(null, null);
        RaiseEntriesChanged();
        _changed();
    }

    private List<SpotlightTarget> Targets() => Entries.Select(option => new SpotlightTarget(option.Kind, option.Id, option.Name)).ToList();

    private void SetScope(SpotlightScope? scope, string? failure)
    {
        _scope = scope;
        Failure = failure;
        OnPropertyChanged(nameof(Scope));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyNote));
    }

    private void RaiseEntriesChanged()
    {
        OnPropertyChanged(nameof(HasAny));
        OnPropertyChanged(nameof(Summary));
        ClearCommand?.RaiseCanExecuteChanged();
    }
}
