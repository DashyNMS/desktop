using System;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Services.Intelligence;

namespace DesktopNMS.ViewModels;

public sealed partial class IntelligenceViewModel
{
    internal async Task<string> AskDashboardAsync(string model, string instructions, string request, Action checkScope, CancellationToken cancellationToken)
    {
        var token = await AccessTokenAsync(cancellationToken).ConfigureAwait(true);
        checkScope();
        return await DashboardIntelligence.StreamAsync(_responses, token, model, instructions, request, cancellationToken).ConfigureAwait(false);
    }
}
