using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

[Collection("AppModelEvaluation")]
public class ContainerSetupTests
{
    private static async Task<(IReadOnlyDictionary<string, string> Env, IResource Dashboard)> EvaluateDashboardAsync(
        DiagridDashboardConfiguration? configuration = null,
        Action<DiagridDashboardResource>? configureDashboard = null)
    {
        var (env, model) = await DaprSidecarDiscoveryTests.EvaluateAsync(builder => { }, configuration, configureDashboard);
        return (env, model.Resources.Single(resource => resource.Name == "diagrid-dashboard"));
    }

    [Fact]
    public async Task DefaultsToPinnedImage()
    {
        var (_, dashboard) = await EvaluateDashboardAsync();

        var image = dashboard.Annotations.OfType<ContainerImageAnnotation>().Single();
        Assert.Equal("ghcr.io/diagridio/dev-dashboard", image.Image);
        Assert.Equal("0.0.31", image.Tag);
    }

    [Fact]
    public async Task VersionOverride()
    {
        var (_, dashboard) = await EvaluateDashboardAsync(new DiagridDashboardConfiguration { Version = "0.0.32" });

        Assert.Equal("0.0.32", dashboard.Annotations.OfType<ContainerImageAnnotation>().Single().Tag);
    }

    [Fact]
    public async Task SetsModeAndInContainer()
    {
        var (env, _) = await EvaluateDashboardAsync();

        Assert.Equal("aspire", env["DEVDASHBOARD_MODE"]);
        Assert.Equal("true", env["DEVDASHBOARD_IN_CONTAINER"]);
    }

    [Fact]
    public async Task MapsHostDockerInternalToHostGateway()
    {
        // Docker Desktop resolves host.docker.internal by itself; on Linux the container needs the mapping, so the
        // integration adds it for every user instead of leaving it to the AppHost.
        var (_, dashboard) = await EvaluateDashboardAsync();

        var args = new List<object>();
        foreach (var annotation in dashboard.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
            await annotation.Callback(new ContainerRuntimeArgsCallbackContext(args));

        var flat = args.Select(arg => arg.ToString()).ToList();
        var index = flat.IndexOf("--add-host");
        Assert.True(index >= 0, $"no --add-host in [{string.Join(", ", flat)}]");
        Assert.Equal("host.docker.internal:host-gateway", flat[index + 1]);
    }

    [Fact]
    public async Task HasHealthCheckOnApiHealth()
    {
        var (_, dashboard) = await EvaluateDashboardAsync();

        // note: WithHttpHealthCheck registers the check under "<resource>_http_/api/health_check", so the key carries the path.
        var annotation = Assert.Single(dashboard.Annotations.OfType<HealthCheckAnnotation>());
        Assert.Contains("/api/health", annotation.Key);
    }

    [Fact]
    public async Task HttpEndpointTargets8080()
    {
        var (_, dashboard) = await EvaluateDashboardAsync();

        var endpoint = dashboard.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        Assert.Equal(8080, endpoint.TargetPort);
        Assert.Null(endpoint.Port);
    }

    [Fact]
    public async Task FixedPortWhenConfigured()
    {
        var (_, dashboard) = await EvaluateDashboardAsync(new DiagridDashboardConfiguration { Port = 9999 });

        var endpoint = dashboard.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        Assert.Equal(9999, endpoint.Port);
        Assert.Equal(8080, endpoint.TargetPort);
    }

    [Fact]
    public async Task ResourcesPathJoinsTargetsWithColon()
    {
        var (env, _) = await EvaluateDashboardAsync(configureDashboard: resource =>
            resource.ResourcesPathTargets = ["/dapr/resources/0", "/dapr/resources/1"]);

        Assert.Equal("/dapr/resources/0:/dapr/resources/1", env["DEVDASHBOARD_RESOURCES_PATH"]);
    }

    [Fact]
    public async Task StateStoreFileSetWhenTargetSet()
    {
        var (env, _) = await EvaluateDashboardAsync(configureDashboard: resource =>
            resource.StateStoreFileTarget = "/dapr/components/statestore.yaml");

        Assert.Equal("/dapr/components/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
    }

    [Fact]
    public async Task NoStoreOrResourcesVarsWithoutDiscovery()
    {
        var (env, _) = await EvaluateDashboardAsync();

        Assert.False(env.ContainsKey("DEVDASHBOARD_STATESTORE_FILE"));
        Assert.False(env.ContainsKey("DEVDASHBOARD_RESOURCES_PATH"));
    }
}
