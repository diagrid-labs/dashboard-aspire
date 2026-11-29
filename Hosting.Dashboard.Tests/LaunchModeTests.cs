using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    public async Task ContainerMapsHostDockerInternalToHostGateway()
    {
        // Docker Desktop resolves host.docker.internal by itself; on Linux the container needs the mapping, so the
        // integration adds it for every user instead of leaving it to the AppHost.
        var (_, model) = await DaprSidecarDiscoveryTests.EvaluateAsync(builder => { }, new ContainerLaunchMode());

        var dashboard = model.Resources.Single(resource => resource.Name == "diagrid-dashboard");
        var args = new List<object>();
        foreach (var annotation in dashboard.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
            await annotation.Callback(new ContainerRuntimeArgsCallbackContext(args));

        var flat = args.Select(arg => arg.ToString()).ToList();
        var index = flat.IndexOf("--add-host");
        Assert.True(index >= 0, $"no --add-host in [{string.Join(", ", flat)}]");
        Assert.Equal("host.docker.internal:host-gateway", flat[index + 1]);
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

    // Aspire 13.4 keeps the "inject the target port into this variable" setting internal, so read it by reflection.
    private static string? TargetPortEnvironmentVariable(EndpointAnnotation endpoint) =>
        (string?)typeof(EndpointAnnotation)
            .GetProperty("TargetPortEnvironmentVariable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(endpoint);

    private static async Task<EndpointAnnotation> ExecutableEndpointAsync(
        ExecutableLaunchMode launchMode,
        DiagridDashboardConfiguration? configuration = null)
    {
        var (_, model) = await DaprSidecarDiscoveryTests.EvaluateAsync(builder => { }, launchMode, configuration);
        return model.Resources
            .Single(resource => resource.Name == "diagrid-dashboard")
            .Annotations.OfType<EndpointAnnotation>()
            .Single(annotation => annotation.Name == "http");
    }

    [Fact]
    public async Task ExecutableUsesConfiguredPortAndLetsAspirePickTheTarget()
    {
        var endpoint = await ExecutableEndpointAsync(
            new ExecutableLaunchMode("/path/to/dashboard"),
            new DiagridDashboardConfiguration { Port = 9191 });

        Assert.Equal(9191, endpoint.Port);
        Assert.Null(endpoint.TargetPort);
    }

    [Fact]
    public async Task ExecutableWithoutPortEnvironmentVariableBindsDefault8080()
    {
        var endpoint = await ExecutableEndpointAsync(
            new ExecutableLaunchMode("/path/to/dashboard") { PortEnvironmentVariable = null });

        Assert.Equal(8080, endpoint.TargetPort);
        Assert.Null(TargetPortEnvironmentVariable(endpoint));
    }

    [Fact]
    public async Task ExecutableInjectsPortIntoDevDashboardPortByDefault()
    {
        var endpoint = await ExecutableEndpointAsync(new ExecutableLaunchMode("/path/to/dashboard"));

        Assert.Equal("DEVDASHBOARD_PORT", TargetPortEnvironmentVariable(endpoint));
    }

    [Fact]
    public async Task ObsoleteAppIdStillCompilesAndSetsNoVariable()
    {
#pragma warning disable CS0618 // AppId is obsolete on purpose; this proves it is still accepted
        var configuration = new DiagridDashboardConfiguration { AppId = "legacy" };
#pragma warning restore CS0618

        var (containerEnv, _) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            builder => { }, new ContainerLaunchMode(), configuration);
        var (executableEnv, _) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            builder => { }, new ExecutableLaunchMode("/path/to/dashboard"), configuration);

        foreach (var env in new[] { containerEnv, executableEnv })
        {
            Assert.False(env.ContainsKey("APP_ID"));
            Assert.False(env.ContainsKey("COMPONENT_FILE"));
        }
    }

    [Fact]
    public async Task ExecutableModeSetsNoStaleVariables()
    {
        var (env, _) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            DaprSidecarDiscoveryTests.AddOrdersWithToolkitSidecar,
            new ExecutableLaunchMode("/path/to/dashboard"));

        Assert.False(env.ContainsKey("APP_ID"));
        Assert.False(env.ContainsKey("COMPONENT_FILE"));
    }
}
