using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_certificate_met_during_a_test_is_saved_only_if_accepted(bool accept)
    {
        using var server = new Server(untrustedTls: true);
        server.Answer.SetResult("""{"total":1,"streams":[{"id":"a","title":"All"}]}""");
        var asked = 0;
        var dialog = Dialog(server.Address, trustCertificate: () => { asked++; return accept; });

        dialog.TestGraylogConnectionCommand.Execute(null);
        await Until(() => !dialog.IsTestingGraylogConnection);

        Assert.Equal(1, asked);
        Assert.Equal(accept, dialog.GraylogTest.IsPassed);
        Assert.Equal(accept, dialog.HasUnsavedChanges);
        Assert.Equal(accept, dialog.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_certificate_met_after_the_details_changed_is_not_offered(bool unimus)
    {
        using var server = new Server(untrustedTls: true);
        var asked = 0;
        var dialog = Dialog(server.Address, trustCertificate: () => { asked++; return true; });
        if (unimus)
        {
            dialog.UnimusUrl = server.Address;
            dialog.UnimusTokenInput = "token";
            dialog.UnimusAllowUntrustedCertificate = true;
            dialog.TestUnimusConnectionCommand.Execute(null);
            await server.Connected.Task;
            dialog.UnimusUrl = "https://unimus.example.net";
        }
        else
        {
            dialog.TestGraylogConnectionCommand.Execute(null);
            await server.Connected.Task;
            dialog.GraylogServer = "https://logs.example.net";
        }

        server.Answer.SetResult("{}");
        await Until(() => !dialog.IsTestingGraylogConnection && !dialog.IsTestingUnimusConnection);

        Assert.Equal(0, asked);
        Assert.False(dialog.GraylogTest.HasResult);
        Assert.False(dialog.UnimusTest.HasResult);
    }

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

    private static SettingsViewModel Dialog(string graylog, Func<bool>? trustCertificate = null)
    {
        var current = new AppSettings();
        current.Graylog.AllowUntrustedCertificate = trustCertificate is not null;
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

        var windows = Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.ConfirmTrustCertificate) ? trustCertificate!() : null);
        return new SettingsViewModel(settings, Proxy<IStartupRegistration>(), Proxy<IAlertNotificationService>(), updates,
            windows, Proxy<ISessionService>(), client, Proxy<IUnimusApi>(), Proxy<IUnimusTokenProtector>(),
            Proxy<IUnimusDeviceResolver>(), Proxy<IGraylogApi>(), Proxy<IGraylogPasswordProtector>((method, _) => method.Name == "Load" ? "secret" : null),
            Proxy<ICustomMapStore>(), intelligence);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, PortsLayoutSettingTests.Stub>();
        ((PortsLayoutSettingTests.Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <summary>A Graylog on this computer that answers when the test says so, over HTTP or with a certificate nobody trusts.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2? _certificate;

        public Server(bool untrustedTls = false)
        {
            _certificate = untrustedTls ? SelfSigned() : null;
            _listener.Start();
            _ = ServeAsync();
        }

        /// <summary>A request has arrived and is waiting for <see cref="Answer"/>.</summary>
        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Address => $"{(_certificate is null ? "http" : "https")}://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose()
        {
            _listener.Stop();
            _certificate?.Dispose();
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                Connected.TrySetResult();
                var body = await Answer.Task;
                try
                {
                    await AnswerAsync(client.GetStream(), body);
                }
                catch (Exception ex) when (ex is IOException or AuthenticationException)
                {
                    // The app turned the certificate down and hung up; it may try again.
                }
            }
        }

        private async Task AnswerAsync(Stream stream, string body)
        {
            if (_certificate is not null)
            {
                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(_certificate);
                stream = tls;
            }

            var buffer = new byte[4096];
            var request = "";
            while (!request.Contains("\r\n\r\n"))
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0) return;
                request += Encoding.ASCII.GetString(buffer, 0, read);
            }

            await stream.WriteAsync(Encoding.UTF8.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}"));
        }

        /// <summary>Exported and loaded again, as Windows can't serve TLS with a key that only lives in memory.</summary>
        private static X509Certificate2 SelfSigned()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=logs.example.net", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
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
