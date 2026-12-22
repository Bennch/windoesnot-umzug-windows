using System.Text.Json;
using System.Text.RegularExpressions;
using Igloo.Core.Models;

namespace Igloo.Core.Plugins;

/// <summary>Reads the WinDoesNot website's release JSON and validates one language's ISO.</summary>
public static class WinDoesNotReleaseFeed
{
    public static readonly Uri FeedUrl = new("https://windoesnot.me/releases.json");

    public static async Task<DistroIsoSpec?> LoadAsync(HttpClient client, string language,
        string cachePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (language is not ("en" or "de"))
            throw new ArgumentOutOfRangeException(nameof(language));

        try
        {
            var json = await client.GetStringAsync(FeedUrl, ct).ConfigureAwait(false);
            var spec = Parse(json, language);
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporary = cachePath + ".tmp";
            await File.WriteAllTextAsync(temporary, json, ct).ConfigureAwait(false);
            File.Move(temporary, cachePath, overwrite: true);
            return spec;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
            or JsonException or InvalidDataException or IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            // Offline use is limited to a release JSON previously validated via HTTPS.
            if (!File.Exists(cachePath)) return null;
            try { return Parse(await File.ReadAllTextAsync(cachePath, ct).ConfigureAwait(false), language); }
            catch (Exception cacheError) when (cacheError is JsonException or InvalidDataException
                or IOException or UnauthorizedAccessException or KeyNotFoundException
                or InvalidOperationException or FormatException or OverflowException) { return null; }
        }
    }

    public static DistroIsoSpec Parse(string json, string language)
    {
        if (language is not ("en" or "de"))
            throw new ArgumentOutOfRangeException(nameof(language));

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var version = root.GetProperty("version").GetString() ?? "";
        if (!Regex.IsMatch(version, @"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9]+)?$", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Invalid release version.");

        var iso = root.GetProperty("iso").GetProperty(language);
        var urlText = iso.GetProperty("url").GetString() ?? "";
        var hash = iso.GetProperty("sha256").GetString() ?? "";
        var shaUrlText = iso.GetProperty("sha256_url").GetString() ?? "";
        var md5UrlText = iso.GetProperty("md5_url").GetString() ?? "";
        var bytes = iso.GetProperty("bytes").GetInt64();

        var prefix = $"https://download.windoesnot.me/{version}/windoesnot-";
        if (!urlText.StartsWith(prefix, StringComparison.Ordinal)
            || !Regex.IsMatch(urlText[prefix.Length..],
                $@"^[0-9]{{4}}\.[0-9]{{2}}\.[0-9]{{2}}-{language}-x86_64\.iso$",
                RegexOptions.CultureInvariant)
            || !Regex.IsMatch(hash, "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)
            || shaUrlText != urlText + ".sha256"
            || md5UrlText != urlText + ".md5"
            || bytes <= 0
            || !Uri.TryCreate(urlText, UriKind.Absolute, out var url)
            || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidDataException("Invalid WinDoesNot ISO metadata.");

        // The release feed and stored ISO metadata use lowercase hexadecimal SHA-256.
#pragma warning disable CA1308 // Preserve the feed's canonical hash format.
        return new DistroIsoSpec { DownloadUrl = url, Sha256 = hash.ToLowerInvariant() };
#pragma warning restore CA1308
    }
}
