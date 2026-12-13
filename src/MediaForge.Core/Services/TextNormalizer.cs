using System.Text.RegularExpressions;
using MediaForge.Models;

namespace MediaForge.Services;

/// <summary>
/// Shared normalization, tokenization, and filename/folder cleaning helpers used across
/// TMDB/TVmaze search, DVD episode-group matching, filename scoring, and title-card OCR.
/// </summary>
public static class TextNormalizer
{
    public static readonly HashSet<string> CommonNoiseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "the", "of", "to", "in", "on", "for", "with", "from",
        "part", "pt", "episode", "ep", "season", "series", "disc", "disk", "dvd",
        "hd", "uhd", "set", "collection", "complete", "edition", "volume", "vs"
    };

    private static readonly Regex GenericFolderRegex = new(
        @"^(?:media|video(?:s)?|tv(?: shows?)?|shows?|movies?|rips?|imports?|output|encoded|processed|season\s*\d+|series\s*\d+|disc\s*\d+|disk\s*\d+|dvd\s*\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DiscDescriptorRegex = new(
        @"\b(?:hd|uhd|disc|disk|dvd|blu ray|bluray)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CamelSplitRegex = new(@"([a-z])([A-Z])", RegexOptions.Compiled);
    private static readonly Regex TechTagRegex = new(@"\b(?:S\d{1,2}E\d{1,3}|\d{3,4}p|x26[45]|h26[45])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MakeMkvTokenRegex = new(@"^(?:(?:a\d+)?t\d+|a\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WordTokenRegex = new(@"[a-z0-9]{2,}", RegexOptions.Compiled);
    private static readonly Regex NonAlnumRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex SeasonInferRegex = new(@"(?:^|[^a-z])s(?:eason)?[ ._-]?(\d{1,2})(?:[^0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return string.Join(' ', NonAlnumRegex.Replace(value.ToLowerInvariant(), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string NormalizeDiscDescriptor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var stripped = DiscDescriptorRegex.Replace(value.ToLowerInvariant(), " ");
        return Normalize(stripped);
    }

    public static HashSet<string> SimpleTokens(string? value) =>
        Normalize(value)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length > 1)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> TokenizeMediaText(string? value, IReadOnlySet<string>? extraIgnored = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var normalized = CamelSplitRegex.Replace(value, "$1 $2");
        normalized = TechTagRegex.Replace(normalized, " ");
        return WordTokenRegex.Matches(normalized.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(t => !CommonNoiseWords.Contains(t)
                        && !MakeMkvTokenRegex.IsMatch(t)
                        && (extraIgnored is null || !extraIgnored.Contains(t)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Detects recurring boilerplate title motifs automatically (e.g. "pups"/"save" in Paw Patrol,
    /// "one"/"with" in Friends, "gang" in Always Sunny) without hardcoding show-specific words.
    /// </summary>
    public static HashSet<string> FindRecurringCatalogMotifs(
        IReadOnlyList<TmdbEpisode> episodes,
        double frequencyThreshold = 0.50,
        int minCatalogSize = 6)
    {
        var motifs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (episodes.Count < minCatalogSize)
            return motifs;

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var episode in episodes)
        {
            foreach (var token in TokenizeMediaText(episode.Name))
                counts[token] = counts.GetValueOrDefault(token) + 1;
        }

        foreach (var (token, count) in counts)
        {
            if (count / (double)episodes.Count >= frequencyThreshold)
                motifs.Add(token);
        }

        return motifs;
    }

    public static bool IsGenericSourceFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && GenericFolderRegex.IsMatch(folder.Trim());

    public static string CleanSourceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        // Normalize separators first so DVD/Blu-ray naming variants are treated consistently.
        name = name.Replace('\\', ' ').Replace('/', ' ').Replace('.', ' ').Replace('_', ' ');

        // Remove common media/container/authoring markers. These are evidence about the
        // source file, but should never become part of the title sent to TMDB.
        name = Regex.Replace(name, @"\b(?:title|track|stream|playlist)[ ._-]?\d+\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:disc|disk|dvd|bd|blu[ .-]?ray|volume|vol)[ ._-]?(?:\d+|[A-Z])\b", " ", RegexOptions.IgnoreCase);

        // TV/DVD season and episode markers. Handle both compact and human-readable forms,
        // including "Gilmore Girls Season 7" folder/file naming.
        name = Regex.Replace(name, @"\b(?:season|series)[ ._-]?(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\bS\d{1,2}(?:E\d{1,3}(?:[-.]?E?\d{1,3})*)?\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:D|Disk|Disc)\d{1,2}\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:episode|ep)[ ._-]?\d{1,3}\b", " ", RegexOptions.IgnoreCase);

        // MakeMKV/DVD authoring filenames frequently look like A_t01, B_t02, C1_t00, BX_t03, IX_t04.
        name = Regex.Replace(name, @"\b[A-Z]{1,3}\d{0,3}X?[ _.-]+t\d{1,3}\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b[A-Z]{1,3}X[ _.-]+t\d{1,3}\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"(?:^|\s)[A-Z]{1,3}\d{0,3}[_ .-]?t\d{1,3}(?=\s|$)", " ", RegexOptions.IgnoreCase);

        // Common release/source descriptors.
        name = Regex.Replace(name, @"\b(1080p|2160p|720p|576p|480p|x264|x265|h264|h265|avc|hevc|bluray|blu-ray|web-dl|webrip|remux|proper|repack|extended|special edition|uncut|criterion|hd|uhd|set|collection|complete|edition|boxset)\b", " ", RegexOptions.IgnoreCase);

        // Remove standalone authoring suffixes left after stripping separators.
        name = Regex.Replace(name, @"\b(?:t|title)\d{1,3}\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:c|a|b|d|e|f|g|h|i|j)\d{0,2}\b", " ", RegexOptions.IgnoreCase);

        name = Regex.Replace(name, @"[-_ .]+", " ");
        name = Regex.Replace(name, @"\s+", " ").Trim();
        name = Regex.Replace(name, @"^[\s\-_:]+|[\s\-_:]+$", "");

        if (Regex.IsMatch(name, @"^(?:disc|disk)?\s*\d{1,3}$", RegexOptions.IgnoreCase)) return string.Empty;
        if (Regex.IsMatch(name, @"^(?:title|track|stream|playlist)(?:\s*\d{1,3})?$", RegexOptions.IgnoreCase)) return string.Empty;
        return name;
    }

    public static string BuildIdentificationQuery(IEnumerable<MediaJob> jobs)
    {
        var tokens = new List<string>();
        foreach (var j in jobs)
        {
            var candidates = new List<string>
            {
                Path.GetFileNameWithoutExtension(j.SourceName),
                Path.GetFileNameWithoutExtension(j.SourcePath)
            };

            // Imported TV files are often nested under Show\Season N\Disc N,
            // while the filename itself is only a generic MakeMKV title code.
            // Walk ancestors so the actual show folder remains available as evidence.
            var directory = Path.GetDirectoryName(j.SourcePath);
            for (var depth = 0; !string.IsNullOrWhiteSpace(directory) && depth < 8; depth++)
            {
                var folder = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(folder) && !IsGenericSourceFolder(folder))
                    candidates.Add(folder);
                var parent = Path.GetDirectoryName(directory);
                if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)) break;
                directory = parent;
            }

            foreach (var raw in candidates)
            {
                var cleaned = CleanSourceName(raw);
                if (!string.IsNullOrWhiteSpace(cleaned)) tokens.Add(cleaned);
            }
        }

        if (tokens.Count == 0) return string.Empty;

        // Prefer the common/most informative title phrase across a batch.
        return tokens
            .GroupBy(x => Normalize(x), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => SimpleTokens(g.Key).Count)
            .Select(g => g.First())
            .FirstOrDefault() ?? string.Empty;
    }

    public static int? InferSeasonNumber(IEnumerable<MediaJob> jobs)
    {
        foreach (var j in jobs)
        {
            if (j.Season is > 0) return j.Season.Value;
            var text = $"{j.SourceName} {j.SourcePath} {j.Title}";
            var m = SeasonInferRegex.Match(text);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n)) return n;
        }
        return null;
    }
}
