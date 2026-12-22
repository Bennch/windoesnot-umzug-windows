using Igloo.Core.Models;

namespace Igloo.App.ViewModels;

public static class DistroRecommender
{
    // Option ids the Welcome quiz feeds in (kept as strings so the quiz copy can
    // change freely without touching the scoring).
    public const string UseEveryday = "everyday";
    public const string UseGaming = "gaming";
    public const string UseWork = "work";
    public const string UseTinker = "tinker";
    public const string StyleFamiliar = "familiar";
    public const string StyleFresh = "fresh";
    public const string UpdatesStable = "stable";
    public const string UpdatesLatest = "latest";

    private sealed record Traits(int Everyday, int Gaming, int Work, int Tinker,
                                 int WindowsLike, int Modern, int Stable, int Cutting);

    private static readonly Dictionary<string, Traits> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        //                       every gaming work tinker | winlike modern | stable cutting
        ["windoesnot"] = new(2, 2, 2, 2, 2, 2, 1, 2),
    };

    public static IReadOnlyList<DistroManifest> Recommend(IReadOnlyList<DistroManifest> catalog,
        string? use, string? style, string? updates)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (use is null || style is null || updates is null || catalog.Count == 0)
            return [];

        var ranked = catalog
            .Select((m, order) => (Manifest: m, Score: Score(m, use, style, updates), Order: order))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Order)          // catalog order breaks exact ties deterministically
            .ToList();

        var best = ranked[0].Score;
        return ranked
            .TakeWhile(x => x.Score >= best - 2.0)
            .Take(4)
            .Select(x => x.Manifest)
            .ToList();
    }

    private static double Score(DistroManifest m, string use, string style, string updates)
    {
        if (!Table.TryGetValue(m.Id, out var t))
            t = new Traits(1, 0, 1, 0, 0, 0, 1, 0);   // unknown catalog entry: mild neutral

        var score =
            2.0 * (use switch
            {
                UseEveryday => t.Everyday,
                UseGaming => t.Gaming,
                UseWork => t.Work,
                UseTinker => t.Tinker,
                _ => 0,
            })
            + 1.5 * (style == StyleFamiliar ? t.WindowsLike : t.Modern)
            + 1.5 * (updates == UpdatesStable ? t.Stable : t.Cutting);

        // Tie-break, not a thumb on the scale: an installable distro beats an
        // equally-scored coming-soon one.
        if (m.IsAvailable)
            score += 0.5;
        return score;
    }
}
