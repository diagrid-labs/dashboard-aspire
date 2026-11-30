using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using CommunityToolkit.Aspire.Hosting.Dapr;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

// note: the helper shares static state (last materialized args), so these classes must not run in parallel.
[Collection("AppModelEvaluation")]
public class DaprSidecarDiscoveryTests
{
    [Fact]
    public async Task MapsAppToContract()
    {
        var (env, model) = await EvaluateAsync(AddOrdersWithToolkitSidecar);

        var sidecar = model.Resources.Single(IsToolkitSidecar);
        var grpcPort = AllocatedPort(sidecar, "grpc");
        var orders = model.Resources.Single(resource => resource.Name == "orders");

        Assert.Equal("1", env["DEVDASHBOARD_APP_COUNT"]);
        Assert.Equal("orders", env["DEVDASHBOARD_APP_0_ID"]);
        Assert.True(env.ContainsKey("DEVDASHBOARD_APP_0_DAPR_HTTP"));
        Assert.Equal($"host.docker.internal:{grpcPort}", env["DEVDASHBOARD_APP_0_DAPR_GRPC"]);
        Assert.Equal($"host.docker.internal:{AllocatedPort(orders, "http")}", env["DEVDASHBOARD_APP_0_APP_ADDR"]);
    }

    [Fact]
    public async Task GrpcFallsBackToArg()
    {
        var (env, _) = await EvaluateAsync(builder =>
        {
            var orders = builder
                .AddExecutable("orders", "dotnet", ".")
                .WithHttpEndpoint(targetPort: 5000);

            // A sidecar without a `grpc`-named endpoint: only the --dapr-grpc-port argument identifies the endpoint.
            builder
                .AddExecutable("orders-sidecar", "dapr", ".")
                .WithArgs("run", "--app-id", "orders", "--dapr-http-port", "3500", "--dapr-grpc-port", "50123")
                .WithEndpoint(name: "http", port: 3500, targetPort: 3500, scheme: "http", isProxied: false)
                .WithEndpoint(name: "other", port: 50123, targetPort: 50123, scheme: "http", isProxied: false)
                .WithParentRelationship(orders);
        });

        Assert.EndsWith(":50123", env["DEVDASHBOARD_APP_0_DAPR_GRPC"]);
        // No --app-port here, so the app address falls back to the parent's http endpoint.
        Assert.EndsWith(":5000", env["DEVDASHBOARD_APP_0_APP_ADDR"]);
    }

    [Fact]
    public async Task AppAddrMatchesAppPortArg()
    {
        var (env, _) = await EvaluateAsync(builder =>
        {
            builder.AddDapr();

            // Two endpoints whose host ports differ from their target ports, so only the endpoint whose
            // *target* port equals --app-port (5001) is right, and the address must use its allocated host port.
            builder
                .AddExecutable("orders", "dotnet", ".")
                .WithEndpoint(name: "http", port: 15000, targetPort: 5000, scheme: "http", isProxied: false)
                .WithEndpoint(name: "internal", port: 15001, targetPort: 5001, scheme: "http", isProxied: false)
                .WithDaprSidecar(new DaprSidecarOptions { AppId = "orders", AppPort = 5001 });
        });

        var args = SidecarArgs;
        Assert.Contains("--app-port", args);
        Assert.Equal("5001", args[args.IndexOf("--app-port") + 1]);

        Assert.Equal("host.docker.internal:15001", env["DEVDASHBOARD_APP_0_APP_ADDR"]);
    }

    [Fact]
    public async Task NoStaleVariables()
    {
        var (env, _) = await EvaluateAsync(AddOrdersWithToolkitSidecar);

        Assert.False(env.ContainsKey("APP_ID"));
        Assert.False(env.ContainsKey("COMPONENT_FILE"));
    }

    // The last toolkit sidecar's materialized command-line args (tests run sequentially within this class).
    private static List<string> SidecarArgs = new();

    // The dashboard's materialized command-line args from the last EvaluateAsync.
    internal static List<string> DashboardArgs = new();

    internal static void AddOrdersWithToolkitSidecar(IDistributedApplicationBuilder builder)
    {
        builder.AddDapr();

        builder
            .AddExecutable("orders", "dotnet", ".")
            .WithHttpEndpoint(targetPort: 5000)
            .WithDaprSidecar(new DaprSidecarOptions { AppId = "orders", AppPort = 5000 });
    }

