using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Security;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Updates;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Settings, Graylog and Unimus, Test connection (#693): the result stays beside the button for as long as it's true.</summary>
public sealed class IntegrationTestResultTests
{
    [Fact]
    public async Task Graylog_says_how_many_streams_it_found()
    {
        using var server = new Server();
        var dialog = Dialog(server.Address);

        dialog.TestGraylogConnectionCommand.Execute(null);
        Assert.Equal(IntegrationTestState.Running, dialog.GraylogTest.State);
        server.Answer.SetResult("""{"total":2,"streams":[{"id":"a","title":"All"},{"id":"b","title":"Core"}]}""");
        await Until(() => !dialog.IsTestingGraylogConnection);

        Assert.Equal(IntegrationTestResult.Passed("Connected · 2 streams"), dialog.GraylogTest);
        Assert.False(dialog.HasUnsavedChanges);

        dialog.GraylogUsername = "someone-else";
        Assert.Equal(IntegrationTestResult.None, dialog.GraylogTest);
    }

    [Fact]
    public async Task An_answer_about_details_that_changed_meanwhile_is_not_shown()
    {
        using var server = new Server();
        var dialog = Dialog(server.Address);

        dialog.TestGraylogConnectionCommand.Execute(null);
        dialog.GraylogServer = "http://192.0.2.10";
        server.Answer.SetResult("""{"total":0,"streams":[]}""");
        await Until(() => !dialog.IsTestingGraylogConnection);

        Assert.Equal(IntegrationTestResult.None, dialog.GraylogTest);
        Assert.True(dialog.TestGraylogConnectionCommand.CanExecute(null));
    }

    [Fact]
    public void Unimus_says_what_is_missing_until_the_details_change()
    {
        var dialog = Dialog("http://192.0.2.10");
        dialog.UnimusUrl = "https://unimus.example.net";

        dialog.TestUnimusConnectionCommand.Execute(null);
        Assert.True(dialog.UnimusTest.IsFailed);
        Assert.Equal("Not connected. Enter an API token first.", dialog.UnimusTest.Announcement);

        dialog.UnimusMyDomain = "example.net";
        Assert.True(dialog.UnimusTest.IsFailed);

        dialog.UnimusTokenInput = "token";
        Assert.False(dialog.UnimusTest.HasResult);
    }

    [Fact]
    public void Reverting_clears_a_result_about_the_reverted_details()
    {
        var dialog = Dialog("http://192.0.2.10");
        dialog.UnimusUrl = "https://unimus.example.net";
        dialog.TestUnimusConnectionCommand.Execute(null);

        dialog.RevertCommand.Execute(null);

        Assert.False(dialog.UnimusTest.HasResult);
    }

    [Fact]
    public void A_certificate_accepted_during_a_test_can_be_saved()
    {
        var dialog = Dialog("https://192.0.2.10", trustCertificates: true, out var draft);
        Assert.False(dialog.SaveCommand.CanExecute(null));

        Assert.True(dialog.TryTrustCertificate("Graylog", Certificate, draft.Graylog.TrustedCertificates));

        Assert.True(dialog.HasUnsavedChanges);
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void A_certificate_turned_down_changes_nothing()
    {
        var dialog = Dialog("https://192.0.2.10", trustCertificates: false, out var draft);

        Assert.False(dialog.TryTrustCertificate("Graylog", Certificate, draft.Graylog.TrustedCertificates));

        Assert.False(dialog.HasUnsavedChanges);
    }

    private static CertificateDetails Certificate { get; } = new("logs.example.net", new string('A', 64), "CN=logs.example.net", "CN=logs.example.net",
        DateTime.UnixEpoch, DateTime.UnixEpoch.AddYears(100), System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, false);

    [Fact]
    public void Edge_is_marked_as_a_testing_channel_and_stable_as_recommended()
    {
        var dialog = Dialog("http://192.0.2.10");
        Assert.False(dialog.IsTestingUpdateChannel);
        Assert.Equal("Stable (recommended)", dialog.SelectedUpdateChannel.Label);

        var changed = new List<string?>();
        dialog.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        dialog.SelectedUpdateChannel = dialog.UpdateChannelOptions.Single(o => o.Value == UpdateChannel.Edge);

        Assert.True(dialog.IsTestingUpdateChannel);
        Assert.Contains(nameof(dialog.IsTestingUpdateChannel), changed);
        Assert.Contains("Choose Stable", dialog.UpdateChannelDescription);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(50);
        Assert.True(condition());
    }

    private static SettingsViewModel Dialog(string graylog) => Dialog(graylog, trustCertificates: false, out _);

    private static SettingsViewModel Dialog(string graylog, bool trustCertificates, out AppSettings draft)
    {
        var current = new AppSettings();
        current.Graylog.Server = graylog;
        current.Graylog.Username = "someone";
        var settings = new Settings(current);
        var devices = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>();
        var intelligence = new IntelligenceViewModel(Proxy<IChatGptCredentialStore>(), null!, Proxy<ISessionService>(),
            Proxy<IWindowService>(), devices, client, settings,
            new AlertMonitor(client, null!, settings, null!, devices, NullLogger<AlertMonitor>.Instance), Proxy<IIntelligenceChatStore>(),
            NullLogger<IntelligenceViewModel>.Instance);
        var updates = Proxy<IUpdateCheckService>((method, _) =>
            method.Name == nameof(IUpdateCheckService.CheckAsync) ? Task.FromResult(new UpdateCheckResult(true, null, false)) : null);

        var windows = Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.ConfirmTrustCertificate) ? trustCertificates : null);
        var dialog = new SettingsViewModel(settings, Proxy<IStartupRegistration>(), Proxy<IAlertNotificationService>(), updates,
            windows, Proxy<ISessionService>(), client, Proxy<IUnimusApi>(), Proxy<IUnimusTokenProtector>(),
            Proxy<IUnimusDeviceResolver>(), Proxy<IGraylogApi>(), Proxy<IGraylogPasswordProtector>((method, _) => method.Name == "Load" ? "secret" : null),
            Proxy<ICustomMapStore>(), intelligence);
        // What the page edits: the fingerprint is added to it, not to a property.
        draft = (AppSettings)typeof(SettingsViewModel).GetField("_draft", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(dialog)!;
        return dialog;
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, PortsLayoutSettingTests.Stub>();
        ((PortsLayoutSettingTests.Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <summary>A Graylog on this computer that answers one request, when the test says so.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public Server()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        public TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose() => _listener.Stop();

        private async Task ServeAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            var request = "";
            while (!request.Contains("\r\n\r\n")) request += Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer));
            var body = await Answer.Task;
            await stream.WriteAsync(Encoding.UTF8.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"));
        }
    }

    private sealed class Settings(AppSettings current) : ISettingsStore
    {
        public AppSettings Current { get; private set; } = current;
        public event EventHandler<AppSettings>? Changed;
        public AppSettings Load() => Current;
        public void Save() => Changed?.Invoke(this, Current);
        public void SaveQuietly()
        {
        }

        public void Replace(AppSettings settings)
        {
            Current = settings;
            Save();
        }
    }
}
