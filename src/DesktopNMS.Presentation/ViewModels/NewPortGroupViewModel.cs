using System.Collections;
using System.ComponentModel;
using DesktopNMS.Core.Api;
using DesktopNMS.Infrastructure;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>The "New port group" dialog (#837). LibreNMS makes it empty; its ports are added afterwards.</summary>
public sealed class NewPortGroupViewModel : ObservableObject, IUnsavedChanges, IChecksFields
{
    private readonly ILibreNmsClient _client;
    private readonly ILogger<NewPortGroupViewModel> _logger;

    private string _name = string.Empty;
    private string _description = string.Empty;
    private string? _errorMessage;
    private bool _isSaving;

    public NewPortGroupViewModel(ILibreNmsClient client, ILogger<NewPortGroupViewModel> logger)
    {
        _client = client;
        _logger = logger;
        Errors = new FieldErrors((nameof(Name), () => string.IsNullOrWhiteSpace(Name) ? "Enter a name." : null));
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsSaving);
    }

    /// <summary>The group was created: its name.</summary>
    public event EventHandler<string>? Created;

    /// <summary>Create was pressed with something wrong, which the view moves to.</summary>
    public event EventHandler? Invalid;

    public FieldErrors Errors { get; }

    bool INotifyDataErrorInfo.HasErrors => Errors.Any;

    event EventHandler<DataErrorsChangedEventArgs>? INotifyDataErrorInfo.ErrorsChanged
    {
        add => Errors.Changed += value;
        remove => Errors.Changed -= value;
    }

    IEnumerable INotifyDataErrorInfo.GetErrors(string? propertyName) => Errors.Get(propertyName);

    public AsyncRelayCommand SaveCommand { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                Errors.Edited(nameof(Name));
            }
        }
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value ?? string.Empty);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _errorMessage is not null;

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                SaveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Off during a save: what's typed meanwhile wouldn't be in it.</summary>
    public bool CanEdit => !IsSaving;

    public bool HasUnsavedChanges => Name.Length > 0 || Description.Length > 0;

    public string UnsavedChangesSubject => Name;

    private async Task SaveAsync()
    {
        ErrorMessage = null;
        if (!Errors.Submit())
        {
            Invalid?.Invoke(this, EventArgs.Empty);
            return;
        }

        IsSaving = true;
        try
        {
            var name = Name.Trim();
            await _client.PortGroups.CreateAsync(name, Description.Trim() is { Length: > 0 } description ? description : null).ConfigureAwait(true);
            Created?.Invoke(this, name);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not create a port group");
            ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            IsSaving = false;
        }
    }
}
