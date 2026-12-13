# Manage alert rules

Alert rules belong to LibreNMS and affect everyone using the server. Use local [notification settings](notifications.md) if you only want fewer popups on this computer.

![Alert rules with plain-language conditions, targets and templates](../../screenshots/alert-rules.png)

## Review an existing rule

1. Open **Rules** under **Alerts** in the sidebar. The header counts the rules and how many are on and off. Use the **Critical**, **Warning** and **Ok** chips or search by name, condition, severity, notes or target.
2. Read the rule in the list. Under its name, its condition is written in words, such as "Port usage ≥ 80%". To see the SQL LibreNMS runs, point at the row and choose **View query**. **Applies to**, **Template**, **Firing** and **Status** show where it applies, how it notifies, how many alerts it has firing now and whether it is on. Choose a **Firing** count to see those alerts.
3. Choose **Export** in the page header to copy or save the visible rules as CSV.
4. Choose the pencil (**Edit rule**) to inspect its full definition.
5. Check which devices, groups or locations it covers before changing it.

Your LibreNMS permissions determine which create, edit and delete actions are available. To edit alert templates or see which rules use a template, open **Templates** under **Alerts** in the sidebar.

## Review and edit alert templates

Templates decide what an alert's notification says.

1. Open **Templates** under **Alerts** in the sidebar. Every template is listed on the left with how many rules use it. Search by name, title, body or rule.
2. Choose a template to see its titles, its body as written and its **Attached rules**, most severe first. Type in **Filter rules** to find a rule by name or severity.
3. Choose **Edit** to change it, or **New template** in the page header to add one.
4. In the editor, write the body on the left. To add a value such as the hostname or rule name, put the caret where it belongs and choose it under **Insert a variable**.
5. Check **Preview**, which shows the template with sample values. LibreNMS runs `@if` and `@foreach` lines only when it sends an alert, so the preview leaves them out.
6. Tick the rules that should use the template under **Attached rules**, then choose **Save**.

Rules that no other template claims use the **Default Alert Template**.

## Create or adapt a rule

1. Choose **New rule** in the page header, or the copy button (**Duplicate rule**) on a suitable existing rule.
2. Give it a name that describes the fault an operator should investigate.
3. Build its conditions on the left of the editor. **AND** requires the conditions in a group to match together; **OR** allows alternatives.
4. Check **Applies to** on the right so the rule covers the intended equipment.
5. On LibreNMS 26.10 and later, turn on **Notify per entity** if you want separate alerts for each matching port, sensor or core, then set **Max entities** if needed.
6. Review the severity and template, then choose **Save**.
7. Reopen the rule and check the saved definition. Review its alerts after LibreNMS has evaluated it.

If you press Esc or choose **Cancel** with unsaved changes, DashyNMS asks before discarding them: **Keep editing** returns to the rule, **Discard changes** closes it. The template, device group, location and neighbourhood editors ask the same way.

Importing conditions from another rule replaces the condition tree. Review the imported conditions alongside the target and other settings before saving.

If a rule tests columns that LibreNMS 26.10 or 26.11 has removed, DashyNMS flags it with a **Review** badge and lists the affected columns in the editor. DashyNMS never rewrites a rule's conditions or custom SQL for you.

If the editor cannot read stored conditions, it shows them as stored and preserves them. Use LibreNMS's web interface for that rule, or deliberately replace its conditions through the import option.

## Enable, disable or delete rules

To turn one rule on or off, open its **More actions** menu (**…**) and choose **Enable rule** or **Disable rule**. To change several, select them and choose **Enable** or **Disable** in the bar above the list. Check every selected row before applying a bulk action. Disabling a rule affects server alerting, rather than just notifications on your desktop.

To delete a rule, open **More actions** and choose **Delete rule…**, then confirm. Deleting can't be undone.

For a planned outage limited to particular devices, [schedule maintenance](maintenance.md) rather than disabling a rule that also protects other equipment.

## Use advanced SQL only when needed

The advanced editor can use a custom query instead of SQL derived from the main conditions. This changes how LibreNMS evaluates the rule. Keep that work with someone who understands the database and review the target and query together before saving.
