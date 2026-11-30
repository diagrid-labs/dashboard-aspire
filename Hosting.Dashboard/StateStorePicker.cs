using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Diagrid.Aspire.Hosting.Dashboard;

internal sealed record StoreChoice(string FilePath, IReadOnlyList<string> OtherFlaggedFiles);

/// <summary>
///     Finds the Dapr state store component flagged <c>actorStateStore: true</c> in the sidecars' component folders.
/// </summary>
internal static class StateStorePicker
{
    /// <summary>
    ///     The first flagged state store, searching sidecars in the given order and each folder's files recursively in
    ///     ordinal order. Other flagged files with different content are reported so the caller can warn.
    /// </summary>
    internal static StoreChoice? Pick(IReadOnlyList<IReadOnlyList<string>> pathsPerSidecar)
    {
        var matches = new List<string>();

        foreach (var folder in pathsPerSidecar.SelectMany(paths => paths))
        {
            if (!Directory.Exists(folder))
                continue;

            var files = Directory
                .EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(file => file.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                               || file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => Path.GetRelativePath(folder, file), StringComparer.Ordinal);

            foreach (var file in files)
                if (IsFlaggedActorStateStore(file))
                    matches.Add(file);
        }

        if (matches.Count == 0)
            return null;

        var winner = matches[0];
        var winnerContent = File.ReadAllText(winner);

        var others = matches
            .Skip(1)
            .Where(file => !string.Equals(file, winner, StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file) != winnerContent)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new StoreChoice(winner, others);
    }

    private static bool IsFlaggedActorStateStore(string file)
    {
        try
        {
            var yaml = new YamlStream();
            using (var reader = new StreamReader(file))
                yaml.Load(reader);

            // note: a file may hold several documents separated by ---; any of them can be the store.
            foreach (var document in yaml.Documents)
            {
                if (document.RootNode is not YamlMappingNode root)
                    continue;

                if (Scalar(root, "kind") != "Component" || Child(root, "spec") is not YamlMappingNode spec)
                    continue;

                if (Scalar(spec, "type") is not { } type || !type.StartsWith("state.", StringComparison.Ordinal))
                    continue;

                if (Child(spec, "metadata") is not YamlSequenceNode metadata)
                    continue;

                if (metadata.Children.OfType<YamlMappingNode>().Any(entry =>
                        Scalar(entry, "name") == "actorStateStore"
                        && string.Equals(Scalar(entry, "value"), "true", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }
        catch (Exception)
        {
            // note: unreadable or invalid YAML (e.g. a Helm template) is simply not a component we can use.
        }

        return false;
    }

    private static YamlNode? Child(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string? Scalar(YamlMappingNode node, string key) => (Child(node, key) as YamlScalarNode)?.Value;
}
