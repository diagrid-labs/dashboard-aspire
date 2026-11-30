using System.IO;
using System.Linq;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;

namespace Diagrid.Aspire.Hosting.Dashboard;

public static class ResourceBuilderExtensions
{
    private const int ContainerHttpPort = 8080;

    /// <summary>
    ///     Adds the Diagrid Dashboard as a container and wires it to the Dapr sidecars in the application model.
    /// </summary>
    /// <param name="builder">The distributed application being built.</param>
    /// <param name="name">Resource name for the dashboard.</param>
    /// <param name="configuration">Image, version, container name and port options.</param>
    public static IResourceBuilder<DiagridDashboardResource> AddDiagridDashboard(
        this IDistributedApplicationBuilder builder,
        string name = DiagridDashboardConfiguration.DefaultName,
        DiagridDashboardConfiguration? configuration = null
    )
    {
        configuration ??= new();

        var resource = new DiagridDashboardResource(name)
        {
            GeneratedDirectory = Path.Combine(builder.AppHostDirectory, "obj", "diagrid-dashboard", name),
            Configuration = configuration,
        };

        var dashboard = builder
            .AddResource(resource)
            .WithImage(configuration.Image, configuration.Version)
            .WithContainerName(configuration.ContainerName ?? name)
            .WithEnvironment("DEVDASHBOARD_MODE", "aspire")
            .WithEnvironment("DEVDASHBOARD_IN_CONTAINER", "true")
            // note: the per-app addresses point at host.docker.internal. Docker Desktop resolves it by itself; on Linux
            // the container needs this mapping to the host gateway.
            .WithContainerRuntimeArgs("--add-host", "host.docker.internal:host-gateway")
            // note: read lazily, because the targets are only known once the Dapr resources are materialized.
            .WithEnvironment(context =>
            {
                if (resource.ResourcesPathTargets.Count > 0)
                    context.EnvironmentVariables["DEVDASHBOARD_RESOURCES_PATH"] = string.Join(":", resource.ResourcesPathTargets);

                if (resource.StateStoreFileTarget is not null)
                    context.EnvironmentVariables["DEVDASHBOARD_STATESTORE_FILE"] = resource.StateStoreFileTarget;
            });

        if (configuration.Port.HasValue)
            dashboard.WithHttpEndpoint(configuration.Port, ContainerHttpPort);
        else
            dashboard.WithHttpEndpoint(targetPort: ContainerHttpPort);

        // note: the health check needs the endpoint, so it is added after it.
        dashboard.WithHttpHealthCheck("/api/health");

        // note: the Dapr sidecars only exist once the app model is built, so mounts and the store copy are set up
        // right before the dashboard container starts (and again on every restart).
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(resource, (e, ct) =>
            DashboardStartHandler.OnBeforeStartAsync(
                resource, e.Services.GetRequiredService<DistributedApplicationModel>(), e.Services, ct));

        // note: DEVDASHBOARD_APP_COUNT and the per-app block are owned by DaprSidecarDiscovery.
        return dashboard.WithDiscoveredDaprApps(builder);
    }
}
