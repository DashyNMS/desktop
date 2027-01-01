using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One AND/OR group in the rule builder's condition tree (issue #22) - the
/// same "Add rule / Add group" nesting LibreNMS's own jQuery QueryBuilder
/// editor offers. <see cref="Children"/> mixes <see cref="RuleConditionRowViewModel"/>
/// leaves and nested groups; the view picks a template per type.
/// </summary>
public sealed class RuleConditionGroupViewModel : ObservableObject
{
    private readonly RuleConditionGroupViewModel? _parent;
    private readonly bool _forDeviceGroup;
    private string _condition = "AND";

    /// <param name="parent">The group this one sits in, null for the root.</param>
    /// <param name="forDeviceGroup">On the root, that the tree picks a device group's members (#116) rather than raising alerts, which decides the fields on offer.</param>
    public RuleConditionGroupViewModel(RuleConditionGroupViewModel? parent = null, bool forDeviceGroup = false)
    {
        _parent = parent;
        _forDeviceGroup = parent?._forDeviceGroup ?? forDeviceGroup;
        Children = new ObservableCollection<object>();

        AddRuleCommand = new RelayCommand(() => Children.Add(NewRow()));
        AddGroupCommand = new RelayCommand(() =>
        {
            var group = new RuleConditionGroupViewModel(this);
            group.Children.Add(group.NewRow());
            Children.Add(group);
        });
        RemoveCommand = new RelayCommand(() => _parent?.RemoveChild(this), () => _parent is not null);
    }

    /// <summary>Builds a tree from a stored builder node; a leaf handed in is wrapped in an AND group.</summary>
    public static RuleConditionGroupViewModel FromNode(AlertConditionNode node, RuleConditionGroupViewModel? parent = null)
    {
        var group = new RuleConditionGroupViewModel(parent);
        group.ReplaceWith(node);
        return group;
    }

    /// <summary>Replaces everything below this group with <paramref name="node"/>'s tree - the import commands' entry point on the root.</summary>
    public void ReplaceWith(AlertConditionNode node)
    {
        Children.Clear();

        if (!node.IsGroup)
        {
            Condition = "AND";
            Children.Add(RuleConditionRowViewModel.FromNode(node, RemoveChild, _forDeviceGroup));
            return;
        }

        Condition = string.Equals(node.Condition, "OR", StringComparison.OrdinalIgnoreCase) ? "OR" : "AND";

        foreach (var child in node.Rules!)
        {
            Children.Add(child.IsGroup
                ? FromNode(child, this)
                : RuleConditionRowViewModel.FromNode(child, RemoveChild, _forDeviceGroup));
        }

        if (Children.Count == 0)
        {
            Children.Add(NewRow());
        }
    }

    public ObservableCollection<object> Children { get; }

    public bool IsRoot => _parent is null;

    public RuleConditionGroupViewModel? Parent => _parent;

