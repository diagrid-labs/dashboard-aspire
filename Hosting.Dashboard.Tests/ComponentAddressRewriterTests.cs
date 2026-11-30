using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

public class ComponentAddressRewriterTests
{
    private static readonly IReadOnlyDictionary<int, (string Host, int Port)> Map =
        new Dictionary<int, (string Host, int Port)>
        {
            [6380] = ("redis", 6379),
            [5433] = ("postgres", 5432)
        };

    private static string Component(string value) => $"""
        apiVersion: dapr.io/v1alpha1
        kind: Component
        metadata:
          name: statestore
        spec:
          type: state.redis
          version: v1
          metadata:
          - name: redisHost
            value: "{value}"
          - name: actorStateStore
            value: "true"
        """;

    private static string ValueOf(string yaml, string name)
    {
        var stream = new YamlDotNet.RepresentationModel.YamlStream();
        stream.Load(new System.IO.StringReader(yaml));
        var root = (YamlDotNet.RepresentationModel.YamlMappingNode)stream.Documents[0].RootNode;
        var spec = (YamlDotNet.RepresentationModel.YamlMappingNode)root.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("spec")];
        var metadata = (YamlDotNet.RepresentationModel.YamlSequenceNode)spec.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("metadata")];
        return metadata.Children.OfType<YamlDotNet.RepresentationModel.YamlMappingNode>()
            .Where(entry => ((YamlDotNet.RepresentationModel.YamlScalarNode)entry.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("name")]).Value == name)
            .Select(entry => ((YamlDotNet.RepresentationModel.YamlScalarNode)entry.Children[new YamlDotNet.RepresentationModel.YamlScalarNode("value")]).Value!)
            .Single();
    }

    [Theory]
    [InlineData("localhost:6380", "redis:6379")] // HostPortRewritten
    [InlineData("LocalHost:6380", "redis:6379")]
    [InlineData("127.0.0.1:6380", "redis:6379")] // LoopbackIpRewritten
    [InlineData("[::1]:6380", "redis:6379")] // Ipv6LoopbackRewritten
    [InlineData("redis://localhost:6380/0", "redis://redis:6379/0")] // UrlRewritten
    [InlineData("host=localhost user=u password=p port=5433 database=d", "host=postgres user=u password=p port=5432 database=d")] // PostgresKeyValueRewritten
    [InlineData("Host=127.0.0.1;Port=5433;Database=d", "Host=postgres;Port=5432;Database=d")]
    [InlineData("localhost:6379", "localhost:6379")] // UnmappedPortUnchanged
    [InlineData("mylocalhost:6380", "mylocalhost:6380")] // LongerHostNameUnchanged
    [InlineData("localhost:6380,localhost:5433", "redis:6379,postgres:5432")] // TwoAddressesInOneValue
    [InlineData("host=localhost port=9999", "host=localhost port=9999")]
    public void ValueRewritten(string value, string expected)
    {
        var (yaml, _) = ComponentAddressRewriter.Rewrite(Component(value), Map);

        Assert.Equal(expected, ValueOf(yaml, "redisHost"));
    }

    [Fact]
    public void SecretKeyRefUntouched()
    {
        const string input = """
            apiVersion: dapr.io/v1alpha1
            kind: Component
            metadata:
              name: localhost:6380
            spec:
              type: state.redis
              version: v1
              metadata:
              - name: redisPassword
                secretKeyRef:
                  name: localhost:6380
                  key: localhost:6380
            """;

        var (yaml, rewrites) = ComponentAddressRewriter.Rewrite(input, Map);

        Assert.Empty(rewrites);
        Assert.Contains("name: localhost:6380", yaml);
        Assert.Contains("key: localhost:6380", yaml);
        Assert.DoesNotContain("redis:6379", yaml);
    }

    [Fact]
    public void RewritesReported()
    {
        var (_, rewrites) = ComponentAddressRewriter.Rewrite(Component("localhost:6380,localhost:5433"), Map);

        Assert.Equal(
            [new Rewrite("localhost:6380", "redis:6379"), new Rewrite("localhost:5433", "postgres:5432")],
            rewrites);
    }

    [Fact]
    public void KeyValueRewritesReported()
    {
        var (_, rewrites) = ComponentAddressRewriter.Rewrite(Component("host=localhost port=5433"), Map);

        Assert.Equal([new Rewrite("localhost:5433", "postgres:5432")], rewrites);
    }

    [Fact]
    public void NothingToRewriteReportsNothing()
    {
        var (_, rewrites) = ComponentAddressRewriter.Rewrite(Component("redis.example.com:6379"), Map);

        Assert.Empty(rewrites);
    }
}
