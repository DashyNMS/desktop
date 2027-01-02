using System.Collections;
using System.ComponentModel;
using System.Net;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>What a port's description was changed to; null when it was cleared.</summary>
public sealed record PortDescriptionEdit(string? Text);

/// <summary>
/// The "Edit port description" dialog (#839). It reads the description afresh,
/// so an edit starts from what LibreNMS has now rather than from a list that
/// may be minutes old, and can't be saved over one it couldn't read.
/// </summary>
public sealed class EditPortDescriptionViewModel : ObservableObject, IUnsavedChanges, IChecksFields
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger<EditPortDescriptionViewModel> _logger;

    private int _portId;
    private string _original = string.Empty;
    private string _description = string.Empty;
    private string? _errorMessage;
    private bool _isLoading;
    private bool _isLoaded;
    private bool _isSaving;
    private bool _isAwaitingPoll;

    public EditPortDescriptionViewModel(ILibreNmsClient client, ILogger<EditPortDescriptionViewModel> logger)
    {
        _client = client;
        _logger = logger;
        Errors = new FieldErrors((nameof(Description), () => Check(Description)));
        LoadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading && !IsLoaded);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanEdit);
    }

    /// <summary>The description was read, so the view can put the cursor in it.</summary>
    public event EventHandler? Loaded;

    /// <summary>Save was pressed: what the description is now, or null if nothing had changed.</summary>
    public event EventHandler<PortDescriptionEdit?>? Finished;

    /// <summary>Save was pressed with something wrong, which the view moves to.</summary>
    public event EventHandler? Invalid;

    public FieldErrors Errors { get; }

    bool INotifyDataErrorInfo.HasErrors => Errors.Any;

    event EventHandler<DataErrorsChangedEventArgs>? INotifyDataErrorInfo.ErrorsChanged
    {
        add => Errors.Changed += value;
        remove => Errors.Changed -= value;
    }

    IEnumerable INotifyDataErrorInfo.GetErrors(string? propertyName) => Errors.Get(propertyName);

    /// <summary>Reads the description; again after a failure, from Try again.</summary>
    public AsyncRelayCommand LoadCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    /// <summary>"Te1/1/1 on core-sw-01".</summary>
    public string PortText { get; private set; } = string.Empty;

    /// <summary>Under the box, and read out with it by a screen reader.</summary>
    public string Explanation => "This changes LibreNMS, not the device. Leave it empty to bring back the device's own description at the next poll.";

    public void Initialize(int portId, string portName, string deviceName)
    {
        _portId = portId;
        PortText = $"{portName} on {deviceName}";
        OnPropertyChanged(nameof(PortText));
    }

    public string Description
    {
        get => _description;
        set
        {
            if (SetProperty(ref _description, value ?? string.Empty))
            {
                Errors.Edited(nameof(Description));
            }
        }
    }

    /// <summary>It was cleared, and LibreNMS hasn't polled the device since.</summary>
    public bool IsAwaitingPoll
    {
        get => _isAwaitingPoll;
        private set => SetProperty(ref _isAwaitingPoll, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    public bool HasError => _errorMessage is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseState();
            }
        }
    }

    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                RaiseState();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                RaiseState();
            }
        }
    }

    /// <summary>Off until the description is read, and during a save: what's typed then wouldn't be in it.</summary>
    public bool CanEdit => IsLoaded && !IsSaving;

    /// <summary>The description couldn't be read, rather than saved.</summary>
    public bool CanRetry => HasError && !IsLoaded;

    /// <summary>"Loading…" or "Saving…", beside the buttons.</summary>
    public string ProgressText => IsLoading ? "Loading…" : IsSaving ? "Saving…" : string.Empty;

    public bool HasUnsavedChanges => IsLoaded && Description.Trim() != _original;

    public string UnsavedChangesSubject => PortText;

    private static string? Check(string description)
        => PortDescription.IsReserved(description)
            ? $"LibreNMS can't store \"{description.Trim()}\" as a description. Enter something else."
            : DeviceFieldRules.MaxLength(description, PortDescription.MaxLength);

    private async Task LoadAsync()
    {
        ErrorMessage = null;
        IsLoading = true;
        try
        {
            var current = await _client.Ports.GetDescriptionAsync(_portId).ConfigureAwait(true);
            _original = current.Text?.Trim() ?? string.Empty;
            Description = _original;
            IsAwaitingPoll = current.IsAwaitingPoll;
            Errors.Clear();
            IsLoaded = true;
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not read a port's description");
            ErrorMessage = Explain(ex);
        }
        finally
        {
            IsLoading = false;
        }

        if (IsLoaded)
        {
            Loaded?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (!HasUnsavedChanges)
        {
            // Sending it back would stop LibreNMS updating it from the device, which nobody asked for.
            Finished?.Invoke(this, null);
            return;
        }

        if (!Errors.Submit())
        {
            Invalid?.Invoke(this, EventArgs.Empty);
            return;
        }

        IsSaving = true;
        PortDescriptionEdit? saved = null;
        try
        {
            var text = Description.Trim();
            if (text.Length > 0)
            {
                await _client.Ports.SetDescriptionAsync(_portId, text).ConfigureAwait(true);
                saved = new(text);
            }
            else
            {
                await _client.Ports.ClearDescriptionAsync(_portId).ConfigureAwait(true);
                saved = new((string?)null);
            }
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not change a port's description");
            ErrorMessage = Explain(ex);
        }
        finally
        {
            IsSaving = false;
        }

        if (saved is not null)
        {
            Finished?.Invoke(this, saved);
        }
    }

    private static string Explain(LibreNmsApiException ex)
        => PortDescription.IsPortUnavailable(ex) ? "LibreNMS can't find this port. It may have been removed, or your account may not be allowed to see it."
            : ex.StatusCode == HttpStatusCode.NotFound ? "Your LibreNMS server can't change port descriptions. Updating LibreNMS adds it."
            : ex.ToUserMessage();

    private void RaiseState()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(ProgressText));
        LoadCommand.RaiseCanExecuteChanged();
        SaveCommand.RaiseCanExecuteChanged();
    }
}
