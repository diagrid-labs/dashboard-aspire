using System.Linq;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

[Collection("AppModelEvaluation")]
public class ContainerAddressMapTests
{
    private static void Allocate(IResource resource, string name, int hostPort, string? containerHost, int containerPort)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single(e => e.Name == name);
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", hostPort);

        if (containerHost is not null)
            endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(
                KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
                new AllocatedEndpoint(
                    endpoint, containerHost, containerPort, EndpointBindingMode.SingleAddress,
                    targetPortExpression: null, KnownNetworkIdentifiers.DefaultAspireContainerNetwork));
    }

    private static (DistributedApplicationModel Model, IResource Dashboard) Arrange(
        System.Action<IDistributedApplicationBuilder> arrange)
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.Configuration["DcpPublisher:CliPath"] = System.Environment.ProcessPath;
        builder.Configuration["DcpPublisher:DashboardPath"] = System.AppContext.BaseDirectory;
        arrange(builder);
        var dashboard = builder.AddContainer("dashboard", "dash").WithHttpEndpoint(targetPort: 8080, name: "http");
        Allocate(dashboard.Resource, "http", 8088, "dashboard", 8080);

        using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        return (model, dashboard.Resource);
    }

    [Fact]
    public void MapsContainerHostPortToContainerNetwork()
    {
        var (model, dashboard) = Arrange(builder =>
        {
            var redis = builder.AddContainer("redis", "redis").WithEndpoint(name: "tcp", targetPort: 6379, port: 6380, isProxied: true);
            Allocate(redis.Resource, "tcp", 6380, "redis", 6379);
        });

        var map = ContainerAddressMap.Build(model, dashboard);

        Assert.Equal(("redis", 6379), Assert.Single(map).Value);
        Assert.Equal(6380, Assert.Single(map).Key);
    }

    [Fact]
    public void ExecutablePortNotMapped()
    {
        var (model, dashboard) = Arrange(builder =>
        {
            var app = builder.AddExecutable("orders", "dotnet", ".").WithEndpoint(name: "http", port: 5000, targetPort: 5000, isProxied: false);
            Allocate(app.Resource, "http", 5000, "orders", 5000);
        });

        Assert.Empty(ContainerAddressMap.Build(model, dashboard));
    }

    [Fact]
    public void DashboardExcluded()
    {
        var (model, dashboard) = Arrange(_ => { });

        Assert.Empty(ContainerAddressMap.Build(model, dashboard));
    }

    [Fact]
    public void EndpointWithoutContainerNetworkAllocationSkipped()
    {
        var (model, dashboard) = Arrange(builder =>
        {
            var redis = builder.AddContainer("redis", "redis").WithEndpoint(name: "tcp", targetPort: 6379, port: 6380, isProxied: true);
            Allocate(redis.Resource, "tcp", 6380, null, 0);
        });

        Assert.Empty(ContainerAddressMap.Build(model, dashboard));
    }
}
