using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services.Advisories;

namespace DesktopNMS.ViewModels;

/// <summary>Ordered severity buckets for filtering and sorting CVE findings.</summary>
public enum AdvisorySeverityLevel
{
    Critical = 4,
    High = 3,
    Medium = 2,
    Low = 1,
    Unknown = 0,
}

public readonly record struct AdvisorySeverityInfo(
    AdvisorySeverityLevel Level,
    double? BaseScore,
    string? CvssVersion)
{
    public string SeverityLabel => Level switch
    {
        AdvisorySeverityLevel.Critical => "Critical",
        AdvisorySeverityLevel.High => "High",
        AdvisorySeverityLevel.Medium => "Medium",
        AdvisorySeverityLevel.Low => "Low",
        _ => "Unknown",
    };

    public string ScoreDisplay => BaseScore is { } score
        ? score.ToString("0.0", CultureInfo.InvariantCulture)
        : "—";

    public string ScoreWithVersion => BaseScore is { } score
        ? string.IsNullOrWhiteSpace(CvssVersion)
            ? score.ToString("0.0", CultureInfo.InvariantCulture)
            : $"{score.ToString("0.0", CultureInfo.InvariantCulture)} (CVSS v{CvssVersion})"
        : "Not scored";
}

/// <summary>Formatting and mapping helpers shared by the fleet and per-device vulnerability views (#748).</summary>
public static class AdvisoryPresentation
{
    /// <summary>
    /// Full consent disclosure shown before enabling vulnerability checks (#748):
    /// builds on Core's <see cref="AdvisoryRefreshService.ConsentDisclosure"/> and
    /// explicitly notes that NVD receives the connection's public IP address.
    /// </summary>
    public const string PublicIpDisclosure =
        "Because requests go directly from this device to NVD and CISA, those services also see your connection's public IP address.";

    public const string ScopeDisclosure =
        "Consent applies only to vulnerability checks for this LibreNMS connection. Cached results stay local to this account and connection, and disabling clears them immediately.";

    public const string KevDisclaimer =
        "CISA KEV indicates known exploitation of this CVE in the wild, not proof that this device is compromised.";

    public static AdvisorySeverityInfo ResolveSeverity(ImmutableArray<AdvisoryScore> scores)
    {
        if (scores.IsDefaultOrEmpty)
        {
            return new AdvisorySeverityInfo(AdvisorySeverityLevel.Unknown, null, null);
        }

        // Prefer newest CVSS version (4.0 > 3.1 > 3.0 > 2.0), then highest base score.
        var best = scores
            .OrderByDescending(s => VersionRank(s.Version))
            .ThenByDescending(s => s.BaseScore)
            .First();

        var level = ParseSeverity(best.Severity, best.BaseScore);
        return new AdvisorySeverityInfo(level, best.BaseScore, best.Version);
    }

    private static int VersionRank(string? version) => version?.Trim() switch
    {
        "4.0" => 40,
        "3.1" => 31,
        "3.0" => 30,
        "2.0" => 20,
        _ => 10,
    };

    private static AdvisorySeverityLevel ParseSeverity(string? severity, double baseScore)
    {
        if (!string.IsNullOrWhiteSpace(severity))
        {
            switch (severity.Trim().ToUpperInvariant())
            {
                case "CRITICAL": return AdvisorySeverityLevel.Critical;
                case "HIGH": return AdvisorySeverityLevel.High;
                case "MEDIUM": return AdvisorySeverityLevel.Medium;
                case "LOW": return AdvisorySeverityLevel.Low;
            }
        }

        return baseScore switch
        {
            >= 9.0 => AdvisorySeverityLevel.Critical,
            >= 7.0 => AdvisorySeverityLevel.High,
            >= 4.0 => AdvisorySeverityLevel.Medium,
            > 0.0 => AdvisorySeverityLevel.Low,
            _ => AdvisorySeverityLevel.Unknown,
        };
    }

