using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #678: Newer / Older cursor paging capped at 1,000 pages,
/// hiding total message counts when no time filter is active, compact level
/// tag labels and severity flags, and Live / Paused cadence formatting.
/// </summary>
public sealed class GraylogPagingAndTagsTests
{
    [Fact]
    public async Task Cursor_paging_caps_page_count_at_1000_and_uses_newer_older()
    {
        var fixture = new Fixture(totalResults: 12_480_301, returnedPerCall: 50);
        fixture.ViewModel.EnsureLoaded();
        await fixture.WaitForLoadAsync();

        Assert.Equal(GraylogMessagesViewModel.MaxPageNumber, fixture.ViewModel.PageCount);
        Assert.False(fixture.ViewModel.NewerPageCommand.CanExecute(null));
        Assert.True(fixture.ViewModel.OlderPageCommand.CanExecute(null));

        // Step to Older -> page 2, Newer becomes enabled and Live pauses on older messages.
        fixture.ViewModel.AutoUpdate = true;
        Assert.True(fixture.ViewModel.IsActivelyLive);
        Assert.False(fixture.ViewModel.IsLivePausedOnOlder);

        fixture.ViewModel.OlderPageCommand.Execute(null);
        await fixture.WaitForLoadAsync();
        Assert.Equal(2, fixture.ViewModel.Page);
        Assert.False(fixture.ViewModel.IsActivelyLive);
        Assert.True(fixture.ViewModel.IsLivePausedOnOlder);
        Assert.True(fixture.ViewModel.NewerPageCommand.CanExecute(null));
        Assert.Contains("51", fixture.ViewModel.PageSummaryText);
        Assert.Contains("100", fixture.ViewModel.PageSummaryText);

        // Step back to Newer -> page 1, actively live again.
        fixture.ViewModel.NewerPageCommand.Execute(null);
        await fixture.WaitForLoadAsync();
        Assert.Equal(1, fixture.ViewModel.Page);
        Assert.True(fixture.ViewModel.IsActivelyLive);
        Assert.False(fixture.ViewModel.IsLivePausedOnOlder);
        Assert.False(fixture.ViewModel.NewerPageCommand.CanExecute(null));
    }

    [Fact]
    public async Task Hides_total_count_when_no_time_filter_is_selected()
    {
        var fixture = new Fixture(totalResults: 12_480_301, returnedPerCall: 50);
        fixture.ViewModel.EnsureLoaded();
        await fixture.WaitForLoadAsync();

        // Find the "All time" (Seconds == 0) option and a bounded time range option.
        var allTime = Assert.Single(fixture.ViewModel.RangeOptions, r => r.Seconds == 0);
        var bounded = fixture.ViewModel.RangeOptions.First(r => r.Seconds > 0);

        // With bounded time range -> total is shown in subtitle and summary.
        fixture.ViewModel.SelectedRange = bounded;
        await fixture.WaitForLoadAsync();
        Assert.True(fixture.ViewModel.HasTimeFilter);
        Assert.Contains("million", fixture.ViewModel.SubtitleText);
        Assert.Contains("Showing newest 50 of", fixture.ViewModel.PageSummaryText);

        // With no time filter (All time) -> total is hidden in both subtitle and summary.
        fixture.ViewModel.SelectedRange = allTime;
        await fixture.WaitForLoadAsync();
        Assert.False(fixture.ViewModel.HasTimeFilter);
        Assert.Equal("All time · newest first", fixture.ViewModel.SubtitleText);
        Assert.Equal("Showing newest 50", fixture.ViewModel.PageSummaryText);
        Assert.DoesNotContain("12", fixture.ViewModel.PageSummaryText);
        Assert.DoesNotContain("12", fixture.ViewModel.SubtitleText);

        // On page 2 with no time filter -> range without total.
        fixture.ViewModel.OlderPageCommand.Execute(null);
        await fixture.WaitForLoadAsync();
        Assert.Equal("Showing 51–100", fixture.ViewModel.PageSummaryText);
    }

    [Theory]
    [InlineData(0, "Emerg", true, false)]
    [InlineData(1, "Alert", true, false)]
    [InlineData(2, "Crit", true, false)]
    [InlineData(3, "Err", true, false)]
    [InlineData(4, "Warn", false, true)]
    [InlineData(5, "Notice", false, false)]
    [InlineData(6, "Info", false, false)]
    [InlineData(7, "Debug", false, false)]
    [InlineData(null, "Info", false, false)]
    public void Level_tag_text_and_severity_flags_map_cleanly(int? level, string expectedTag, bool expectedCritical, bool expectedWarning)
    {
        var fields = new Dictionary<string, JsonElement>
        {
            ["source"] = JsonSerializer.SerializeToElement("core-sw-01.example.net"),
            ["message"] = JsonSerializer.SerializeToElement("Interface Gi1/0/1 changed state"),
        };
        if (level is { } l)
        {
            fields["level"] = JsonSerializer.SerializeToElement(l);
        }

        var item = new GraylogMessageItemViewModel(
            new GraylogMessageEnvelope { Message = new GraylogMessage(fields) },
            TimeZoneInfo.Utc,
            v => (v ?? string.Empty, null));

        Assert.Equal(expectedTag, item.LevelTagText);
        Assert.Equal(expectedCritical, item.IsCriticalLevel);
        Assert.Equal(expectedWarning, item.IsWarningLevel);
    }

