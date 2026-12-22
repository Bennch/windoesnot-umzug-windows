using Igloo.App;
using Igloo.Migration;
using Xunit;

namespace Igloo.Migration.Tests;

public sealed class HeadlessExportTests : IDisposable
{
    private readonly string root = Path.Join(Path.GetTempPath(), "headless-test-" + Guid.NewGuid().ToString("N"));
    public HeadlessExportTests() => Directory.CreateDirectory(Path.Join(root, "Users", "Ada", "Documents"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private sealed class FakeWlan : IWlanProfileExporter
    { public Task ExportAsync(string path, CancellationToken ct) => Task.CompletedTask; }
    [Fact] public async Task Success_returns_zero_and_writes_handoff()
    {
        Assert.Equal(0, await HeadlessExport.RunCoreAsync(["--export-only", "--unattended", "--profile", "Ada"], root, new FakeWlan()));
        Assert.True(File.Exists(Path.Join(root, "WinDoesNotHandoff", "manifest.json")));
    }
    [Fact] public async Task Bad_arguments_return_two()
        => Assert.Equal(2, await HeadlessExport.RunCoreAsync(["--unattended", "--profile", "missing"], root, new FakeWlan()));
    [Fact] public async Task Destination_failure_returns_three()
    {
        var target = Path.Join(root, "file");
        await File.WriteAllTextAsync(target, "occupied");
        Assert.Equal(3, await HeadlessExport.RunCoreAsync(["--unattended", "--profile", "Ada", "--output", Path.Join(target, "child")], root, new FakeWlan()));
    }
}
