using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Igloo.App.ViewModels;

/// <summary>Formats localized resource templates using the current UI formatting culture.</summary>
internal static class LocalizedFormat
{
    private static readonly ConcurrentDictionary<string, CompositeFormat> Formats = new(StringComparer.Ordinal);

    public static string Format(string template, params object?[] arguments)
    {
        var format = Formats.GetOrAdd(template, static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, format, arguments);
    }
}
