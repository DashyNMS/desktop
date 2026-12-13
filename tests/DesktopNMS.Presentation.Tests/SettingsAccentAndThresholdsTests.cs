using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Graylog;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Updates;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #681: WCAG AA button-fill contrast guarantee for every
/// preset swatch and custom accent colour, swatch selection sync, and live
/// Health threshold header summaries.
/// </summary>
public sealed class SettingsAccentAndThresholdsTests
{
    [Theory]
    [InlineData("#3B82F6")]
    [InlineData("#6366F1")]
    [InlineData("#14B8A6")]
    [InlineData("#F59E0B")]
    [InlineData("#FFFFFF")]
    [InlineData("#FFFF00")]
    [InlineData("#00FF00")]
    [InlineData("#11141A")]
    public void Every_accent_colour_yields_wcag_aa_button_fill_against_white(string hex)
    {
        var fill = AccentContrast.EnsureButtonFillHex(hex);
        var ratio = AccentContrast.ContrastRatioWithWhite(fill);

        Assert.True(ratio >= AccentContrast.MinimumAaContrast,
            $"Expected contrast >= {AccentContrast.MinimumAaContrast} for accent {hex} (fill {fill}), got {ratio:0.00}:1.");
    }

    [Fact]
    public void Default_blue_accent_darkens_to_curated_aa_fill_and_swatches_sync_selection()
    {
        var dialog = CreateDialog(new AppSettings { AccentColor = "#3B82F6" });

        Assert.Equal("#2563EB", dialog.AccentButtonFillHex);
        Assert.True(dialog.AccentWasDarkened);
        Assert.True(dialog.AccentButtonContrastRatio >= 5.1);
        Assert.Contains("AA", dialog.AccentContrastBadgeText);
        Assert.True(dialog.AccentSwatches.First(s => s.Hex == "#3B82F6").IsSelected);

        var emerald = dialog.AccentSwatches.First(s => s.Name == "Emerald");
        dialog.SelectAccentSwatchCommand.Execute(emerald);
        Assert.Equal(emerald.Hex, dialog.AccentColorHex);
        Assert.True(emerald.IsSelected);
        Assert.False(dialog.AccentSwatches.First(s => s.Hex == "#3B82F6").IsSelected);
        Assert.True(dialog.AccentButtonContrastRatio >= AccentContrast.MinimumAaContrast);

        // Light presets use dark checkmark glyphs so selection stays readable.
        var amber = dialog.AccentSwatches.First(s => s.Name == "Amber");
        Assert.Equal("#11141A", amber.CheckmarkForegroundHex);
        Assert.Contains("button fill", amber.ToolTipText);
    }

    [Fact]
    public void Health_threshold_summaries_reflect_values_and_update_live()
    {
        var dialog = CreateDialog(new AppSettings());

        Assert.Contains("dBm", dialog.DbmThresholdSummary);
        Assert.Contains("Warn", dialog.SignalThresholdSummary);
        Assert.Contains("°C", dialog.TemperatureThresholdSummary);
        Assert.Contains("RPM", dialog.FanSpeedThresholdSummary);

        dialog.DbmWarningThreshold = -18;
        dialog.DbmCriticalThreshold = -24;
        Assert.Equal("Warn ≤ -18 · Crit ≤ -24 dBm", dialog.DbmThresholdSummary);

        dialog.TemperatureHighWarning = 65;
        Assert.Contains("65", dialog.TemperatureThresholdSummary);
    }

    private static SettingsViewModel CreateDialog(AppSettings current)
    {
        var store = new MemorySettingsStore(current);
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>();
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var updates = Proxy<IUpdateCheckService>((method, _) =>
            method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult<UpdateCheckResult?>(null) : null);
        var intelligence = new IntelligenceViewModel(
            Proxy<IChatGptCredentialStore>(),
            null!,
            session,
            Proxy<IWindowService>(),
            devices,
            client,
            store,
            new AlertMonitor(client, null!, store, null!, devices, NullLogger<AlertMonitor>.Instance),
            Proxy<IIntelligenceChatStore>(),
            NullLogger<IntelligenceViewModel>.Instance);

        return new SettingsViewModel(
            store,
            Proxy<IStartupRegistration>(),
            Proxy<IAlertNotificationService>(),
            updates,
            Proxy<IWindowService>(),
            session,
            client,
            Proxy<IUnimusApi>(),
            Proxy<IUnimusTokenProtector>(),
            Proxy<IUnimusDeviceResolver>(),
            Proxy<IGraylogApi>(),
            Proxy<IGraylogPasswordProtector>(),
            Proxy<ICustomMapStore>(),
            intelligence);
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        public MemorySettingsStore(AppSettings current) => Current = current;
        public AppSettings Current { get; private set; }
        public AppSettings Load() => Current;
        public event EventHandler<AppSettings>? Changed;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly() { }
        public void Replace(AppSettings settings) { Current = settings; Changed?.Invoke(this, Current); }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (Handler?.Invoke(method!, args) is { } answer) return answer;
            var type = method!.ReturnType;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var arg = type.GetGenericArguments()[0];
                var defaultVal = arg.IsValueType ? Activator.CreateInstance(arg) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(arg).Invoke(null, new[] { defaultVal });
            }

            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
