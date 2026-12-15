using DesktopNMS.Core.Api;

namespace DesktopNMS.ViewModels;

/// <summary>What to say when a graph can't be shown.</summary>
internal static class GraphErrors
{
    /// <summary>
    /// A graph this account may not see (LibreNMS 26.10, DashyNMS/core#9) says
    /// so, rather than the generic API-token wording or a broken graph.
    /// </summary>
    /// <remarks>
    /// A graph LibreNMS has no data for - the PoE graph of a port without PoE
    /// history (#756) - says that, rather than LibreNMS's "No Data files".
    /// </remarks>
    public static string Describe(LibreNmsApiException ex)
        => GraphImages.IsMissingData(ex) ? "LibreNMS has no history for this graph."
            : ex.IsPermissionDenied && ex.ServerMessage == "No Authorization" ? ex.Message
            : ex.ToUserMessage();
}
