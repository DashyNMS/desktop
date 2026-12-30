using System;
using System.ComponentModel;
using System.Linq;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using DesktopNMS.Core.Api;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class SettingsWindow : Window
{
    private static readonly TimeSpan SecretClickWindow = TimeSpan.FromSeconds(2);

    private readonly SettingsViewModel? _viewModel;
    private readonly List<DateTime> _secretClicks = new();

    /// <summary>For the designer.</summary>
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(SettingsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, MacAppMenu.CreateHelpMenu(
                viewModel.OpenHelpHomeCommand,
                viewModel.HelpCommand));
        }
        viewModel.RequestClose += OnRequestClose;
        viewModel.Applied += OnApplied;
        viewModel.PropertyChanged += OnSettingsSectionChanged;
        if (viewModel.VulnerabilityBrowser is { } definitions)
        {
            definitions.Returned += OnDefinitionsReturned;
            Closed += (_, _) => definitions.Returned -= OnDefinitionsReturned;
        }

        Closed += (_, _) =>
        {
            viewModel.RequestClose -= OnRequestClose;
            viewModel.Applied -= OnApplied;
            viewModel.PropertyChanged -= OnSettingsSectionChanged;
            viewModel.OtherAgents.PropertyChanged -= OnOtherAgentsChanged;
            viewModel.Detach();
        };

        AboutLogo.PointerPressed += OnAboutLogoPressed;

        // Any click ends the penguins early - tunnelling and not handled, so
        // the click still does whatever it was for. Esc ends them too, and only
        // that, rather than also cancelling the window.
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (SmileAndWave.IsPlaying)
            {
                SmileAndWave.Dismiss();
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            // The panel over the window first: Esc is a way out of it that writes nothing.
            // The window's own shortcuts would act behind it, so they wait.
            if (viewModel.OtherAgents.IsAdding)
            {
                if (e.Key != Key.Escape) return;
                if (viewModel.OtherAgents.CancelCommand.CanExecute(null)) viewModel.OtherAgents.CancelCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && SmileAndWave.IsPlaying)
            {
                SmileAndWave.Dismiss();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F && (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta))
            {
                SettingsSearchBox.Focus();
                SettingsSearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (viewModel.IsSearching)
                {
                    viewModel.SearchQuery = string.Empty;
                    e.Handled = true;
                }
                else if (viewModel.VulnerabilityBrowser is { IsOpen: true } browser)
                {
                    // A step back, as its Back link is, unless it's closing a drop-down.
                    if (!DefinitionsBrowser.HasOpenDropDown)
                    {
                        browser.GoBack();
                        e.Handled = true;
                    }
                }
                else if (!viewModel.IntelligenceProviders.IsAdding)
                {
                    e.Handled = true;
                    Close();
                }
            }
        }, RoutingStrategies.Tunnel);

        SettingsSearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                viewModel.JumpToFirstSearchResult();
                e.Handled = true;
            }
        };

        // Focus goes into the panel, onto the choice that changes nothing, so
        // Enter can't reach the window's Save button behind it.
        viewModel.OtherAgents.PropertyChanged += OnOtherAgentsChanged;

        UnsavedChangesGuard.Attach(this, viewModel, () => false);

        // A pasted "Bearer …" token goes in as just the token (#261).
        ServerTokenBox.TextChanged += (_, _) =>
        {
            if (ServerTokenBox.Text is { } text && ApiTokenText.TryExtract(text, out var token) && token != text)
            {
                ServerTokenBox.Text = token;
            }
        };
    }

    /// <summary>True once any changes have been saved, including through Apply.</summary>
    public bool Saved { get; private set; }

    private void OnSettingsSectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.SelectedSection)) SettingsContent.Offset = default;
    }

    private void OnOtherAgentsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OtherAgentsViewModel.IsAdding) && _viewModel!.OtherAgents.IsAdding)
        {
            Dispatcher.UIThread.Post(() => CancelAddToAgent.Focus(), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Back from the definitions viewer: on to the button that opened it, as its own controls have gone.</summary>
    private void OnDefinitionsReturned(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => BrowseDefinitionsButton.Focus(), DispatcherPriority.Loaded);

    private void OnApplied(object? sender, EventArgs e) => Saved = true;

    /// <summary>Three shift-clicks on the About logo, close together.</summary>
    private void OnAboutLogoPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _secretClicks.Clear();
            return;
        }

        var now = DateTime.UtcNow;
        _secretClicks.RemoveAll(t => now - t > SecretClickWindow);
        _secretClicks.Add(now);

        if (_secretClicks.Count >= 3)
        {
            _secretClicks.Clear();
            SmileAndWave.Play();
        }
    }

    private void OnRequestClose(object? sender, bool saved)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Saved |= saved;
        Close();
    }

    /// <summary>A row in Settings › Providers was clicked: show that provider's details, unless the click was on its bin.</summary>
    private void OnProviderRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual { } source && source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        SelectProvider(sender);
    }

    /// <summary>Enter or Space chooses a focused provider row, as a click does.</summary>
    private void OnProviderRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space) || !ReferenceEquals(e.Source, sender)) return;
        SelectProvider(sender);
        e.Handled = true;
    }

    /// <summary>
    /// A provider's bin: once it's gone, keep keyboard focus on the page - on
    /// the provider now shown, or on Add provider when none are left - rather
    /// than losing it with the row. Posted, as Click comes before the removal.
    /// </summary>
    private void OnProviderRemoved(object? sender, RoutedEventArgs e)
    {
        // Where the row was, taken now - the list hasn't changed yet. The one that
        // moves into its place is next; removing the last row falls back to the one above.
        if (DataContext is not SettingsViewModel settings || sender is not Control { DataContext: IntelligenceProviderEntryViewModel removed }) return;
        var position = settings.IntelligenceProviders.Listed.IndexOf(removed);

        Dispatcher.UIThread.Post(() =>
        {
            var providers = settings.IntelligenceProviders;
            if (!providers.HasProviders)
            {
                this.FindControl<Button>("NoProvidersAddButton")?.Focus(NavigationMethod.Directional);
                return;
            }

            var next = providers.Listed[Math.Clamp(position, 0, providers.Listed.Count - 1)];
            providers.Selected = next;
            this.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(row => row.Classes.Contains("providerRow") && ReferenceEquals(row.DataContext, next))
                ?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Input);
    }

    private void SelectProvider(object? sender)
    {
        if (sender is Control { DataContext: IntelligenceProviderEntryViewModel entry } && DataContext is SettingsViewModel settings)
        {
            settings.IntelligenceProviders.Selected = entry;
        }
    }
}
