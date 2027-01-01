using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace DesktopNMS.Infrastructure;

/// <summary>A form whose fields say what's wrong with them underneath (#43).</summary>
public interface IChecksFields : INotifyDataErrorInfo
{
    FieldErrors Errors { get; }
}

/// <summary>
/// Decides when a form's field errors show (#43): on leaving a field that was
/// changed, or for every field when the form is submitted - never while the
/// first attempt is still being typed. Once shown, an error clears as soon as
/// the field is right.
/// </summary>
public sealed class FieldErrors
{
    private readonly (string Field, Func<string?> Check)[] _rules;
    private readonly HashSet<string> _edited = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _shown = new(StringComparer.Ordinal);

    /// <param name="rules">Each field's property name, and what's wrong with its value now or null. A field that isn't in use has nothing wrong with it.</param>
    public FieldErrors(params (string Field, Func<string?> Check)[] rules)
    {
        _rules = rules;
    }

    public event EventHandler<DataErrorsChangedEventArgs>? Changed;

    public bool Any => _shown.Count > 0;

    /// <summary>What's shown for a field, as <see cref="INotifyDataErrorInfo.GetErrors"/> wants it.</summary>
    public IEnumerable Get(string? field)
        => field is not null && _shown.TryGetValue(field, out var error) ? new[] { error } : Array.Empty<string>();

    /// <summary>A value changed: clears or rewords what's already shown, for this field and any that depend on it.</summary>
    public void Edited(string field)
    {
        _edited.Add(field);
        foreach (var (name, check) in _rules)
        {
            if (_shown.ContainsKey(name))
            {
                Set(name, check());
            }
        }
    }

    /// <summary>The user moved on from a field. One they only passed through isn't marked.</summary>
    public void Leave(string field)
    {
        if (_edited.Contains(field))
        {
            Set(field, _rules.FirstOrDefault(r => r.Field == field).Check?.Invoke());
        }
    }

    /// <summary>Marks every problem. True when there are none.</summary>
    public bool Submit()
    {
        foreach (var (name, check) in _rules)
        {
            Set(name, check());
        }

        return !Any;
    }

    /// <summary>Starts over, for a form put back to its saved values.</summary>
    public void Clear()
    {
        _edited.Clear();
        foreach (var name in _shown.Keys.ToList())
        {
            Set(name, null);
        }
    }

    private void Set(string field, string? error)
    {
        var was = _shown.GetValueOrDefault(field);
        if (was == error)
        {
            return;
        }

        if (error is null)
        {
            _shown.Remove(field);
        }
        else
        {
            _shown[field] = error;
        }

        Changed?.Invoke(this, new DataErrorsChangedEventArgs(field));
    }
}