    [Fact]
    public void Auto_update_toggle_and_compact_interval_text_stay_in_sync()
    {
        var fixture = new Fixture(totalResults: 10, returnedPerCall: 10);
        var vm = fixture.ViewModel;

        vm.AutoUpdate = true;
        Assert.False(vm.IsPaused);
        vm.IsPaused = true;
        Assert.False(vm.AutoUpdate);
        Assert.True(vm.IsPaused);

        vm.SelectedAutoUpdateInterval = GraylogIntervalOption.All[0]; // 10 s
        Assert.Equal("every 10 s", vm.AutoUpdateIntervalShortText);
        vm.SelectedAutoUpdateInterval = GraylogIntervalOption.All[2]; // 60 s
        Assert.Equal("every 1 min", vm.AutoUpdateIntervalShortText);
        vm.SelectedAutoUpdateInterval = GraylogIntervalOption.All[3]; // 300 s
        Assert.Equal("every 5 min", vm.AutoUpdateIntervalShortText);
    }

    [Fact]
    public async Task An_empty_device_search_names_its_filters_and_can_clear_them()
    {
        var fixture = new Fixture(totalResults: 0, returnedPerCall: 0, deviceId: 7);
        var graylog = fixture.ViewModel;
        graylog.EnsureLoaded();
        await fixture.WaitForLoadAsync();

        // The starting level is a filter too, though nobody chose it here (#690).
        Assert.True(graylog.ShowEmptyMessage);
        Assert.Equal("No messages match your filters", graylog.EmptyTitle);
        Assert.Equal("Filters: level (7) Debug", graylog.EmptyHint);

        graylog.SearchText = "link flap";
        await fixture.WaitForLoadAsync();
        Assert.Equal("Filters: search \u201Clink flap\u201D · level (7) Debug", graylog.EmptyHint);
        Assert.Equal("Clear filters", graylog.EmptyAction);

        graylog.ClearFiltersCommand.Execute(null);
        await fixture.WaitForLoadAsync();
        Assert.Null(graylog.SelectedLevel.Level);
        Assert.Equal("No Graylog messages", graylog.EmptyTitle);
        Assert.Equal("Graylog has no messages for this device.", graylog.EmptyHint);
        Assert.Null(graylog.EmptyAction);
    }

    private sealed class Fixture
    {
        private readonly AppSettings _settings = new();
        private TaskCompletionSource<bool> _loadDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GraylogMessagesViewModel ViewModel { get; }

        public Fixture(long totalResults, int returnedPerCall, int? deviceId = null)
        {
            var graylog = Proxy<IGraylogApi>((method, args) => method.Name switch
            {
                "get_IsConfigured" => true,
                nameof(IGraylogApi.GetStreamsAsync) => Task.FromResult<IReadOnlyList<GraylogStream>>(Array.Empty<GraylogStream>()),
                nameof(IGraylogApi.SearchAsync) => BuildSearchResult(totalResults, returnedPerCall),
                _ => null,
            });
            var client = Proxy<ILibreNmsClient>((_, _) => null);
            var cache = Proxy<IDeviceCache>((_, _) => null);
            var settings = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? _settings : null);

            ViewModel = deviceId is { } id
                ? GraylogMessagesViewModel.ForDevice(id, () => new Device { DeviceId = id, Hostname = "198.51.100.14" }, graylog, client, cache, settings, null!, NullLogger.Instance, default)
                : GraylogMessagesViewModel.ForFleet(graylog, client, cache, settings, null!, NullLogger.Instance);
            ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GraylogMessagesViewModel.IsLoading) && !ViewModel.IsLoading)
                {
                    _loadDone.TrySetResult(true);
                }
            };
        }

        public Task WaitForLoadAsync()
        {
            if (_loadDone.Task.IsCompleted)
            {
                _loadDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return Task.CompletedTask;
            }

            return WaitInternalAsync();
        }

        private async Task WaitInternalAsync()
        {
            await _loadDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            _loadDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private static Task<GraylogSearchResult> BuildSearchResult(long totalResults, int count)
        {
            var list = new List<GraylogMessageEnvelope>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(new GraylogMessageEnvelope
                {
                    Message = new GraylogMessage(new Dictionary<string, JsonElement>
                    {
                        ["_id"] = JsonSerializer.SerializeToElement($"msg-{i}"),
                        ["timestamp"] = JsonSerializer.SerializeToElement("2026-11-30T00:54:12.000Z"),
                        ["source"] = JsonSerializer.SerializeToElement("core-sw-01.example.net"),
                        ["message"] = JsonSerializer.SerializeToElement($"Sample message {i}"),
                        ["level"] = JsonSerializer.SerializeToElement(i % 8),
                    }),
                });
            }

            return Task.FromResult(new GraylogSearchResult
            {
                TotalResults = totalResults,
                Messages = list,
            });
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
