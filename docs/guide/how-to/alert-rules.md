# Manage alert rules

Alert rules belong to LibreNMS and affect everyone using the server. Use local [notification settings](notifications.md) if you only want fewer popups on this computer.

![Alert rules with conditions, targets and templates](../../screenshots/alert-rules.png)

## Review an existing rule

1. Open **Rules** under **Alerts** in the sidebar and search by name, severity, notes or target.
2. Read the rule's condition, target and template in the list. Use the export button on the toolbar to copy or save the visible rules as CSV.
3. Choose **Edit this rule** to inspect its full definition.
4. Check which devices, groups or locations it covers before changing it.

Your LibreNMS permissions determine which create, edit and delete actions are available. To edit alert templates or see which rules use a template, open **Templates** under **Alerts** in the sidebar.

## Create or adapt a rule

1. Choose **Add rule**, or **Duplicate this rule** on a suitable existing rule.
2. Give it a name that describes the fault an operator should investigate.
3. Build its conditions. **AND** requires the conditions in a group to match together; **OR** allows alternatives.
4. Check the target selection so the rule covers the intended equipment.
5. On LibreNMS 26.10 and later, review **Notify per entity** and **Max entities** if you want separate alerts for each matching port, sensor or core.
6. Review the severity and template, then choose **Save**.
7. Reopen the rule and check the saved definition. Review its alerts after LibreNMS has evaluated it.

If you press Esc or choose **Cancel** with unsaved changes, DashyNMS asks before discarding them: **Keep editing** returns to the rule, **Discard changes** closes it. The template, device group, location and neighbourhood editors ask the same way.

Importing conditions from another rule replaces the condition tree. Review the imported conditions alongside the target and other settings before saving.

If a rule tests columns that LibreNMS 26.10 or 26.11 has removed, DashyNMS flags it with a **Review** badge and lists the affected columns in the editor. DashyNMS never rewrites a rule's conditions or custom SQL for you.

If the editor cannot read stored conditions, it shows them as stored and preserves them. Use LibreNMS's web interface for that rule, or deliberately replace its conditions through the import option.

## Enable or disable rules

Select the intended rules and choose **Enable** or **Disable**. Check every selected row before applying a bulk action. Disabling a rule affects server alerting, rather than just notifications on your desktop.

For a planned outage limited to particular devices, [schedule maintenance](maintenance.md) rather than disabling a rule that also protects other equipment.

## Use advanced SQL only when needed

The advanced editor can use a custom query instead of SQL derived from the main conditions. This changes how LibreNMS evaluates the rule. Keep that work with someone who understands the database and review the target and query together before saving.
