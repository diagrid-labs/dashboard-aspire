using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Diagrid.Aspire.Hosting.Dashboard;

internal sealed record Rewrite(string From, string To);

/// <summary>
///     Rewrites loopback addresses in a Dapr component's <c>spec.metadata[].value</c> entries that point at ports
///     Aspire published for containers, so they point at the container's address on the container network instead.
/// </summary>
internal static partial class ComponentAddressRewriter
{
    // note: the look-behind keeps `mylocalhost:1` and `a.localhost:1` from matching.
    [GeneratedRegex(@"(?<![\w.\-])(localhost|127\.0\.0\.1|\[::1\]):(\d+)(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex AddressPattern();

    [GeneratedRegex(@"([;\s]+)")]
    private static partial Regex SeparatorPattern();

    /// <summary>
    ///     Rewrites only <c>spec.metadata[].value</c> scalars. Returns the new YAML text and what changed. The text is
    ///     re-serialized, so comments do not survive.
    /// </summary>
    internal static (string Yaml, IReadOnlyList<Rewrite> Rewrites) Rewrite(
        string yaml, IReadOnlyDictionary<int, (string Host, int Port)> map)
    {
        var rewrites = new List<Rewrite>();
        var stream = new YamlStream();
        using (var reader = new StringReader(yaml))
            stream.Load(reader);

        foreach (var document in stream.Documents)
        {
            if (document.RootNode is not YamlMappingNode root
                || Child(root, "spec") is not YamlMappingNode spec
                || Child(spec, "metadata") is not YamlSequenceNode metadata)
                continue;

            foreach (var entry in metadata.Children.OfType<YamlMappingNode>())
            {
                // note: entries with a secretKeyRef have no `value` scalar, so they are never touched.
                if (Child(entry, "value") is YamlScalarNode { Value: { } value } scalar)
                    scalar.Value = RewriteValue(value, map, rewrites);
            }
        }

        if (rewrites.Count == 0)
            return (yaml, rewrites);

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        return (writer.ToString(), rewrites);
    }

    private static string RewriteValue(
        string value, IReadOnlyDictionary<int, (string Host, int Port)> map, List<Rewrite> rewrites)
    {
        var result = AddressPattern().Replace(value, match =>
        {
            if (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || !map.TryGetValue(port, out var target))
                return match.Value;

            var replacement = $"{target.Host}:{target.Port}";
            rewrites.Add(new Rewrite(match.Value, replacement));
            return replacement;
        });

        return value.Contains('=') ? RewriteKeyValues(result, map, rewrites) : result;
    }

    // Connection strings such as `host=localhost user=u port=5433`: pairs split on `;` or whitespace.
    private static string RewriteKeyValues(
        string value, IReadOnlyDictionary<int, (string Host, int Port)> map, List<Rewrite> rewrites)
    {
        var parts = SeparatorPattern().Split(value);
        int? hostIndex = null, portIndex = null;
        string? hostText = null;
        (string Host, int Port) target = default;
        var port = 0;

        for (var i = 0; i < parts.Length; i += 2)
        {
            var equals = parts[i].IndexOf('=');
            if (equals <= 0)
                continue;

            var key = parts[i][..equals];
            var text = parts[i][(equals + 1)..];

            if (hostIndex is null && key.Equals("host", StringComparison.OrdinalIgnoreCase) && IsLoopback(text))
            {
                hostIndex = i;
                hostText = text;
            }
            else if (portIndex is null && key.Equals("port", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                     && map.TryGetValue(port, out target))
            {
                portIndex = i;
            }
        }

        if (hostIndex is not { } h || portIndex is not { } p)
            return value;

        parts[h] = parts[h][..(parts[h].IndexOf('=') + 1)] + target.Host;
        parts[p] = parts[p][..(parts[p].IndexOf('=') + 1)] + target.Port.ToString(CultureInfo.InvariantCulture);
        rewrites.Add(new Rewrite($"{hostText}:{port}", $"{target.Host}:{target.Port}"));
        return string.Concat(parts);
    }

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host is "127.0.0.1" or "::1" or "[::1]";

    private static YamlNode? Child(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;
}
