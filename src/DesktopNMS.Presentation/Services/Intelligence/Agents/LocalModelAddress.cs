using System;
using System.Linq;
using System.Net;

namespace DesktopNMS.Services.Intelligence.Agents;

/// <summary>
/// Where a local model server answers (#318), from what someone typed: people
/// know it as "localhost:11434", its documentation as "http://…/v1", and a
/// client library as the whole chat address. All three mean the same server.
/// </summary>
/// <param name="Api">The OpenAI-compatible root, ending in /v1.</param>
public sealed record LocalModelAddress(Uri Api)
{
    /// <summary>The server without its API path - as shown to people, and where Ollama's own API is.</summary>
    public string Display => Api.AbsoluteUri[..^"/v1".Length];

    /// <summary>The scheme, host and port an API key was entered for; it's never sent to another.</summary>
    public string Origin => Api.GetLeftPart(UriPartial.Authority);

    /// <summary>Network data would cross the network unencrypted: plain HTTP to another computer.</summary>
    public bool IsUnencryptedRemote => Api.Scheme == Uri.UriSchemeHttp && !Api.IsLoopback;

    public Uri Endpoint(string path) => new(Api.AbsoluteUri + "/" + path);

    /// <summary>Null and why when the text isn't an address DashyNMS will use.</summary>
    public static LocalModelAddress? Parse(string? text, out string? error)
    {
        error = null;
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0) return null;

        // "localhost:11434" would otherwise read as a scheme called localhost.
        if (!value.Contains("://", StringComparison.Ordinal)) value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
        {
            error = "Enter an http or https address, such as http://localhost:11434.";
            return null;
        }

        if (uri.UserInfo.Length > 0)
        {
            error = "Leave the user name and password out of the address. Use the API key instead.";
            return null;
        }

        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            error = "Enter the server's address on its own, without anything after a ? or #.";
            return null;
        }

        // 0.0.0.0 is what a server listens on, not somewhere to connect to.
        if (IPAddress.TryParse(uri.Host, out var ip) && ip.Equals(IPAddress.Any)) uri = new UriBuilder(uri) { Host = "localhost" }.Uri;
        var path = uri.AbsolutePath.TrimEnd('/');
        foreach (var known in new[] { "/chat/completions", "/models" }.Where(known => path.EndsWith(known, StringComparison.OrdinalIgnoreCase))) path = path[..^known.Length];
        if (!path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) path += "/v1";
        return new LocalModelAddress(new Uri(uri.GetLeftPart(UriPartial.Authority) + path[..^2] + "v1"));
    }
}

/// <summary>The API key for a local model server, kept with the server it was entered for.</summary>
public sealed record LocalModelKey(string Origin, string Key);

/// <summary>Keeps the local model server's API key encrypted on this computer.</summary>
public interface ILocalModelKeyStore
{
    LocalModelKey? Load();

    /// <summary>False when it couldn't be stored; what was there before still is.</summary>
    bool Save(LocalModelKey key);

    /// <summary>False when it couldn't be deleted.</summary>
    bool Clear();
}