    public static string ResolveManufacturer(Device? device)
    {
        var os = (device?.Os ?? string.Empty).Trim().ToLowerInvariant();
        var hw = (device?.Hardware ?? string.Empty).Trim().ToLowerInvariant();

        if (!string.IsNullOrEmpty(os))
        {
            switch (os)
            {
                case "ios":
                case "iosxe":
                case "iosxr":
                case "nxos":
                case "asa":
                case "ftd":
                case "ciscosb":
                case "catos":
                case "aireos":
                    return "Cisco";
                case "fortigate":
                case "fortios":
                case "fortiswitch":
                case "fortiwlc":
                    return "Fortinet";
                case "junos":
                case "screenos":
                    return "Juniper";
                case "routeros":
                case "swos":
                    return "MikroTik";
                case "arubaos":
                case "aruba-instant":
                    return "Aruba";
                case "arubaos-cx":
                case "procurve":
                case "comware":
                case "ilo":
                    return "HPE";
                case "panos":
                    return "Palo Alto Networks";
                case "unifi":
                case "edgeos":
                case "airos":
                    return "Ubiquiti";
                case "pfsense":
                    return "Netgate";
                case "opnsense":
                    return "OPNsense";
                case "eos":
                    return "Arista";
                case "vmware":
                case "esxi":
                    return "VMware";
                case "apc":
                    return "APC";
                case "linux":
                case "ubuntu":
                case "debian":
                case "centos":
                case "rhel":
                    return "Linux";
                case "windows":
                    return "Microsoft";
                case "freebsd":
                    return "FreeBSD";
                case "synology":
                    return "Synology";
                case "dell":
                case "ftos":
                case "os10":
                case "powerconnect":
                    return "Dell";
            }
        }

        if (hw.Contains("cisco", StringComparison.Ordinal) || hw.StartsWith("c9", StringComparison.Ordinal) || hw.StartsWith("n9k", StringComparison.Ordinal))
        {
            return "Cisco";
        }
        if (hw.Contains("fortigate", StringComparison.Ordinal) || hw.Contains("fortinet", StringComparison.Ordinal))
        {
            return "Fortinet";
        }
        if (hw.Contains("juniper", StringComparison.Ordinal) || hw.StartsWith("ex", StringComparison.Ordinal) || hw.StartsWith("srx", StringComparison.Ordinal))
        {
            return "Juniper";
        }
        if (hw.Contains("mikrotik", StringComparison.Ordinal) || hw.Contains("routerboard", StringComparison.Ordinal))
        {
            return "MikroTik";
        }
        if (hw.Contains("aruba", StringComparison.Ordinal))
        {
            return "Aruba";
        }
        if (hw.Contains("palo alto", StringComparison.Ordinal) || hw.StartsWith("pa-", StringComparison.Ordinal))
        {
            return "Palo Alto Networks";
        }
        if (hw.Contains("unifi", StringComparison.Ordinal) || hw.Contains("uap-", StringComparison.Ordinal))
        {
            return "Ubiquiti";
        }

        return "Unknown";
    }

    public static string FormatOs(string? os)
    {
        if (string.IsNullOrWhiteSpace(os))
        {
            return "Unknown";
        }

        return os.Trim().ToLowerInvariant() switch
        {
            "ios" => "Cisco IOS",
            "iosxe" => "Cisco IOS XE",
            "iosxr" => "Cisco IOS XR",
            "nxos" => "Cisco NX-OS",
            "fortigate" => "FortiOS",
            "junos" => "Junos",
            "routeros" => "RouterOS",
            "arubaos" => "ArubaOS",
            "arubaos-cx" => "ArubaOS-CX",
            "procurve" => "HP ProCurve",
            "panos" => "PAN-OS",
            "unifi" => "UniFi",
            "pfsense" => "pfSense",
            "opnsense" => "OPNsense",
            "vmware" => "VMware ESXi",
            "apc" => "APC",
            "linux" => "Linux",
            "windows" => "Windows",
            _ => os.Trim(),
        };
    }

    public static string FormatRange(AdvisoryRange range)
    {
        var bounds = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(range.StartIncluding))
        {
            bounds.Add($">= {range.StartIncluding}");
        }
        else if (!string.IsNullOrWhiteSpace(range.StartExcluding))
        {
            bounds.Add($"> {range.StartExcluding}");
        }

        if (!string.IsNullOrWhiteSpace(range.EndIncluding))
        {
            bounds.Add($"<= {range.EndIncluding}");
        }
        else if (!string.IsNullOrWhiteSpace(range.EndExcluding))
        {
            bounds.Add($"< {range.EndExcluding}");
        }

        if (bounds.Count > 0)
        {
            return string.Join(", ", bounds);
        }

        // Fall back to the exact version field from CPE 2.3 (index 5) if present.
        var parts = range.CpeCriteria.Split(':');
        if (parts.Length > 5 && parts[5] is not ("*" or "-" or ""))
        {
            return $"= {parts[5]}";
        }

        return "All versions matching CPE";
    }

    public static string FormatRanges(ImmutableArray<AdvisoryRange> ranges)
    {
        if (ranges.IsDefaultOrEmpty)
        {
            return "Range not specified by NVD";
        }

        return string.Join("; ", ranges.Select(FormatRange).Distinct(StringComparer.Ordinal));
    }

    public static Uri? TryParseWebUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : null;
    }

    public static string StatusLabel(DeviceAdvisoryStatus status, bool isCurrent) => status switch
    {
        DeviceAdvisoryStatus.PotentialMatches => isCurrent ? "Potential matches" : "Potential matches (stale)",
        DeviceAdvisoryStatus.Unresolved => isCurrent ? "Uncertain" : "Uncertain (stale)",
        DeviceAdvisoryStatus.NoKnownMatches => isCurrent ? "No known matches" : "No known matches (stale)",
        DeviceAdvisoryStatus.DataUnavailable => "Data unavailable",
        DeviceAdvisoryStatus.UnsupportedProduct => "Unsupported product",
        DeviceAdvisoryStatus.MissingVersion => "Missing firmware version",
        _ => "Unknown",
    };

    public static string FormatTimestamp(DateTimeOffset? value)
    {
        if (value is not { } stamp)
        {
            return "Never";
        }

        var local = stamp.ToLocalTime();
        var age = DateTimeOffset.Now - stamp;
        if (age < TimeSpan.FromMinutes(1))
        {
            return "Just now";
        }
        if (age < TimeSpan.FromHours(1))
        {
            return $"{Math.Max(1, (int)age.TotalMinutes)}m ago";
        }
        if (age < TimeSpan.FromDays(1))
        {
            return $"{Math.Max(1, (int)age.TotalHours)}h ago";
        }

        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatExactTimestamp(DateTimeOffset? value) =>
        value is { } stamp
            ? stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
            : "No successful update yet";
}
