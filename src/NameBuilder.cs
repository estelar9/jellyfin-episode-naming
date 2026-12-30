using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.EpisodeNaming;

public sealed record EpisodeInfo(string? Series, int? Season, int? Episode, int? EpisodeEnd, string? Title, int? Year, string? Path);

public static partial class NameBuilder
{
    // La plupart des systèmes de fichiers limitent un nom à 255 octets.
    private const int MaxBytes = 200;

    /// <summary>Nom du fichier avec extension, ou null si l'épisode n'est pas numéroté.</summary>
    public static string? FileName(string template, EpisodeInfo e)
    {
        if (e.Season is null || e.Episode is null)
        {
            return null;
        }

        var stem = Clean(Expand(template, e));
        return stem.Length == 0 ? null : stem + Path.GetExtension(e.Path ?? string.Empty);
    }

    /// <summary>Chemin relatif des dossiers, chaque segment étant nettoyé.</summary>
    public static string Folder(string template, EpisodeInfo e)
        => string.Join('/', template.Split('/', '\\').Select(s => Clean(Expand(s, e))).Where(s => s.Length > 0));

    public static string Clean(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            sb.Append(c switch
            {
                ':' => " -",
                '/' or '\\' or '|' => "-",
                '"' or '<' or '>' or '?' or '*' => string.Empty,
                _ when char.IsControl(c) => string.Empty,
                _ => c.ToString()
            });
        }

        var name = Spaces().Replace(sb.ToString(), " ");
        name = EmptyParts().Replace(name, " - ");
        name = Truncate(name);
        // « . » et espaces finaux sont interdits sous Windows ; « - » restant = champ vide.
        return name.Trim(' ', '-').TrimEnd('.', ' ');
    }

    private static string Expand(string template, EpisodeInfo e) => Token().Replace(template, m =>
    {
        var format = m.Groups[2].Success ? m.Groups[2].Value : "0";
        string Num(int? n) => n?.ToString(format, CultureInfo.InvariantCulture) ?? string.Empty;
        return m.Groups[1].Value.ToLowerInvariant() switch
        {
            "series" => e.Series ?? string.Empty,
            "season" => Num(e.Season),
            "episode" => e.EpisodeEnd > e.Episode ? Num(e.Episode) + "-E" + Num(e.EpisodeEnd) : Num(e.Episode),
            "title" => e.Title ?? string.Empty,
            "year" => Num(e.Year),
            "original" => Path.GetFileNameWithoutExtension(e.Path ?? string.Empty),
            _ => m.Value
        };
    });

    private static string Truncate(string s)
    {
        var bytes = 0;
        var end = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > MaxBytes)
            {
                return s[..end];
            }

            end += rune.Utf16SequenceLength;
        }

        return s;
    }

    [GeneratedRegex(@"\{(\w+)(?::(0+))?\}")]
    private static partial Regex Token();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@" -(?: -)+ ")]
    private static partial Regex EmptyParts();
}
