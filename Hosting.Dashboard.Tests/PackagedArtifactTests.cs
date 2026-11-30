using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

public class PackagedArtifactTests
{
    // These two URLs are written into the nuspec and are permanent for every version they ship in: a
    // published package cannot be re-pushed to correct them. The repository moved from the diagrid-labs
    // org to diagridio, and this is the one file that still named the old one. The packable project is
    // copied into the test output as packaging/, so this reads what actually gets packed.
    [Fact]
    public void ThePackageUrlsNameTheRepositoryThatHostsIt()
    {
        const string repository = "https://github.com/diagridio/dashboard-aspire";

        var packable = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "packaging", "Hosting.Dashboard.csproj"));

        Assert.Equal(repository, packable.Descendants("RepositoryUrl").Single().Value);
        Assert.Equal(repository, packable.Descendants("PackageProjectUrl").Single().Value);
    }
}
