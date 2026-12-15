using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Graphs kept for revisiting (#749), keyed by Core's GraphImageKey.</summary>
public sealed class GraphImageCacheTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

    private static GraphImageRequest Hour(int hoursBack, GraphComparison comparison = GraphComparison.None)
        => new(GraphTarget.Device(7, "device_bits"), GraphTimeRange.Between(Noon.AddHours(-hoursBack - 1), Noon.AddHours(-hoursBack)), 600, 200, Comparison: comparison);

    [Fact]
    public async Task A_fixed_window_is_fetched_once_and_its_comparison_separately()
    {
        var (client, requests) = Client();
        var cache = new GraphImageCache();

        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(1, GraphComparison.PreviousPeriod));

        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task A_preset_follows_now_so_it_is_fetched_each_time()
    {
        var (client, requests) = Client();
        var cache = new GraphImageCache();
        var preset = new GraphImageRequest(GraphTarget.Device(7, "device_bits"), GraphTimeRange.LastDay, 600, 200);

        await cache.GetAsync(client, preset);
        await cache.GetAsync(client, preset);

        Assert.Equal(2, requests.Count);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task The_oldest_window_goes_beyond_its_capacity()
    {
        var (client, requests) = Client();
        var cache = new GraphImageCache(capacity: 2);

        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(2));
        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(3));
        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(2));

        // Hour 1 was used most recently when hour 3 came, so hour 2 went.
        Assert.Equal(4, requests.Count);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public async Task Without_a_connection_nothing_is_kept()
    {
        var (client, requests) = Client(connected: false);
        var cache = new GraphImageCache();

        await cache.GetAsync(client, Hour(1));
        await cache.GetAsync(client, Hour(1));

        Assert.Equal(2, requests.Count);
    }

    private static (ILibreNmsClient Client, List<GraphImageRequest> Requests) Client(bool connected = true)
    {
        var requests = new List<GraphImageRequest>();
        var graphs = Proxy<IGraphsApi>((method, args) =>
        {
            var request = (GraphImageRequest)args![0]!;
            requests.Add(request);
            return Task.FromResult(new GraphImage(request, "<svg/>", request.Range, null));
        });
        var connection = connected ? new LibreNmsConnection(new Uri("https://nms.example.net/"), "token") : null;
        return (Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Graphs" ? graphs : connection), requests);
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
