using System;
using System.IO;
using Xunit;

namespace Diagrid.Aspire.Hosting.Dashboard.Tests;

public sealed class StateStorePickerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ssp-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string Store(string name, string flag = "true", string type = "state.redis", string host = "localhost:6379") => $"""
        apiVersion: dapr.io/v1alpha1
        kind: Component
        metadata:
          name: {name}
        spec:
          type: {type}
          version: v1
          metadata:
          - name: redisHost
            value: {host}
          - name: actorStateStore
            value: "{flag}"
        """;

    private string Folder(string name) => Path.Combine(_root, name);

    [Fact]
    public void PicksFlaggedStore()
    {
        var file = Write("a/store.yaml", Store("s"));

        var choice = StateStorePicker.Pick([[Folder("a")]]);

        Assert.NotNull(choice);
        Assert.Equal(file, choice!.FilePath);
        Assert.Empty(choice.OtherFlaggedFiles);
    }

    [Fact]
    public void NoFlaggedStoreGivesNull()
    {
        Write("a/store.yaml", Store("s", flag: "false"));

        Assert.Null(StateStorePicker.Pick([[Folder("a")]]));
    }

    [Fact]
    public void TwoDifferentFlaggedStoresWarns()
    {
        var first = Write("a/store.yaml", Store("one"));
        var second = Write("b/store.yaml", Store("two", host: "other:6379"));

        var choice = StateStorePicker.Pick([[Folder("a")], [Folder("b")]]);

        Assert.Equal(first, choice!.FilePath);
        Assert.Equal([second], choice.OtherFlaggedFiles);
    }

    [Fact]
    public void SameFileTwiceNoWarning()
    {
        Write("a/store.yaml", Store("one"));

        var choice = StateStorePicker.Pick([[Folder("a")], [Folder("a")]]);

        Assert.Empty(choice!.OtherFlaggedFiles);
    }

    [Fact]
    public void IdenticalContentNoWarning()
    {
        Write("a/store.yaml", Store("one"));
        Write("b/store.yaml", Store("one"));

        Assert.Empty(StateStorePicker.Pick([[Folder("a")], [Folder("b")]])!.OtherFlaggedFiles);
    }

    [Fact]
    public void IgnoresNonStateAndNonComponentYaml()
    {
        Write("a/pubsub.yaml", Store("p", type: "pubsub.redis"));
        Write("a/sub.yaml", "apiVersion: dapr.io/v2alpha1\nkind: Subscription\nmetadata:\n  name: s\nspec:\n  topic: t\n  metadata:\n  - name: actorStateStore\n    value: \"true\"\n");
        Write("a/broken.yaml", "key: [unclosed\n  : : :\n\t- bad");
        Write("a/notes.txt", Store("t"));

        Assert.Null(StateStorePicker.Pick([[Folder("a")]]));
    }

    [Fact]
    public void FindsStoreInSubfolder()
    {
        var file = Write("a/deep/er/store.yml", Store("s"));

        Assert.Equal(file, StateStorePicker.Pick([[Folder("a")]])!.FilePath);
    }

    [Fact]
    public void FlagValueCaseInsensitive()
    {
        var file = Write("a/store.yaml", Store("s", flag: "True"));

        Assert.Equal(file, StateStorePicker.Pick([[Folder("a")]])!.FilePath);
    }

    [Fact]
    public void PicksStoreFromDaprHome()
    {
        var file = Write("home/components/statestore.yaml", """
            apiVersion: dapr.io/v1alpha1
            kind: Component
            metadata:
              name: statestore
            spec:
              type: state.redis
              version: v1
              metadata:
              - name: redisHost
                value: localhost:6379
              - name: redisPassword
                value: ""
              - name: actorStateStore
                value: "true"
            """);

        Assert.Equal(file, StateStorePicker.Pick([[Folder("home/components")]])!.FilePath);
    }

    [Fact]
    public void UnreadableSubfolderIsSkipped()
    {
        if (OperatingSystem.IsWindows())
            return;

        var file = Write("a/store.yaml", Store("s"));
        var locked = Path.Combine(_root, "a", "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "other.yaml"), Store("o"));
        File.SetUnixFileMode(locked, UnixFileMode.None);

        try
        {
            var choice = StateStorePicker.Pick([[Folder("a")]]);

            Assert.NotNull(choice);
            Assert.Equal(file, choice!.FilePath);
        }
        finally
        {
            File.SetUnixFileMode(locked,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
