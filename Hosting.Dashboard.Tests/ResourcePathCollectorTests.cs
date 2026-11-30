using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

public sealed class ResourcePathCollectorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rpc-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Dir(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void CollectsRepeatedResourcesPaths()
    {
        var values = DaprSidecarDiscovery.GetArgValues(
            ["run", "--resources-path", "a", "--app-id", "x", "--resources-path=b"], "--resources-path");

        Assert.Equal(["a", "b"], values);
    }

    [Fact]
    public void RelativePathResolvedAgainstWorkingDirectory()
    {
        var comps = Dir("app/components");

        var result = ResourcePathCollector.ForSidecar(["components"], Path.Combine(_root, "app"), Path.Combine(_root, "nohome"));

        Assert.Equal([comps], result);
    }

    [Fact]
    public void MissingPathDropped()
    {
        var existing = Dir("one");

        var result = ResourcePathCollector.ForSidecar([existing, Path.Combine(_root, "missing")], _root, Path.Combine(_root, "nohome"));

        Assert.Equal([existing], result);
    }

    [Fact]
    public void NoResourcesPathUsesDaprHomeComponents()
    {
        var home = Dir("home/components");

        var result = ResourcePathCollector.ForSidecar([], _root, home);

        Assert.Equal([home], result);
    }

    [Fact]
    public void NoResourcesPathAndNoDaprHomeGivesNothing()
    {
        var result = ResourcePathCollector.ForSidecar([], _root, Path.Combine(_root, "nohome"));

        Assert.Empty(result);
    }

    [Fact]
    public void SharedPathDeduped()
    {
        var shared = Dir("shared");

        var result = ResourcePathCollector.Normalize([shared, shared + Path.DirectorySeparatorChar, shared], ignoreCase: false);

        Assert.Equal([shared], result);
    }

    [Fact]
    public void NestedPathDropped()
    {
        var x = Dir("x");
        var sub = Dir("x/sub");
        var other = Dir("xy");

        Assert.Equal([x, other], ResourcePathCollector.Normalize([x, sub, other], ignoreCase: false));
        Assert.Equal([x, other], ResourcePathCollector.Normalize([sub, x, other], ignoreCase: false));
    }

    [Fact]
    public void CaseOnlyDifferenceDedupedWhenIgnoreCase()
    {
        Assert.Single(ResourcePathCollector.Normalize(["C:/A", "c:/a"], ignoreCase: true));
        Assert.Equal(2, ResourcePathCollector.Normalize(["C:/A", "c:/a"], ignoreCase: false).Count);
    }

    [Fact]
    public void PathsAreReturnedInOrdinalOrder()
    {
        var b = Dir("b-path");
        var a = Dir("a-path");

        var result = ResourcePathCollector.ForSidecar([b, a], _root, Path.Combine(_root, "nohome"));

        Assert.Equal([a, b], result);
    }
}
