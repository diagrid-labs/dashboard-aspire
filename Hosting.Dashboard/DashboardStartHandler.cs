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
            var (args, failure) = await DaprSidecarDiscovery.TryMaterializeArgsAsync(sidecar, ct);
            if (failure is not null)
            {
                // note: without its args we can't tell which folders the sidecar reads. Falling back to ~/.dapr/components
                // could pick a store the sidecar never uses, so we skip it instead.
                logger.LogWarning(
                    "could not read the arguments of sidecar {Sidecar} ({Reason}); skipping its component folders",
                    sidecar.Name, failure.Message);
                continue;
            }

            var workingDirectory = sidecar is ExecutableResource { WorkingDirectory: { Length: > 0 } directory }
                ? directory
                : Directory.GetCurrentDirectory();

            perSidecar.Add(ResourcePathCollector.ForSidecar(
                DaprSidecarDiscovery.GetArgValues(args, "--resources-path"), workingDirectory, daprHomeComponents));
        }

        var folders = ResourcePathCollector.Normalize(perSidecar.SelectMany(paths => paths), OperatingSystem.IsWindows());

        // 2. Mount. A restart keeps every mount it already added and only adds the missing folders.
        dashboard.ResourcesPathTargets = MountResourceFolders(dashboard, folders, logger);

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
            // note: an existing statestore mount from an earlier start is kept (restarts never drop mounts).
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

    // note: keeps every /dapr/resources/<n> mount already on the dashboard, gives each newly wanted folder the next
    // unused n and removes nothing. Returns the targets of the whole mounted set in n order. When the wanted folders
    // differ from what is mounted, logs the difference.
    private static IReadOnlyList<string> MountResourceFolders(
        DiagridDashboardResource dashboard, IReadOnlyList<string> wanted, ILogger logger)
    {
        var mounted = new SortedDictionary<int, ContainerMountAnnotation>();
        foreach (var mount in dashboard.Annotations.OfType<ContainerMountAnnotation>())
            if (mount.Target.StartsWith(ResourcesTargetPrefix, StringComparison.Ordinal)
                && int.TryParse(mount.Target.AsSpan(ResourcesTargetPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                mounted[n] = mount;

        var added = new List<string>();
        var next = mounted.Count == 0 ? 0 : mounted.Keys.Max() + 1;
        foreach (var folder in wanted)
        {
            if (mounted.Values.Any(mount => string.Equals(mount.Source, folder, StringComparison.Ordinal)))
                continue;

            var mount = new ContainerMountAnnotation(folder, ResourcesTargetPrefix + next.ToString(CultureInfo.InvariantCulture), ContainerMountType.BindMount, isReadOnly: true);
            dashboard.Annotations.Add(mount);
            mounted[next++] = mount;
            added.Add(folder);
        }

        var kept = mounted.Values
            .Select(mount => mount.Source)
            .Where(source => !wanted.Contains(source, StringComparer.Ordinal))
            .ToList();

        if (added.Count > 0 && mounted.Count > added.Count || kept.Count > 0)
            logger.LogInformation(
                "resources folders changed since the last start; added: {Added}; no longer wanted but still mounted: {Kept}",
                added.Count == 0 ? "none" : string.Join(", ", added),
                kept.Count == 0 ? "none" : string.Join(", ", kept));

        return mounted.Values.Select(mount => mount.Target).ToList();
    }

    // note: keeps a mount that is already identical, drops our own stale ones and adds the missing ones.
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
