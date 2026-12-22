using FluentAssertions;
using Igloo.Core.Abstractions;
using System.Text.Json;
using Xunit;

namespace Igloo.Core.Tests;

public sealed class WindowsSafetyGateTests
{
    [Fact]
    public void Installation_and_USB_writing_remain_disabled_until_release_validation()
        => WinDoesNotFeatureGate.InstallationEnabled.Should().BeFalse();

    [Fact]
    public void Shipped_WinDoesNot_profile_is_available_for_the_usb_path_only()
    {
        // The profile is available because the stick path is enabled; direct installation stays gated separately.
        WinDoesNotFeatureGate.UsbWritingEnabled.Should().BeTrue();
        var profile = FindProfile();
        using var document = JsonDocument.Parse(File.ReadAllBytes(profile));
        document.RootElement.GetProperty("status").GetString().Should().Be("available");
    }

    [Fact]
    public void Wifi_export_is_opt_in()
    {
        WifiProfileExportPolicy.ShouldExport(explicitUserConsent: false).Should().BeFalse();
        WifiProfileExportPolicy.ShouldExport(explicitUserConsent: true).Should().BeTrue();
    }

    [Fact]
    public void BitLocker_command_requires_explicit_confirmation_and_is_one_reboot_only()
    {
        BitLockerProtectionCommand.Create("C:", userConfirmed: false).Should().BeNull();
        var command = BitLockerProtectionCommand.Create("C:", userConfirmed: true)!;
        command.Executable.Should().Be("manage-bde.exe");
        command.Arguments.Should().Equal("-protectors", "-disable", "C:", "-RebootCount", "1");
    }

    [Theory]
    [InlineData(1, 0, true, false)]
    [InlineData(0, 1, false, true)]
    [InlineData(1, 1, true, true)]
    [InlineData(0, 0, false, false)]
    [InlineData("bad", null, false, false)]
    public void Power_state_registry_values_are_detected(object? fast, object? hibernate,
        bool expectFast, bool expectHibernate)
        => WindowsPowerState.FromRegistryValues(fast, hibernate)
            .Should().Be((expectFast, expectHibernate));

    private static string FindProfile()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
             directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "distros", "windoesnot", "distro.json");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("WinDoesNot distribution profile was not found.");
    }
}
