using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Aspire.Hosting.Dapr;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

[Collection("AppModelEvaluation")]
public sealed class DashboardStartHandlerTests : IDisposable
{
    private const string FlaggedStore = """
        apiVersion: dapr.io/v1alpha1
        kind: Component
        metadata:
          name: statestore
        spec:
          type: state.redis
          version: v1
          metadata:
          - name: redisHost
            value: localhost:6380
          - name: actorStateStore
            value: "true"
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dashboard-start-" + Guid.NewGuid().ToString("N"));

    private string Dir(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private string Generated => Path.Combine(_root, "generated");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static Action<IDistributedApplicationBuilder> Orders(params string[] resourcesPaths) => builder =>
    {
        builder.AddDapr();
        builder
            .AddExecutable("orders", "dotnet", ".")
            .WithHttpEndpoint(targetPort: 5000)
            .WithDaprSidecar(new DaprSidecarOptions { AppId = "orders", AppPort = 5000, ResourcesPaths = resourcesPaths.ToImmutableHashSet() });
    };

    // Runs the handler directly (to pass a fake dapr home) the given number of times.
    private Task<(IReadOnlyDictionary<string, string> Env, DistributedApplicationModel Model)> StartAsync(
        Action<IDistributedApplicationBuilder> arrange,
        string? home = null,
        int times = 1,
        DiagridDashboardConfiguration? configuration = null,
        bool viaEvent = false) =>
        DaprSidecarDiscoveryTests.EvaluateAsync(
            arrange,
            configuration,
            dashboard => dashboard.GeneratedDirectory = Generated,
            async (builder, dashboard, model, services) =>
            {
                for (var i = 0; i < times; i++)
                    if (viaEvent)
                        await builder.Eventing.PublishAsync(new BeforeResourceStartedEvent(dashboard, services));
                    else
                        await DashboardStartHandler.OnBeforeStartAsync(
                            dashboard, model, services, CancellationToken.None, home ?? Dir("empty-home"));
            });

    private static IEnumerable<ContainerMountAnnotation> Mounts(IResource dashboard) =>
        dashboard.Annotations.OfType<ContainerMountAnnotation>();

    private static IResource DashboardOf(DistributedApplicationModel model) =>
        model.Resources.Single(resource => resource.Name == "diagrid-dashboard");

    [Fact]
    public async Task MountsSidecarResourcesPathReadOnly()
    {
        var dir = Dir("components");

        var (env, model) = await StartAsync(Orders(dir));

        var mount = Assert.Single(Mounts(DashboardOf(model)));
        Assert.Equal(dir, mount.Source);
        Assert.Equal("/dapr/resources/0", mount.Target);
        Assert.True(mount.IsReadOnly);
        Assert.Equal("/dapr/resources/0", env["DEVDASHBOARD_RESOURCES_PATH"]);
    }

    [Fact]
    public async Task TwoSidecarsTwoFolders()
    {
        var a = Dir("a");
        var b = Dir("b");

        var (env, _) = await StartAsync(builder =>
        {
            builder.AddDapr();
            builder.AddExecutable("orders", "dotnet", ".").WithHttpEndpoint(targetPort: 5000)
                .WithDaprSidecar(new DaprSidecarOptions { AppId = "orders", ResourcesPaths = ImmutableHashSet.Create(a) });
            builder.AddExecutable("billing", "dotnet", ".").WithHttpEndpoint(targetPort: 5001)
                .WithDaprSidecar(new DaprSidecarOptions { AppId = "billing", ResourcesPaths = ImmutableHashSet.Create(b) });
        });

        Assert.Equal("/dapr/resources/0:/dapr/resources/1", env["DEVDASHBOARD_RESOURCES_PATH"]);
    }

    [Fact]
    public async Task PlainSidecarMountsDaprHome()
    {
        var home = Dir("home");
        File.WriteAllText(Path.Combine(home, "statestore.yaml"), FlaggedStore);

        var (env, model) = await StartAsync(Orders(), home);

        Assert.Contains(Mounts(DashboardOf(model)), mount => mount.Source == home && mount.Target == "/dapr/resources/0");
        Assert.Equal("/dapr/statestore/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
    }

    [Fact]
    public async Task StoreCopyRewritesAspireContainer()
    {
        var dir = Dir("components");
        var original = Path.Combine(dir, "statestore.yaml");
        File.WriteAllText(original, FlaggedStore);
        var before = File.ReadAllBytes(original);

        var (env, model) = await StartAsync(builder =>
        {
            Orders(dir)(builder);
            var redis = builder.AddContainer("redis", "redis").WithEndpoint(name: "tcp", targetPort: 6379, port: 6380, isProxied: true);
            var endpoint = redis.Resource.Annotations.OfType<EndpointAnnotation>().Single();
            endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", 6380);
            endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
                new AllocatedEndpoint(
                    endpoint, "redis", 6379, EndpointBindingMode.SingleAddress,
                    targetPortExpression: null, KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
        });

        var copy = File.ReadAllText(Path.Combine(Generated, "statestore", "statestore.yaml"));
        Assert.Contains("redis:6379", copy);
        Assert.DoesNotContain("localhost:6380", copy);
        Assert.Equal(before, File.ReadAllBytes(original));

        var mount = Mounts(DashboardOf(model)).Single(m => m.Target == "/dapr/statestore");
        Assert.Equal(Path.Combine(Generated, "statestore"), mount.Source);
        Assert.True(mount.IsReadOnly);
        Assert.Equal("/dapr/statestore/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
    }

    [Fact]
    public async Task NoFlaggedStoreNoStoreFile()
    {
        var dir = Dir("components");
        File.WriteAllText(Path.Combine(dir, "pubsub.yaml"), "apiVersion: dapr.io/v1alpha1\nkind: Component\nmetadata:\n  name: p\nspec:\n  type: pubsub.redis\n  version: v1\n");

        var (env, model) = await StartAsync(Orders(dir));

        Assert.False(env.ContainsKey("DEVDASHBOARD_STATESTORE_FILE"));
        Assert.DoesNotContain(Mounts(DashboardOf(model)), mount => mount.Target == "/dapr/statestore");
    }

    [Fact]
    public async Task ComponentFileOverridesPick()
    {
        var dir = Dir("components");
        File.WriteAllText(Path.Combine(dir, "a-flagged.yaml"), FlaggedStore);
        var chosen = Path.Combine(Dir("elsewhere"), "chosen.yaml");
        File.WriteAllText(chosen, FlaggedStore.Replace("name: statestore", "name: chosen"));

        var (env, _) = await StartAsync(Orders(dir), configuration: new DiagridDashboardConfiguration { ComponentFile = chosen });

        Assert.Equal("/dapr/statestore/chosen.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
        Assert.Contains("name: chosen", File.ReadAllText(Path.Combine(Generated, "statestore", "chosen.yaml")));
    }

    [Fact]
    public async Task MissingComponentFileThrows()
    {
        var missing = Path.Combine(_root, "nope.yaml");

        var exception = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
            StartAsync(Orders(Dir("components")), configuration: new DiagridDashboardConfiguration { ComponentFile = missing }));

        Assert.Equal($"Diagrid dashboard: ComponentFile '{missing}' does not exist", exception.Message);
    }

    [Fact]
    public async Task HandlerIsIdempotentOnRestart()
    {
        var dir = Dir("components");
        File.WriteAllText(Path.Combine(dir, "statestore.yaml"), FlaggedStore);

        var (env, model) = await StartAsync(Orders(dir), times: 2, viaEvent: true);

        var mounts = Mounts(DashboardOf(model)).ToList();
        Assert.Equal(2, mounts.Count);
        Assert.Single(mounts, m => m.Target == "/dapr/resources/0");
        Assert.Single(mounts, m => m.Target == "/dapr/statestore");
        Assert.Equal("/dapr/resources/0", env["DEVDASHBOARD_RESOURCES_PATH"]);
        Assert.Equal("/dapr/statestore/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
    }

    // Runs the handler once, swaps the sidecar for one that uses `secondFolder` (or none), runs it again and returns
    // the dashboard's env plus the log lines the second run wrote.
    private Task<(IReadOnlyDictionary<string, string> Env, DistributedApplicationModel Model)> RestartWithAsync(
        string firstFolder, string secondFolder, List<string> secondRunLog) =>
        DaprSidecarDiscoveryTests.EvaluateAsync(
            Orders(firstFolder),
            null,
            dashboard => dashboard.GeneratedDirectory = Generated,
            async (builder, dashboard, model, services) =>
            {
                var home = Dir("empty-home");
                await DashboardStartHandler.OnBeforeStartAsync(dashboard, model, services, CancellationToken.None, home);

                foreach (var sidecar in model.Resources.Where(DaprSidecarDiscovery.IsDaprSidecar).ToList())
                    builder.Resources.Remove(sidecar);
                builder.AddExecutable("second-sidecar", "dapr", ".")
                    .WithArgs("run", "--app-id", "second", "--resources-path", secondFolder)
                    .WithEndpoint(name: "http", port: 3501, targetPort: 3501, scheme: "http", isProxied: false);
                DaprSidecarDiscoveryTests.AllocateEndpoints(model);

                var logger = services.GetRequiredService<ResourceLoggerService>();
                using var cts = new CancellationTokenSource();
                var watcher = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (var batch in logger.WatchAsync(dashboard).WithCancellation(cts.Token))
                            secondRunLog.AddRange(batch.Select(line => line.Content));
                    }
                    catch (OperationCanceledException) { }
                });
                await Task.Delay(200);
                await DashboardStartHandler.OnBeforeStartAsync(dashboard, model, services, CancellationToken.None, home);
                await Task.Delay(500);
                cts.Cancel();
                await Task.WhenAny(watcher, Task.Delay(2000));
            });

    [Fact]
    public async Task RestartWithChangedFoldersKeepsMountsAndLogs()
    {
        var a = Dir("a");
        var b = Dir("b");
        var log = new List<string>();

        var (env, model) = await RestartWithAsync(a, b, log);

        var mounts = Mounts(DashboardOf(model)).ToList();
        Assert.Equal(2, mounts.Count);
        Assert.Contains(mounts, m => m.Source == a && m.Target == "/dapr/resources/0");
        Assert.Contains(mounts, m => m.Source == b && m.Target == "/dapr/resources/1");
        Assert.Equal("/dapr/resources/0:/dapr/resources/1", env["DEVDASHBOARD_RESOURCES_PATH"]);
        Assert.Contains(log, line => line.Contains(b) && line.Contains(a));
    }

    [Fact]
    public async Task RestartWithoutStoreKeepsStatestoreMountButNoEnv()
    {
        var a = Dir("a");
        var b = Dir("b");
        File.WriteAllText(Path.Combine(a, "statestore.yaml"), FlaggedStore);

        var (env, model) = await RestartWithAsync(a, b, new List<string>());

        Assert.Single(Mounts(DashboardOf(model)), m => m.Target == "/dapr/statestore");
        Assert.False(env.ContainsKey("DEVDASHBOARD_STATESTORE_FILE"));
    }

    [Fact]
    public async Task ContainerWithoutHostAllocationIgnored()
    {
        var dir = Dir("components");
        File.WriteAllText(Path.Combine(dir, "statestore.yaml"), FlaggedStore);

        var (env, _) = await StartAsync(builder =>
        {
            Orders(dir)(builder);
            builder.AddContainer("unallocated-redis", "redis").WithEndpoint(name: "tcp", targetPort: 6379, port: 6380, isProxied: true);
        }).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("/dapr/statestore/statestore.yaml", env["DEVDASHBOARD_STATESTORE_FILE"]);
        Assert.Equal(FlaggedStore, File.ReadAllText(Path.Combine(Generated, "statestore", "statestore.yaml")));
    }

    [Fact]
    public async Task SidecarWhoseArgsFailDoesNotFallBackToDaprHome()
    {
        if (OperatingSystem.IsWindows())
            return;

        var home = Dir("home-components");
        File.WriteAllText(Path.Combine(home, "statestore.yaml"), FlaggedStore);
        var log = new List<string>();

        var (env, model) = await DaprSidecarDiscoveryTests.EvaluateAsync(
            builder => builder
                .AddExecutable("broken-sidecar", "dapr", ".")
                .WithArgs(_ => throw new InvalidOperationException("args boom"))
                .WithEndpoint(name: "http", port: 3501, targetPort: 3501, scheme: "http", isProxied: false),
            null,
            dashboard => dashboard.GeneratedDirectory = Generated,
            async (builder, dashboard, model, services) =>
            {
                var logger = services.GetRequiredService<ResourceLoggerService>();
                using var cts = new CancellationTokenSource();
                var watcher = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (var batch in logger.WatchAsync(dashboard).WithCancellation(cts.Token))
                            log.AddRange(batch.Select(line => line.Content));
                    }
                    catch (OperationCanceledException) { }
                });
                await Task.Delay(200);
                await DashboardStartHandler.OnBeforeStartAsync(dashboard, model, services, CancellationToken.None, home);
                await Task.Delay(500);
                cts.Cancel();
                await Task.WhenAny(watcher, Task.Delay(2000));
            });

        Assert.Empty(Mounts(DashboardOf(model)));
        Assert.False(env.ContainsKey("DEVDASHBOARD_STATESTORE_FILE"));
        Assert.Contains(log, line => line.Contains("broken-sidecar") && line.Contains("args boom"));
    }
}
