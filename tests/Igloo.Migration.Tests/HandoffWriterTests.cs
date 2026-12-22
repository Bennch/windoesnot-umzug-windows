using System.Text.Json;
using FluentAssertions;
using Igloo.Migration;
using Xunit;

namespace Igloo.Migration.Tests;

public sealed class HandoffWriterTests : IDisposable
{
    private readonly string _root = Path.Join(Path.GetTempPath(), "wdn-handoff-" + Guid.NewGuid().ToString("N"));

    public HandoffWriterTests() => Directory.CreateDirectory(Path.Join(_root, "Users", "Ada"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static HandoffRequest Request(bool wlan = false) =>
        new("de_DE.UTF-8", "10.0.26100.0",
            new Dictionary<string, IReadOnlyList<string>> { ["Ada"] = ["Documents", "Pictures", "Firefox"] }, wlan);

    [Fact]
    public async Task Writes_and_replaces_owned_envelopes_with_handoff()
    {
        var writer = new HandoffWriter(new FakeExporter(), _root);
        var request = Request() with { CredentialEnvelopes = new Dictionary<string, byte[]> { ["chromium-chrome.igcred"] = [1, 2, 3] } };
        await writer.WriteAsync(request);
        var path = Path.Join(_root, "WinDoesNotHandoff", "chromium-chrome.igcred");
        (await File.ReadAllBytesAsync(path)).Should().Equal(1, 2, 3);
        await writer.WriteAsync(Request());
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public async Task Writes_v1_manifest_last_without_secrets_or_wlan_when_not_consented()
    {
        var exporter = new FakeExporter();
        await new HandoffWriter(exporter, _root).WriteAsync(Request());

        exporter.Calls.Should().Be(0);
        var target = Path.Join(_root, "WinDoesNotHandoff");
        Directory.Exists(Path.Join(target, "wlan")).Should().BeFalse();
        Directory.EnumerateFiles(target, "*.csv", SearchOption.AllDirectories).Should().BeEmpty();
        var bytes = await File.ReadAllBytesAsync(Path.Join(target, "manifest.json"));
        bytes.Length.Should().BeLessOrEqualTo(64 * 1024);
        using var document = JsonDocument.Parse(bytes);
        var manifest = document.RootElement;
        manifest.GetProperty("schema").GetInt32().Should().Be(1);
        manifest.GetProperty("locale").GetString().Should().Be("de_DE.UTF-8");
        manifest.GetProperty("windows_version").GetString().Should().Be("10.0.26100.0");
        manifest.GetProperty("profiles").GetProperty("Ada").EnumerateArray().ElementAt(2).GetString().Should().Be("Firefox");
        manifest.GetProperty("wlan").GetBoolean().Should().BeFalse();
        manifest.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("schema", "locale", "windows_version", "profiles", "wlan");
        manifest.ToString().Should().NotContain("secret");
    }

    [Fact]
    public async Task Exports_only_with_consent_and_sanitizes_netsh_names()
    {
        var exporter = new FakeExporter { FileName = "WLAN-Café @ Home.xml" };
        await new HandoffWriter(exporter, _root).WriteAsync(Request(wlan: true));

        exporter.Calls.Should().Be(1);
        exporter.ManifestExistedDuringExport.Should().BeFalse();
        var target = Path.Join(_root, "WinDoesNotHandoff");
        var wlan = Path.Join(target, "wlan");
        Directory.GetFiles(wlan).Should().ContainSingle()
            .Which.Should().MatchRegex(@"WLAN-CaféHome\.xml$");
        var manifest = await File.ReadAllTextAsync(Path.Join(target, "manifest.json"));
        manifest.Should().NotContain("secret-key");
        using var document = JsonDocument.Parse(manifest);
        document.RootElement.GetProperty("wlan").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Existing_unrelated_files_are_preserved()
    {
        var target = Path.Join(_root, "WinDoesNotHandoff");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Join(target, "stale.txt"), "old");

        var action = () => new HandoffWriter(new FakeExporter(), _root).WriteAsync(Request());
        await action.Should().ThrowAsync<IOException>();
        (await File.ReadAllTextAsync(Path.Join(target, "stale.txt"))).Should().Be("old");
        Directory.GetDirectories(_root, ".WinDoesNotHandoff-old-*").Should().BeEmpty();
    }

    [Fact]
    public async Task Writer_output_obeys_linux_read_handoff_rules()
    {
        await new HandoffWriter(new FakeExporter(), _root).WriteAsync(Request());
        var bytes = await File.ReadAllBytesAsync(Path.Join(_root, "WinDoesNotHandoff", "manifest.json"));
        bytes.Length.Should().BeLessOrEqualTo(65536);
        bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }).Should().BeFalse();
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        text.Should().NotContain("\r");
        using var doc = JsonDocument.Parse(bytes);
        var data = doc.RootElement;
        data.GetProperty("schema").GetInt32().Should().Be(1);
        data.GetProperty("locale").GetString().Should().MatchRegex(@"^[A-Za-z]{2,3}(?:_[A-Za-z]{2})?(?:\.UTF-8)?$");
        data.GetProperty("windows_version").GetString()!.Length.Should().BeLessOrEqualTo(128);
        data.GetProperty("wlan").ValueKind.Should().Be(JsonValueKind.False);
        string[] allowed = ["Documents", "Pictures", "Music", "Videos", "Downloads", "Desktop", "Firefox"];
        foreach (var profile in data.GetProperty("profiles").EnumerateObject())
        {
            profile.Name.Should().NotBeNullOrWhiteSpace().And.NotBe(".").And.NotBe("..");
            profile.Name.Should().NotContain("/").And.NotContain("\\");
            var kinds = profile.Value.EnumerateArray().Select(x => x.GetString()!).ToArray();
            kinds.Should().OnlyHaveUniqueItems().And.OnlyContain(kind => allowed.Contains(kind));
        }
        var duplicate = new HandoffRequest("de_DE", "10.0", new Dictionary<string, IReadOnlyList<string>> { ["Ada"] = ["Documents", "Documents"] }, false);
        await FluentActions.Awaiting(() => new HandoffWriter(new FakeExporter(), _root).WriteAsync(duplicate))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Failed_export_preserves_previous_complete_handoff()
    {
        var target = Path.Join(_root, "WinDoesNotHandoff");
        Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Join(target, "manifest.json"), "old manifest");
        var exporter = new FakeExporter { Fail = true };

        var action = () => new HandoffWriter(exporter, _root).WriteAsync(Request(wlan: true));
        await action.Should().ThrowAsync<IOException>();

        (await File.ReadAllTextAsync(Path.Join(target, "manifest.json")))
            .Should().Be("old manifest");
        Directory.GetDirectories(_root, ".WinDoesNotHandoff-*").Should().BeEmpty();
    }

    [Fact]
    public async Task Rejects_unknown_folders_and_path_like_profile_names()
    {
        var writer = new HandoffWriter(new FakeExporter(), _root);
        var unknown = new HandoffRequest("en_US.UTF-8", "10.0.26100.0",
            new Dictionary<string, IReadOnlyList<string>> { ["Ada"] = ["Secrets"] }, false);
        var pathName = new HandoffRequest("en_US.UTF-8", "10.0.26100.0",
            new Dictionary<string, IReadOnlyList<string>> { ["../Ada"] = ["Documents"] }, false);

        await FluentActions.Awaiting(() => writer.WriteAsync(unknown)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => writer.WriteAsync(pathName)).Should().ThrowAsync<ArgumentException>();
        Directory.Exists(Path.Join(_root, "WinDoesNotHandoff")).Should().BeFalse();
    }

    [Fact]
    public async Task Rejects_profile_names_that_only_match_case_insensitively()
    {
        var request = new HandoffRequest("en_US.UTF-8", "10.0.26100.0",
            new Dictionary<string, IReadOnlyList<string>> { ["ada"] = ["Documents"] }, false);
        var action = () => new HandoffWriter(new FakeExporter(), _root).WriteAsync(request);
        await action.Should().ThrowAsync<ArgumentException>();
        Directory.Exists(Path.Join(_root, "WinDoesNotHandoff")).Should().BeFalse();
    }

    [Fact]
    public async Task Rejects_manifest_over_64_KiB_without_publishing_partial_handoff()
    {
        var profiles = new Dictionary<string, IReadOnlyList<string>>();
        for (var i = 0; i < 700; i++)
        {
            var name = $"User-{i:D4}-" + new string('a', 80);
            Directory.CreateDirectory(Path.Join(_root, "Users", name));
            profiles[name] = ["Documents"];
        }
        var request = new HandoffRequest("en_US.UTF-8", "10.0.26100.0", profiles, false);

        var action = () => new HandoffWriter(new FakeExporter(), _root).WriteAsync(request);
        await action.Should().ThrowAsync<InvalidDataException>().WithMessage("*64 KiB*");
        Directory.Exists(Path.Join(_root, "WinDoesNotHandoff")).Should().BeFalse();
        Directory.GetDirectories(_root, ".WinDoesNotHandoff-*", SearchOption.TopDirectoryOnly).Should().BeEmpty();
    }

    [Fact]
    public void Reads_the_shared_non_secret_migration_fixture_contract()
    {
        var fixture = FindFixture();
        using var document = JsonDocument.Parse(File.ReadAllBytes(fixture));
        var manifest = document.RootElement;
        manifest.GetProperty("schema").GetInt32().Should().Be(1);
        manifest.GetProperty("profiles").GetProperty("Ada").EnumerateArray()
            .Select(x => x.GetString()).Should().Contain(["Pictures", "Firefox"]);
        manifest.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("schema", "locale", "windows_version", "profiles", "wlan");
    }

    [Fact]
    public async Task Wlan_export_command_is_explicit_and_uses_the_injected_runner()
    {
        var runner = new FakeCommandRunner();
        var destination = Path.Join(_root, "wlan");
        await new NetshWlanProfileExporter(runner).ExportAsync(destination, CancellationToken.None);

        runner.Executable.Should().EndWith("netsh.exe");
        runner.Arguments.Should().Equal("wlan", "export", "profile", "key=clear", $"folder={destination}");
    }

    private static string FindFixture()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
             directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "tests", "fixtures", "migrate-handoff",
                "WinDoesNotHandoff", "manifest.json");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Shared migration handoff fixture was not found.");
    }

    private sealed class FakeExporter : IWlanProfileExporter
    {
        public int Calls { get; private set; }
        public bool Fail { get; init; }
        public bool ManifestExistedDuringExport { get; private set; }
        public string FileName { get; init; } = "WLAN-Test.xml";
        public async Task ExportAsync(string destinationDirectory, CancellationToken cancellationToken)
        {
            Calls++;
            ManifestExistedDuringExport = File.Exists(Path.Join(Directory.GetParent(destinationDirectory)!.FullName, "manifest.json"));
            await File.WriteAllTextAsync(Path.Join(destinationDirectory, FileName), "secret-key", cancellationToken);
            if (Fail) throw new IOException("Export failed");
        }
    }

    private sealed class FakeCommandRunner : IWindowsCommandRunner
    {
        public string Executable { get; private set; } = "";
        public IReadOnlyList<string> Arguments { get; private set; } = [];
        public Task<int> RunAsync(string executable, IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Executable = executable;
            Arguments = arguments.ToArray();
            return Task.FromResult(0);
        }
    }
}
