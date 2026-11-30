using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

public class PackageIconTests
{
    private const string Icon = "diagrid-logo.png";

    // 1.0.0 shipped <icon>/diagrid-logo.png</icon> against an archive entry of diagrid-logo.png. A
    // PackageIcon that does not resolve to an entry packs cleanly, raises no warning, and renders the
    // default NuGet icon, so the only place the mistake shows is the published package page.
    [Fact]
    public void PackageIconPathHasNoLeadingSlashAndIsPacked()
    {
        var csproj = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "packaging", "Hosting.Dashboard.csproj"));
        var icon = csproj.Descendants("PackageIcon").Single().Value;

        Assert.False(icon.StartsWith('/'), "PackageIcon must not start with '/': nuget.org cannot resolve it and the package renders a default icon.");
        Assert.Equal(Icon, icon);

        // The archive entry path comes from PackagePath, so packing the right file under "icons/" would
        // make the nuspec's value unresolvable again while an Include-only check stayed green.
        var packaged = csproj.Descendants("None").Concat(csproj.Descendants("Content"))
            .Where(e => (string?)e.Attribute("Pack") == "true")
            .Select(e => ((string?)e.Attribute("PackagePath") ?? string.Empty, (string?)e.Attribute("Include") ?? string.Empty));

        Assert.Contains(packaged, p => p.Item2.EndsWith(icon, StringComparison.Ordinal) && (p.Item1 == "/" || p.Item1.Length == 0));
    }

    // Every Diagrid package should carry the icon from https://www.nuget.org/profiles/Diagrid, which is a
    // square 512x512. This does not pin the image itself, because that lives in several repositories and no
    // one of them can assert for the others. It does catch the two shapes that have gone out before: the
    // 800x820 near-square whose white D was invisible on the white package page, and the 39x40 thumbnail
    // the Diagrid.AI packages ship, which nuget.org scales up into a blur.
    [Fact]
    public void TheIconIsSquareAndBigEnoughToScale()
    {
        var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "packaging", Icon));

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png.Take(8));

        // IHDR is always the first chunk: width and height are big-endian at offsets 16 and 20.
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];

        Assert.Equal(width, height);
        Assert.True(width >= 128, $"The icon is {width}x{height}. nuget.org renders it at 128 and scales up anything smaller.");
    }
}
