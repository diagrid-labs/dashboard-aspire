using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Diagrid.Aspire.Hosting.Dashboard;

/// <summary>
///     Runs just before the dashboard container starts, when the Dapr sidecars exist: mounts the sidecars' component
///     folders and a container-side copy of the actor state store component into the dashboard.
/// </summary>
internal static class DashboardStartHandler
{
    private const string ResourcesTargetPrefix = "/dapr/resources/";
    private const string StateStoreTarget = "/dapr/statestore";

    internal static async Task OnBeforeStartAsync(
        DiagridDashboardResource dashboard,
        DistributedApplicationModel model,
        IServiceProvider services,
        CancellationToken ct,
        string? daprHomeComponents = null)
    {
        var logger = services.GetRequiredService<ResourceLoggerService>().GetLogger(dashboard);
        daprHomeComponents ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dapr", "components");

        // 1. Collect. Per-sidecar lists are kept un-nested for the picker; the mounts use the normalized union.
        var perSidecar = new List<IReadOnlyList<string>>();
        foreach (var sidecar in model.Resources.Where(DaprSidecarDiscovery.IsDaprSidecar))
        {
            var args = await DaprSidecarDiscovery.MaterializeArgsAsync(sidecar, ct);
            var workingDirectory = sidecar is ExecutableResource { WorkingDirectory: { Length: > 0 } directory }
                ? directory
                : Directory.GetCurrentDirectory();

            perSidecar.Add(ResourcePathCollector.ForSidecar(
                DaprSidecarDiscovery.GetArgValues(args, "--resources-path"), workingDirectory, daprHomeComponents));
        }

        var folders = ResourcePathCollector.Normalize(perSidecar.SelectMany(paths => paths), OperatingSystem.IsWindows());

        // 2. Mount.
        var resourceTargets = folders.Select((_, index) => ResourcesTargetPrefix + index.ToString(CultureInfo.InvariantCulture)).ToList();
        var wantedMounts = folders.Select((folder, index) => (Source: folder, Target: resourceTargets[index])).ToList();
        SyncMounts(dashboard, target => target.StartsWith(ResourcesTargetPrefix, StringComparison.Ordinal), wantedMounts);
        dashboard.ResourcesPathTargets = resourceTargets;

        // 3. Choose the store.
        string? storeFile;
        IReadOnlyList<string> others = [];
        if (dashboard.Configuration.ComponentFile is { } componentFile)
        {
            storeFile = Path.GetFullPath(componentFile, GetAppHostDirectory(services));
            if (!File.Exists(storeFile))
                throw new DistributedApplicationException($"Diagrid dashboard: ComponentFile '{componentFile}' does not exist");
        }
        else if (StateStorePicker.Pick(perSidecar) is { } choice)
        {
            storeFile = choice.FilePath;
            others = choice.OtherFlaggedFiles;
        }
        else
            storeFile = null;

        // 4. No store.
        if (storeFile is null)
        {
            dashboard.StateStoreFileTarget = null;
            SyncMounts(dashboard, target => target == StateStoreTarget, []);
            logger.LogInformation("no actorStateStore component found in {Paths}", string.Join(", ", folders));
            return;
        }

        // 5. Several stores.
        if (others.Count > 0)
            logger.LogWarning(
                "using actor state store {File}; also flagged: {Others}. Set ComponentFile to choose.",
                storeFile, string.Join(", ", others));

        // 6. Write the copy. Only the generated folder is ever written to.
        var storeDirectory = Path.Combine(dashboard.GeneratedDirectory, "statestore");
        Directory.CreateDirectory(storeDirectory);
        foreach (var stale in Directory.EnumerateFiles(storeDirectory)
                     .Where(file => file.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                                    || file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
            File.Delete(stale);

        var map = ContainerAddressMap.Build(model, dashboard);
        var (yaml, rewrites) = ComponentAddressRewriter.Rewrite(await File.ReadAllTextAsync(storeFile, ct), map);
        var fileName = Path.GetFileName(storeFile);
        await File.WriteAllTextAsync(Path.Combine(storeDirectory, fileName), yaml, ct);

        // 7. Mount the copy.
        SyncMounts(dashboard, target => target == StateStoreTarget, [(storeDirectory, StateStoreTarget)]);
        dashboard.StateStoreFileTarget = $"{StateStoreTarget}/{fileName}";

        // 8. Report.
        logger.LogInformation("actor state store {Source} → {Target}", storeFile, dashboard.StateStoreFileTarget);
        foreach (var rewrite in rewrites)
            logger.LogInformation("{From} → {To}", rewrite.From, rewrite.To);
    }

    // note: keeps mounts that are already identical, drops our own stale ones and adds the missing ones, so a restart
    // (which publishes the event again) neither duplicates nor leaves old mounts behind.
    private static void SyncMounts(
        DiagridDashboardResource dashboard,
        Func<string, bool> isOurs,
        IReadOnlyList<(string Source, string Target)> wanted)
    {
        var existing = dashboard.Annotations.OfType<ContainerMountAnnotation>().ToList();

        foreach (var mount in existing.Where(mount => isOurs(mount.Target)))
            if (!wanted.Any(w => IsIdentical(mount, w.Source, w.Target)))
                dashboard.Annotations.Remove(mount);

        foreach (var (source, target) in wanted)
            if (!existing.Any(mount => IsIdentical(mount, source, target)))
                dashboard.Annotations.Add(new ContainerMountAnnotation(source, target, ContainerMountType.BindMount, isReadOnly: true));
    }

    private static bool IsIdentical(ContainerMountAnnotation mount, string source, string target) =>
        mount.Type == ContainerMountType.BindMount
        && mount.IsReadOnly
        && string.Equals(mount.Source, source, StringComparison.Ordinal)
        && string.Equals(mount.Target, target, StringComparison.Ordinal);

    private static string GetAppHostDirectory(IServiceProvider services) =>
        services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["AppHost:Directory"]
        ?? Directory.GetCurrentDirectory();
}