    /// <summary>True if <paramref name="group"/> is this group or any ancestor of it - a group can't be dropped inside itself.</summary>
    public bool IsWithin(RuleConditionGroupViewModel group)
    {
        for (var current = this; current is not null; current = current._parent)
        {
            if (ReferenceEquals(current, group))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The group directly containing <paramref name="child"/>, searching this subtree.</summary>
    public RuleConditionGroupViewModel? FindOwner(object child)
    {
        if (Children.Contains(child))
        {
            return this;
        }

        foreach (var nested in Children.OfType<RuleConditionGroupViewModel>())
        {
            var owner = nested.FindOwner(child);
            if (owner is not null)
            {
                return owner;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds a child (row or nested group) belonging to this group from a
    /// node - used by drag-to-reorder, which moves a child by rebuilding it
    /// in its new group so its remove callback and parent link are right.
    /// </summary>
    public object Adopt(AlertConditionNode node) => node.IsGroup
        ? FromNode(node, this)
        : RuleConditionRowViewModel.FromNode(node, RemoveChild, _forDeviceGroup);

    /// <summary>
    /// Removes a child for a move - unlike <see cref="RemoveChild"/> there is
    /// no keep-one-row guard on the root (the caller has already checked the
    /// move leaves it non-empty), but an emptied sub-group is still pruned.
    /// </summary>
    public void Detach(object child)
    {
        Children.Remove(child);

        if (Children.Count == 0 && _parent is not null)
        {
            _parent.Detach(this);
        }
    }

    /// <summary>
    /// Drag-to-reorder, called on the root: moves <paramref name="dragged"/> (a row or a group)
    /// next to <paramref name="target"/> - after it when <paramref name="placeAfter"/>,
    /// otherwise before - or, when <paramref name="target"/> is a group and
    /// <paramref name="intoGroup"/> is set, to the top of that group. The
    /// moved item is rebuilt in its new group (see
    /// <see cref="Adopt"/>) rather than re-parented.
    /// Returns false for a no-op or an illegal move (a group into itself, or
    /// one that would leave the root empty).
    /// </summary>
    public bool Move(object dragged, object target, bool placeAfter, bool intoGroup)
    {
        if (ReferenceEquals(dragged, target))
        {
            return false;
        }

        var source = FindOwner(dragged);
        if (source is null)
        {
            return false;
        }

        RuleConditionGroupViewModel destination;
        int index;

        if (intoGroup && target is RuleConditionGroupViewModel targetGroup)
        {
            destination = targetGroup;
            index = 0;
        }
        else
        {
            var owner = FindOwner(target);
            if (owner is null)
            {
                return false;
            }

            destination = owner;
            index = owner.Children.IndexOf(target) + (placeAfter ? 1 : 0);
        }

        if (dragged is RuleConditionGroupViewModel draggedGroup && destination.IsWithin(draggedGroup))
        {
            return false;
        }

        // Moving the root's only child somewhere else would empty the root;
        // reordering a group's only child within itself is a no-op (and
        // Detach would prune the group out from under the insert).
        if (source.Children.Count == 1 && (source.IsRoot || ReferenceEquals(destination, source)))
        {
            return false;
        }

        var node = dragged switch
        {
            RuleConditionRowViewModel row => row.ToNode(),
            RuleConditionGroupViewModel group => group.ToNode(),
            _ => null,
        };

        if (node is null)
        {
            return false;
        }

        // Removing first shifts later indexes in the same group down by one.
        if (ReferenceEquals(source, destination) && source.Children.IndexOf(dragged) < index)
        {
            index--;
        }

        source.Detach(dragged);

        // Detach may have pruned an emptied sub-group that was the destination.
        if (!destination.IsRoot && FindOwner(destination) is null)
        {
            return false;
        }

        index = Math.Clamp(index, 0, destination.Children.Count);
        destination.Children.Insert(index, destination.Adopt(node));
        return true;
    }

    /// <summary>Every condition in this subtree, however deeply nested.</summary>
    public IEnumerable<RuleConditionRowViewModel> Rows() => Children.SelectMany(child => child switch
    {
        RuleConditionRowViewModel row => [row],
        RuleConditionGroupViewModel group => group.Rows(),
        _ => Enumerable.Empty<RuleConditionRowViewModel>(),
    });

    /// <summary>
    /// A unique RadioButton GroupName per group, so each nested group's
    /// AND/OR pair toggles independently - WPF links every RadioButton in a
    /// window that shares a GroupName, which with nesting would otherwise
    /// make choosing OR on a sub-group un-tick AND on the root.
    /// </summary>
    public string RadioGroupName { get; } = Guid.NewGuid().ToString("N");

    /// <summary>"AND" or "OR".</summary>
    public string Condition
    {
        get => _condition;
        set
        {
            if (SetProperty(ref _condition, value))
            {
                OnPropertyChanged(nameof(IsAnd));
                OnPropertyChanged(nameof(IsOr));
            }
        }
    }

    public bool IsAnd
    {
        get => Condition == "AND";
        set { if (value) Condition = "AND"; }
    }

    public bool IsOr
    {
        get => Condition == "OR";
        set { if (value) Condition = "OR"; }
    }

    public RelayCommand AddRuleCommand { get; }

    public RelayCommand AddGroupCommand { get; }

    /// <summary>Removes this group from its parent; disabled on the root.</summary>
    public RelayCommand RemoveCommand { get; }

    public AlertConditionNode ToNode() => new()
    {
        Condition = Condition,
        Rules = Children.Select(c => c switch
        {
            RuleConditionRowViewModel row => row.ToNode(),
            RuleConditionGroupViewModel group => group.ToNode(),
            _ => throw new InvalidOperationException($"Unexpected condition child {c.GetType().Name}"),
        }).ToList(),
        Valid = true,
    };

    private RuleConditionRowViewModel NewRow() => new(RemoveChild, _forDeviceGroup);

    private void RemoveChild(object child)
    {
        // The root always keeps at least one row so there's something to
        // edit; an emptied sub-group is just removed along with its last
        // member, the same as LibreNMS's own builder behaves.
        if (IsRoot && Children.Count <= 1)
        {
            return;
        }

        Children.Remove(child);

        if (Children.Count == 0)
        {
            _parent?.RemoveChild(this);
        }
    }
}
