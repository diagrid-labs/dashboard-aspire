# Dapr Dev Dashboard Aspire Integration

![NuGet Version](https://img.shields.io/nuget/v/Diagrid.Aspire.Hosting.Dashboard)

This package runs the Dapr Dev Dashboard, a local dev tool, as a container next to your Aspire resources. It finds your Dapr sidecars and their state store on its own, so most AppHosts need one line. The [Dapr Dev Dashboard docs](https://docs.diagrid.io/develop/local-development/dev-dashboard/) cover the dashboard itself.

Requires .NET 10 and Aspire 17.

## Quick start

Add this package to your AppHost, together with the packages the sample below uses:

```bash
dotnet add package Diagrid.Aspire.Hosting.Dashboard
dotnet add package Aspire.Hosting.Dotnet
dotnet add package CommunityToolkit.Aspire.Hosting.Dapr
```

Put the actor state store in a component file, for example `components/statestore.yaml`:

```yaml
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
    - name: redisPassword
      value: ""
    - name: actorStateStore
      value: "true"
```

Then call `AddDiagridDashboard` with no arguments, after your Dapr apps:

```csharp
using CommunityToolkit.Aspire.Hosting.Dapr;
using Diagrid.Aspire.Hosting.Dashboard;

var builder = DistributedApplication.CreateBuilder(args);

builder.AddDapr();

var redis = builder
    .AddContainer("redis", "redis", "7-alpine")
    .WithEndpoint(name: "tcp", port: 6380, targetPort: 6379);

builder
    .AddDotnetProject("myapp", "../MyApp/MyApp.csproj")
    .WithDaprSidecar(new DaprSidecarOptions { ResourcesPaths = [Path.Combine(builder.AppHostDirectory, "components")] })
    .WaitFor(redis);

builder.AddDiagridDashboard();

builder.Build().Run();
```

Give the store container a fixed host port that matches the address in the component file. `AddRedis()` would not work here, because it gets a random port and a password.

The dashboard shows up in the Aspire dashboard with an HTTP endpoint. The `AppHost` and `TestApi` projects in this repo are a working sample, with an actor and a workflow.

## What gets discovered and mounted

When the dashboard container starts, the integration:

- Looks at every Dapr sidecar in your AppHost and reads its `--resources-path` values. A sidecar without any uses `~/.dapr/components`.
- Mounts each folder read-only at `/dapr/resources/<n>`, counting from 0. The container gets `DEVDASHBOARD_RESOURCES_PATH` with these targets joined by `:`.
- Picks the actor state store (see below) and mounts a copy of it read-only at `/dapr/statestore`. The container gets `DEVDASHBOARD_STATESTORE_FILE` with the path of that copy.
- Sets `DEVDASHBOARD_APP_*` variables for each sidecar, so the dashboard knows the app ids and sidecar addresses.

The integration never writes to your component folders. The copy lives under `<AppHost>/obj/diagrid-dashboard/<resource name>/statestore/`. On a restart, it keeps the mounts and adds any new folders.

Inside the dashboard container, `localhost` is the container itself. So in the copy, a `localhost:<port>` address that belongs to an Aspire container resource (such as the Redis above) is rewritten to that container's address on the container network. The log of the dashboard resource lists every rewrite. Your original file stays as it is.

## Choosing the state store

The integration takes the first `state.*` component with `actorStateStore: "true"`. It searches the sidecars in order, and the files of each folder in ordinal order. If other flagged components differ from the one it picked, it logs a warning that names them.

To get a fixed choice, set `ComponentFile` to a path. A relative path is resolved against the AppHost directory. The file must exist, or startup fails.

```csharp
builder.AddDiagridDashboard(configuration: new DiagridDashboardConfiguration
{
    ComponentFile = "components/other-statestore.yaml",
});
```

If no store is found, the dashboard still starts, and the log says which folders were searched.

## Configuration

`DiagridDashboardConfiguration` has these options:

| Option | Default | Meaning |
|---|---|---|
| `Image` | `ghcr.io/diagridio/dev-dashboard` | Image to run, without a tag. |
| `Version` | `0.0.31` | Image tag. |
| `ContainerName` | the resource name | Fixed container name. |
| `Port` | ephemeral | Fixed host port for the HTTP endpoint. |
| `ComponentFile` | none | State store file to use instead of the discovered one. |

To run more than one dashboard, pass a name: `builder.AddDiagridDashboard("my-dashboard")`.

The integration sets `DEVDASHBOARD_MODE=aspire` and `DEVDASHBOARD_IN_CONTAINER=true` itself. You can add other `DEVDASHBOARD_*` variables with `WithEnvironment`, for example:

```csharp
builder.AddDiagridDashboard()
    .WithEnvironment("DEVDASHBOARD_TELEMETRY_OPTOUT", "true");
```

## Linux

The container reaches the host through `host.docker.internal`. The integration adds `--add-host host.docker.internal:host-gateway` for you.

Anything the dashboard needs on the host must listen on all interfaces, not only on `127.0.0.1`. The integration handles Aspire containers but not host processes. If a state store runs as a plain process or project, its address is not rewritten, so you need to make sure the container can reach it.

## File permissions

The dashboard runs as uid 65532. It cannot read files with mode `600` owned by another user. If a component folder or the state store file is unreadable, run `chmod 644` on the file, or `chmod 755` on the folder.

## Health check

The dashboard resource has an HTTP health check on `/api/health`. When the state store is unreachable, the resource can stay Unhealthy for about 30 seconds. Use `WaitFor(redis)` on your apps so the store is up first.

## Migrating from 1.x

2.0 targets `net10.0` and Aspire 17 only, and it only runs the dashboard as a container.

- `AddDiagridDashboard(stateComponent, ...)` is now `AddDiagridDashboard(name, configuration)`. Remove the `YamlSourceResource` and the `AddYamlFile` call. Put the state store in a component file that a sidecar already uses.
- `IDiagridDashboardLaunchMode`, `ContainerLaunchMode` and `ExecutableLaunchMode` are removed. Their container options (`Image`, `Version`, `ContainerName`) are on `DiagridDashboardConfiguration`.
- `DiagridDashboardConfiguration.AppId` and `ComponentsPath` are removed.
- `ComponentFile` used to be a filename inside the generated component folder. It is now a path to a component file, relative to the AppHost directory, that overrides the discovered state store.
- The `APP_ID` and `COMPONENT_FILE` variables are gone.
- The default image is now `ghcr.io/diagridio/dev-dashboard`, at version `0.0.31`.