    /// <summary>
    ///     Builds the model, adds the dashboard, then evaluates the dashboard's environment callbacks the way Aspire
    ///     does at launch (<c>GetEnvironmentVariableValuesAsync</c>).
    /// </summary>
    internal static async Task<(IReadOnlyDictionary<string, string> Env, DistributedApplicationModel Model)> EvaluateAsync(
        Action<IDistributedApplicationBuilder> arrange,
        DiagridDashboardConfiguration? dashboardConfiguration = null,
        Action<DiagridDashboardResource>? configureDashboard = null,
        Func<IDistributedApplicationBuilder, DiagridDashboardResource, DistributedApplicationModel, IServiceProvider, Task>? start = null)
    {
        var builder = DistributedApplication.CreateBuilder();

        // Not an AppHost project, so Aspire's DCP options (normally injected by the AppHost SDK) must be supplied.
        // They are only validated, never launched, because the test publishes events but never starts the app.
        builder.Configuration["DcpPublisher:CliPath"] = Environment.ProcessPath;
        builder.Configuration["DcpPublisher:DashboardPath"] = AppContext.BaseDirectory;

        arrange(builder);

        var dashboard = builder.AddDiagridDashboard(configuration: dashboardConfiguration);
        configureDashboard?.Invoke(dashboard.Resource);

        // The toolkit adds its sidecar resources on BeforeStartEvent; publish it (without starting DCP) to materialize them.
        using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        // Aspire calls the eventing subscribers on startup; the toolkit's is the one that creates the "dapr run"
        // executable for each sidecar, so call it (and only it) by hand.
        var toolkitSubscribers = app.Services
            .GetServices<IDistributedApplicationEventingSubscriber>()
            .Where(subscriber => subscriber.GetType().Namespace!.StartsWith("CommunityToolkit", StringComparison.Ordinal));
        foreach (var subscriber in toolkitSubscribers)
            await subscriber.SubscribeAsync(builder.Eventing, builder.ExecutionContext, CancellationToken.None);

        await builder.Eventing.PublishAsync(new BeforeStartEvent(app.Services, model));

        // The toolkit registers a sidecar's endpoints while its command-line args are being built, which DCP does
        // before launch. Do the same here so the dashboard's callback finds them.
        var executionContext = new DistributedApplicationExecutionContext(
            new DistributedApplicationExecutionContextOptions(DistributedApplicationOperation.Run)
            {
                ServiceProvider = app.Services,
            });
        AllocateEndpoints(model); // the args refer to the app's endpoint, which must resolve
        foreach (var sidecar in model.Resources.Where(IsToolkitSidecar).ToList())
        {
            var argsConfig = await ExecutionConfigurationBuilder.Create(sidecar).WithArgumentsConfig().BuildAsync(executionContext);
            SidecarArgs = argsConfig.Arguments.Select(a => a.Value).ToList();
        }

        // Endpoint references only render once an endpoint is allocated. DCP does that at runtime, so do it here.
        AllocateEndpoints(model);

        // Aspire publishes BeforeResourceStartedEvent just before it starts the dashboard, after the above.
        if (start is not null)
            await start(builder, dashboard.Resource, model, app.Services);

        var configuration = await ExecutionConfigurationBuilder
            .Create(dashboard.Resource)
            .WithEnvironmentVariablesConfig()
            .BuildAsync(executionContext);
        var dashboardArgs = await ExecutionConfigurationBuilder.Create(dashboard.Resource).WithArgumentsConfig().BuildAsync(executionContext);
        DashboardArgs = dashboardArgs.Arguments.Select(a => a.Value).ToList();
        return (configuration.EnvironmentVariables.ToDictionary(pair => pair.Key, pair => pair.Value), model);
    }

    // The toolkit adds a marker resource "<app>-dapr" and the executable that runs `dapr run`, "<app>-dapr-cli".
    private static bool IsToolkitSidecar(IResource resource) =>
        resource is ExecutableResource && resource.Name.EndsWith("-dapr-cli", StringComparison.Ordinal);

    internal static void AllocateEndpoints(DistributedApplicationModel model)
    {
        var next = 40000;
        // note: resources named "unallocated-*" simulate endpoints Aspire has not allocated (yet).
        foreach (var resource in model.Resources.Where(resource => !resource.Name.StartsWith("unallocated-", StringComparison.Ordinal)))
        foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
        {
            var port = endpoint.Port ?? endpoint.TargetPort ?? next++;

            // The host's view of the endpoint...
            endpoint.AllocatedEndpoint ??= new AllocatedEndpoint(endpoint, "localhost", port);

            // A test may have set the container network allocation already (e.g. an Aspire container's own address).
            if (endpoint.AllAllocatedEndpoints.Any(entry => entry.NetworkID == KnownNetworkIdentifiers.DefaultAspireContainerNetwork))
                continue;

            // ...and the container network's view (the dashboard runs in a container by default), which Aspire
            // otherwise waits on forever for DCP to fill in.
            endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
                new AllocatedEndpoint(
                    endpoint, "host.docker.internal", port, EndpointBindingMode.SingleAddress,
                    targetPortExpression: null, KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
        }
    }

    internal static int AllocatedPort(IResource resource, string endpointName) =>
        resource.Annotations.OfType<EndpointAnnotation>().Single(endpoint => endpoint.Name == endpointName)
            .AllocatedEndpoint!.Port;
}
