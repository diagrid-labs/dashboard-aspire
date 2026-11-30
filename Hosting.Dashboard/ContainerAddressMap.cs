using System;
using System.Collections.Generic;
using System.Linq;
using Aspire.Hosting.ApplicationModel;

namespace Diagrid.Aspire.Hosting.Dashboard;

/// <summary>
///     Maps the host ports Aspire publishes for container resources to the same endpoints' addresses on Aspire's
///     container network, which is where the dashboard container can reach them.
/// </summary>
internal static class ContainerAddressMap
{
    /// <summary>
    ///     For every <see cref="ContainerResource" /> endpoint (except those of <paramref name="exclude" />) that has a
    ///     localhost allocation: host port to the <c>(Host, Port)</c> already allocated on the container network.
    ///     Reads the allocations synchronously and never waits for one, because endpoints that are not allocated yet
    ///     (for instance the container tunnel of an executable) would never complete.
    /// </summary>
    internal static IReadOnlyDictionary<int, (string Host, int Port)> Build(
        DistributedApplicationModel model, IResource exclude)
    {
        var map = new Dictionary<int, (string Host, int Port)>();

        foreach (var resource in model.Resources.OfType<ContainerResource>())
        {
            if (ReferenceEquals(resource, exclude))
                continue;

            foreach (var endpoint in resource.Annotations.OfType<EndpointAnnotation>())
            {
                if (endpoint.AllocatedEndpoint is not { } hostEndpoint)
                    continue;

                if (TryGetContainerNetworkEndpoint(endpoint) is { } containerEndpoint)
                    map[hostEndpoint.Port] = (containerEndpoint.Address, containerEndpoint.Port);
            }
        }

        return map;
    }

    private static AllocatedEndpoint? TryGetContainerNetworkEndpoint(EndpointAnnotation endpoint)
    {
        foreach (var entry in endpoint.AllAllocatedEndpoints)
        {
            if (entry.NetworkID != KnownNetworkIdentifiers.DefaultAspireContainerNetwork)
                continue;

            try
            {
                // note: IsValueSet guards the read, so GetValueAsync is already completed and cannot block.
                return entry.Snapshot.IsValueSet ? entry.Snapshot.GetValueAsync().GetAwaiter().GetResult() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }
}
