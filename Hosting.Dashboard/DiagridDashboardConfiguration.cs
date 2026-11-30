namespace Diagrid.Aspire.Hosting.Dashboard;

/// <summary>
///     Configuration for the Diagrid Dashboard container.
/// </summary>
public record DiagridDashboardConfiguration
{
    internal const string DefaultName = "diagrid-dashboard";

    /// <summary>
    ///     The image the dashboard container runs from. Registry-qualified, without a tag.
    /// </summary>
    public string Image { get; init; } = "ghcr.io/diagridio/dev-dashboard";

    /// <summary>
    ///     Tag of <see cref="Image"/> to pull. Pinned to a known dashboard release; override it to move to another one.
    /// </summary>
    public string Version { get; init; } = "0.0.31";

    /// <summary>
    ///     Explicit container name via <c>WithContainerName</c>. Defaults to the dashboard's resource name.
    ///     <br /><br />
    ///     Use this when you need a predictable container name for tooling or external references.
    /// </summary>
    public string? ContainerName { get; init; }

    /// <summary>
    ///     Optional fixed host port for the dashboard's HTTP endpoint.
    ///     <br /><br />
    ///     Leave <c>null</c> to let Aspire allocate an ephemeral port.
    /// </summary>
    public int? Port { get; init; }

    /// <summary>
    ///     Optional filename of the Dapr state store component the dashboard should use, when it isn't discovered.
    /// </summary>
    public string? ComponentFile { get; init; }
}
