using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>What Groups' and Locations' More menus share (#838): Schedule maintenance, and when it's off.</summary>
internal static class MaintenanceMenu
{
    public static void Check(Control actions, object item, string moreName, ApiPermission permission, Action<int?> setCount, string emptyReason, string[] headers)
    {
        var permissions = new ApiPermissions();
        var before = PermissionGate.Source;
        PermissionGate.Source = permissions;
        var window = new Window { Content = actions, Width = 300, Height = 200 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var more = actions.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == moreName);
            var menu = Assert.IsType<MenuFlyout>(more.Flyout);

            MenuItem Open()
            {
                menu.Hide();
                Dispatcher.UIThread.RunJobs();
                menu.ShowAt(more);
                Dispatcher.UIThread.RunJobs();
                var items = menu.Items.OfType<MenuItem>().ToList();
                Assert.Equal(headers, items.Select(i => i.Header));
                Assert.Same(item, items[0].DataContext);
                return items[0];
            }

            Assert.True(Open().IsEffectivelyEnabled);

            setCount(0);
            var empty = Open();
            Assert.False(empty.IsEffectivelyEnabled);
            Assert.Equal(emptyReason, ToolTip.GetTip(empty));
            Assert.Equal(emptyReason, AutomationProperties.GetHelpText(empty));

            setCount(2);
            Assert.True(Open().IsEffectivelyEnabled);

            var url = permission == ApiPermission.EditGroups ? "devicegroups/1/maintenance" : "locations/1/maintenance";
            Assert.True(permissions.Learn(HttpMethod.Post, url, new LibreNmsApiException("refused", HttpStatusCode.Forbidden, "This action is unauthorized.")));
            var refused = Open();
            Assert.False(refused.IsEffectivelyEnabled);
            Assert.Equal(permissions.Reason(permission), ToolTip.GetTip(refused));
            menu.Hide();
        }
        finally
        {
            window.Close();
            PermissionGate.Source = before;
        }
    }
}
