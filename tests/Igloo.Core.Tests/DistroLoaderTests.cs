using FluentAssertions;
using Igloo.Core.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Igloo.Core.Tests;

public sealed class DistroLoaderTests : IDisposable
{
    private readonly string _root = Path.Join(
        Path.GetTempPath(), "igloo-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private void WriteManifest(string folder, string json)
    {
        var dir = Path.Join(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, "distro.json"), json);
    }

    private static string ValidManifest(string id) => $$"""
        {
          "id": "{{id}}",
          "displayName": "Test Distro",
          "description": "A test distro.",
          "iso": { "downloadUrl": "https://example.org/x.iso", "sha256": "abc" }
        }
        """;

    private DistroLoader LoadAll()
    {
        var loader = new DistroLoader(NullLogger<DistroLoader>.Instance);
        loader.Load(_root);
        return loader;
    }

    [Fact]
    public void Valid_manifest_is_loaded_and_stamped_with_its_source_directory()
    {
        WriteManifest("windoesnot", ValidManifest("windoesnot"));

        var loader = LoadAll();

        var manifest = loader.LoadedDistros.Should().ContainSingle().Subject;
        manifest.Id.Should().Be("windoesnot");
        manifest.SourceDirectory.Should().Be(Path.GetFullPath(Path.Join(_root, "windoesnot")));
    }

    [Fact]
    public void Other_distribution_folders_are_skipped()
    {
        WriteManifest("other", ValidManifest("other"));
        WriteManifest("windoesnot", ValidManifest("windoesnot"));

        LoadAll().LoadedDistros.Should().ContainSingle().Which.Id.Should().Be("windoesnot");
    }

    [Fact]
    public void Malformed_manifest_does_not_abort_loading_the_rest()
    {
        WriteManifest("windoesnot", "{ this is not json ");

        LoadAll().LoadedDistros.Should().BeEmpty();
    }

    [Fact]
    public void Folders_without_a_manifest_are_skipped()
    {
        Directory.CreateDirectory(Path.Join(_root, "empty-folder"));
        WriteManifest("windoesnot", ValidManifest("windoesnot"));

        LoadAll().LoadedDistros.Should().ContainSingle().Which.Id.Should().Be("windoesnot");
    }

    [Fact]
    public void Missing_root_directory_yields_an_empty_catalog()
    {
        var loader = new DistroLoader(NullLogger<DistroLoader>.Instance);

        loader.Load(Path.Join(_root, "does-not-exist"));

        loader.LoadedDistros.Should().BeEmpty();
    }

    [Fact]
    public void Reload_replaces_the_previous_catalog()
    {
        WriteManifest("windoesnot", ValidManifest("windoesnot"));
        var loader = LoadAll();

        Directory.Delete(Path.Join(_root, "windoesnot"), recursive: true);
        loader.Load(_root);

        loader.LoadedDistros.Should().BeEmpty();
    }
}
