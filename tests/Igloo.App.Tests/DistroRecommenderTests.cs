using FluentAssertions;
using Igloo.App.ViewModels;
using Igloo.Core.Models;
using Xunit;

namespace Igloo.App.Tests;

public class DistroRecommenderTests
{
    private static readonly DistroManifest WinDoesNot = new()
    {
        Id = "windoesnot",
        DisplayName = "WinDoesNot",
        Description = "Test target",
        Status = "coming-soon",
        Iso = new DistroIsoSpec
        {
            DownloadUrl = new Uri("https://windoesnot.me/releases.json"),
            Sha256 = "",
        },
    };

    [Fact]
    public void Only_target_is_recommended_after_all_answers()
    {
        var catalog = new[] { WinDoesNot };
        DistroRecommender.Recommend(catalog, DistroRecommender.UseEveryday,
            DistroRecommender.StyleFamiliar, DistroRecommender.UpdatesStable)
            .Should().ContainSingle().Which.Id.Should().Be("windoesnot");
    }

    [Fact]
    public void Incomplete_answers_do_not_recommend()
    {
        DistroRecommender.Recommend([WinDoesNot], null,
            DistroRecommender.StyleFamiliar, DistroRecommender.UpdatesStable)
            .Should().BeEmpty();
    }
}
