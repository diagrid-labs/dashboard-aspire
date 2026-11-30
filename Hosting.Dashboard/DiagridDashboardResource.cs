using System.Collections.Generic;
using Aspire.Hosting.ApplicationModel;

namespace Diagrid.Aspire.Hosting.Dashboard;

/// <summary>
///     The Diagrid Dashboard, running as a container.
/// </summary>
public sealed class DiagridDashboardResource(string name) : ContainerResource(name)
{
    /// <summary>
    ///     Host folder the generated component files are written to: <c>&lt;AppHostDirectory&gt;/obj/diagrid-dashboard/&lt;name&gt;</c>.
    /// </summary>
    internal string GeneratedDirectory { get; set; } = string.Empty;

    /// <summary>
    ///     Container paths of the Dapr resources folders the dashboard reads. Filled in before the resource starts.
    /// </summary>
    internal IReadOnlyList<string> ResourcesPathTargets { get; set; } = [];

    /// <summary>
    ///     Container path of the state store component file. Filled in before the resource starts.
    /// </summary>
    internal string? StateStoreFileTarget { get; set; }

    internal DiagridDashboardConfiguration Configuration { get; init; } = new();
}
