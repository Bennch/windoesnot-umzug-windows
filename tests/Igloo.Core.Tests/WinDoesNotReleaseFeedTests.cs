using FluentAssertions;
using Igloo.Core.Plugins;
using Xunit;

namespace Igloo.Core.Tests;

public class WinDoesNotReleaseFeedTests
{
    private const string BaseUrl = "https://download.windoesnot.me/0.1.0-25/windoesnot-2026.11.07-de-x86_64.iso";
    private static readonly string ValidJson = $$"""
        {
          "version": "0.1.0-25",
          "iso": {
            "de": {
              "url": "{{BaseUrl}}",
              "sha256": "{{new string('a', 64)}}",
              "bytes": 5090050048,
              "sha256_url": "{{BaseUrl}}.sha256",
              "md5_url": "{{BaseUrl}}.md5"
            }
          }
        }
        """;

    [Fact]
    public void German_iso_metadata_is_accepted()
    {
        var result = WinDoesNotReleaseFeed.Parse(ValidJson, "de");
        result.DownloadUrl.AbsoluteUri.Should().Be(BaseUrl);
        result.Sha256.Should().Be(new string('a', 64));
    }

    [Fact]
    public void Download_host_cannot_be_replaced()
    {
        var wrongHost = ValidJson.Replace("download.windoesnot.me", "example.org", StringComparison.Ordinal);
        Action action = () => WinDoesNotReleaseFeed.Parse(wrongHost, "de");
        action.Should().Throw<InvalidDataException>();
    }
}
