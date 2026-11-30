using CommunityToolkit.Aspire.Hosting.Dapr;
using Diagrid.Aspire.Hosting.Dashboard;

var builder = DistributedApplication.CreateBuilder(args);

builder.AddDapr();

// A plain container, so there is no password or TLS to configure. Host port 6380 avoids a local Redis on 6379.
var redis = builder
    .AddContainer("redis", "redis", "7-alpine")
    .WithEndpoint(name: "tcp", port: 6380, targetPort: 6379);

builder
    .AddDotnetProject("testapi", Path.Combine(builder.AppHostDirectory, "..", "TestApi", "TestApi.csproj"))
    .WithDaprSidecar(new DaprSidecarOptions
    {
        ResourcesPaths = [Path.Combine(builder.AppHostDirectory, "components")],
    })
    .WaitFor(redis);

// Finds the sidecar, its component folder and the actor state store by itself.
builder.AddDiagridDashboard();

builder.Build().Run();
