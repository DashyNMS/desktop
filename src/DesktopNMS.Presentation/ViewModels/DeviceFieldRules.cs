using System;
using System.Collections.Generic;
using System.Globalization;
using DesktopNMS.Core.Devices;

namespace DesktopNMS.ViewModels;

/// <summary>
/// LibreNMS's own limits on a device's fields, for Add device and Edit (#43):
/// its hostname check, its SNMP polling-method rules and its column sizes. It
/// answers a value that's too long for a column with a bare server error, so
/// those are worth catching here. Each says what to do, or null when it's fine.
/// </summary>
public static class DeviceFieldRules
{
    public const int MaxHostname = 128;
    public const int MaxName = 128;
    public const int MaxType = 20;
    public const int MaxOs = 32;
    public const int MaxLocation = 255;

    /// <summary>SNMPv3 authentication algorithms, as LibreNMS names them.</summary>
    public static IReadOnlyList<string> AuthAlgorithms { get; } = ["MD5", "SHA", "SHA-224", "SHA-256", "SHA-384", "SHA-512"];

    /// <summary>SNMPv3 privacy algorithms, as LibreNMS names them; "-C" is Cisco's variant.</summary>
    public static IReadOnlyList<string> PrivacyAlgorithms { get; } = ["DES", "AES", "AES-192", "AES-256", "AES-192-C", "AES-256-C"];

    public static string? Hostname(string? value)
    {
        var hostname = value?.Trim() ?? string.Empty;
        if (hostname.Length == 0)
        {
            return "Enter a hostname or an IP address.";
        }

        if (hostname.Contains(' ', StringComparison.Ordinal))
        {
            return "Enter a hostname or an IP address. Names can't contain spaces.";
        }

        return BulkDeviceImport.IsValidHostnameOrIp(hostname)
            ? MaxLength(hostname, MaxHostname)
            : "Enter a valid hostname or IP address, without http:// or a port.";
    }

    public static string? MaxLength(string? value, int max)
        => (value?.Trim().Length ?? 0) > max ? $"Use {max} characters or fewer." : null;

    /// <summary>Blank is fine: LibreNMS uses its own default.</summary>
    public static string? Port(string? value)
        => string.IsNullOrWhiteSpace(value) || ParsePort(value) is not null ? null : "Enter a number from 1 to 65535.";

    public static int? ParsePort(string? value)
        => int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    public static string? AuthPassword(string authLevel, string? password)
        => authLevel is "authNoPriv" or "authPriv" && string.IsNullOrWhiteSpace(password) ? $"Needed for {authLevel}." : null;

    public static string? PrivacyPassword(string authLevel, string? password)
        => authLevel is "authPriv" && string.IsNullOrWhiteSpace(password) ? $"Needed for {authLevel}." : null;
}
