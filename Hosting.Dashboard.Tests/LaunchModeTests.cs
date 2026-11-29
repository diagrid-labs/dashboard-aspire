using System.Linq;
using System.Threading.Tasks;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

[Collection("AppModelEvaluation")]
public class LaunchModeTests
{
    [Fact]
    public async Task ContainerSetsStateStoreFile()
    {
        var (env, _) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            builder => { },
            new ContainerLaunchMode(),
            new DiagridDashboardConfiguration { ComponentFile = "statestore.yaml" });

        Assert.Equal("/app/components/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
        Assert.Equal("aspire", env["DEVDASHBOARD_MODE"]);
    }

    [Fact]
    public async Task ExecutableSetsModePortAndStore()
    {
        var (env, model) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            builder => { },
            new ExecutableLaunchMode("/path/to/dashboard"),
            new DiagridDashboardConfiguration { ComponentsPath = "/tmp/components", ComponentFile = "statestore.yaml" });

        var dashboard = model.Resources.Single(resource => resource.Name == "diagrid-dashboard");

        Assert.Equal("aspire", env["DEVDASHBOARD_MODE"]);
        // Aspire picks a free target port and DCP injects it into DEVDASHBOARD_PORT at launch (verified by running the
        // AppHost), so the variable isn't in the evaluated environment. Here: no fixed port, so the binary can't
        // silently fall back to 8080.
        var endpoint = dashboard.Annotations.OfType<EndpointAnnotation>().Single(annotation => annotation.Name == "http");
        Assert.Null(endpoint.TargetPort);
        Assert.Equal("/tmp/components/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
        Assert.Contains("--no-open", DaprSidecarDiscoveryTests.DashboardArgs);
    }
}
