using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Diagrid.Aspire.Hosting.Dashboard;

/// <summary>
///     Works out which component folders a Dapr sidecar reads, so the dashboard can mount them.
/// </summary>
internal static class ResourcePathCollector
{
    /// <summary>
    ///     A sidecar's <c>--resources-path</c> values (relative ones resolved against <paramref name="workingDirectory"/>),
    ///     or <paramref name="daprHomeComponents"/> when it has none. Folders that don't exist are dropped.
    /// </summary>
    internal static IReadOnlyList<string> ForSidecar(
        IReadOnlyList<string> resourcesPathArgs,
        string workingDirectory,
        string daprHomeComponents)
    {
        // note: with no flag, daprd falls back to ~/.dapr/components, so that is what the sidecar actually reads.
        IEnumerable<string> candidates = resourcesPathArgs.Count == 0
            ? [daprHomeComponents]
            : resourcesPathArgs.Select(path => Path.GetFullPath(path, workingDirectory));

        // note: the toolkit keeps ResourcesPaths in a hash set, so the argument order differs per process. Sorting keeps
        // the store pick stable between runs.
        return candidates.Where(Directory.Exists).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Full paths, deduplicated, with any path nested under another kept path removed. First-seen order is kept.
    /// </summary>
    internal static IReadOnlyList<string> Normalize(IEnumerable<string> paths, bool ignoreCase)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        var distinct = paths
            .Select(path => TrimSeparator(Path.GetFullPath(path)))
            .Distinct(comparer)
            .ToList();

        return distinct
            .Where(path => !distinct.Any(other =>
                !ReferenceEquals(other, path) && IsNestedUnder(path, other, comparison)))
            .ToList();
    }

    private static bool IsNestedUnder(string path, string parent, StringComparison comparison) =>
        path.StartsWith(parent + Path.DirectorySeparatorChar, comparison);

    private static string TrimSeparator(string path)
    {
        var root = Path.GetPathRoot(path);
        return path.Length > (root?.Length ?? 0) ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
    }
}
