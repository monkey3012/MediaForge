using MediaForge.Models;

namespace MediaForge.Services;

public sealed record IndependentEpisodeCheck(bool HasMatch, bool NumberingAgrees, string Detail);

public sealed record EpisodeMappingProposal(
    MediaJob Job,
    IReadOnlyList<TmdbEpisode> Episodes,
    TmdbEpisode? SelectedEpisode,
    int? ChapterStart,
    int? ChapterEnd,
    bool IsSplitSegment,
    string StructureLabel,
    int StructureConfidence,
    string StructureDetail,
    string MatchDisplay,
    string MatchDetail);

public sealed record TvEpisodeSelection(
    MediaJob Job,
    TmdbEpisode? SelectedEpisode,
    int? ChapterStart,
    int? ChapterEnd,
    bool IsSplitSegment)
{
    public int SegmentNumber => IsSplitSegment && ChapterStart.HasValue ? ChapterStart.Value : 0;
}

public sealed record TvApplyPlanResult(
    bool Success,
    string? ErrorMessage,
    IReadOnlyList<MediaJob> JobsToUpsert)
{
    public static TvApplyPlanResult Fail(string error) => new(false, error, Array.Empty<MediaJob>());
    public static TvApplyPlanResult Ok(IReadOnlyList<MediaJob> jobs) => new(true, null, jobs);
}

/// <summary>
/// Pure, UI-independent coordinator for media identification: query scoring, TMDB/TVmaze
/// cross-checking, DVD-order/chapter/OCR evidence fusion, and multi-episode job split planning.
/// </summary>
public sealed class IdentificationCoordinator
{
    private readonly EpisodeStructureService _structureService;
    private readonly EpisodeIdentificationService _episodeIdentificationService;
    private readonly DvdEpisodeGroupMatcher _dvdEpisodeGroupMatcher;

    public IdentificationCoordinator(
        EpisodeStructureService? structureService = null,
        EpisodeIdentificationService? episodeIdentificationService = null,
        DvdEpisodeGroupMatcher? dvdEpisodeGroupMatcher = null)
    {
        _structureService = structureService ?? new EpisodeStructureService();
        _episodeIdentificationService = episodeIdentificationService ?? new EpisodeIdentificationService();
        _dvdEpisodeGroupMatcher = dvdEpisodeGroupMatcher ?? new DvdEpisodeGroupMatcher();
    }

    public IReadOnlyList<TmdbSearchResult> RankSearchCandidates(
        IReadOnlyList<TmdbSearchResult> candidates,
        string query,
        int batchCount)
    {
        return candidates
            .Select(c => new { Candidate = c, Score = ScoreCandidate(c, query) + ScoreBatchShape(c, batchCount) })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => TextNormalizer.SimpleTokens(x.Candidate.Title).Count)
            .ThenByDescending(x => x.Candidate.Year)
            .Select(x => x.Candidate)
            .ToList();
    }

    public static int ScoreBatchShape(TmdbSearchResult candidate, int batchCount)
    {
        if (batchCount <= 1) return 0;
        // A batch of several similarly named source titles is much more likely to be a TV season.
        return candidate.MediaType == "tv" ? 18 : -8;
    }

    public static int ScoreCandidate(TmdbSearchResult candidate, string query)
    {
        var q = TextNormalizer.SimpleTokens(query);
        var title = TextNormalizer.SimpleTokens(candidate.Title);
        var original = TextNormalizer.SimpleTokens(candidate.OriginalTitle ?? "");
        var overlap = q.Count(t => title.Contains(t) || original.Contains(t));
        var score = overlap * 30;
        if (string.Equals(TextNormalizer.Normalize(candidate.Title), TextNormalizer.Normalize(query), StringComparison.OrdinalIgnoreCase))
            score += 100;
        if (q.Count > 0 && overlap == q.Count)
            score += 40;
        return score;
    }

    public TmdbEpisodeGroupSetDto? FindDvdGroupForDisc(
        IReadOnlyList<MediaJob> jobs,
        string? showTitle,
        IReadOnlyList<TmdbEpisodeGroupDetailsDto> catalogs)
    {
        if (string.IsNullOrWhiteSpace(showTitle) || catalogs.Count == 0) return null;
        var labels = jobs.Select(EpisodeIdentificationService.GetDiscLabel)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (labels.Count == 0) return null;

        var matches = labels
            .Select(label => _dvdEpisodeGroupMatcher.FindDiscGroup(label, showTitle, catalogs))
            .Where(group => group != null)
            .Cast<TmdbEpisodeGroupSetDto>()
            .DistinctBy(group => group.Id)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    public int? GetUniqueDvdSeason(TmdbEpisodeGroupSetDto? dvdGroup) =>
        _dvdEpisodeGroupMatcher.GetUniqueSeason(dvdGroup);

    public IReadOnlyDictionary<long, IReadOnlyList<TmdbEpisode>> GetDvdTitleAssignments(
        IReadOnlyList<MediaJob> jobs,
        TmdbEpisodeGroupSetDto? dvdGroup)
    {
        return dvdGroup == null
            ? new Dictionary<long, IReadOnlyList<TmdbEpisode>>()
            : _dvdEpisodeGroupMatcher.MatchTitles(jobs, dvdGroup);
    }

    public static IndependentEpisodeCheck EvaluateCrossSourceEvidence(
        TmdbEpisode? candidate,
        TvMazeCatalog? tvMazeCatalog)
    {
        if (tvMazeCatalog == null || candidate == null)
            return new IndependentEpisodeCheck(false, false, string.Empty);

        var candidateTitle = TextNormalizer.Normalize(candidate.Name);
        var ranked = tvMazeCatalog.Episodes.Select(episode =>
        {
            var title = TextNormalizer.Normalize(episode.Name);
            var exactTitle = candidateTitle.Length > 0 && candidateTitle == title;
            var sameDate = DateTime.TryParse(candidate.AirDate, out var tmdbDate) &&
                           DateTime.TryParse(episode.AirDate, out var mazeDate) && tmdbDate.Date == mazeDate.Date;
            var sameRuntime = candidate.RuntimeMinutes.HasValue && episode.Runtime.HasValue &&
                              Math.Abs(candidate.RuntimeMinutes.Value - episode.Runtime.Value) <= 2;
            var score = exactTitle ? 85 : 0;
            if (sameDate) score += 55;
            if (sameRuntime) score += 10;
            return (Episode: episode, Score: score);
        }).OrderByDescending(x => x.Score).ToList();

        if (ranked.Count == 0 || ranked[0].Score < 80 ||
            (ranked.Count > 1 && ranked[0].Score - ranked[1].Score < 10))
            return new IndependentEpisodeCheck(false, false, string.Empty);

        var match = ranked[0].Episode;
        var evidence = new List<string> { $"TVmaze aired order S{match.Season ?? 0:00}E{match.Number ?? 0:00}" };
        var linkedLists = tvMazeCatalog.DvdLists.SelectMany(list =>
                (list._Embedded?.AlternateEpisodes ?? new()).Where(alt =>
                    alt._Links?.Episodes?.Any(link => link.Href.EndsWith("/" + match.Id, StringComparison.Ordinal)) == true)
                    .Select(alt => (List: list, Episode: alt)))
            .ToList();
        foreach (var item in linkedLists.Take(3))
            evidence.Add($"TVmaze DVD order S{item.Episode.Season ?? 0:00}E{item.Episode.Number ?? 0:00}");

        var agrees = candidate.SeasonNumber == match.Season && candidate.EpisodeNumber == match.Number;
        return new IndependentEpisodeCheck(true, agrees, string.Join("; ", evidence));
    }

    public IReadOnlyList<EpisodeMappingProposal> BuildMappingProposals(
        IReadOnlyList<MediaJob> jobs,
        IReadOnlyList<TmdbEpisode> episodes,
        int seasonNumber,
        string? showTitle,
        TmdbEpisodeGroupSetDto? dvdGroup,
        TvMazeCatalog? tvMazeCatalog,
        IReadOnlyDictionary<long, IReadOnlyList<EpisodeTitleCardMatch?>> titleCardAssignments)
    {
        var proposals = new List<EpisodeMappingProposal>();
        var dvdAssignments = GetDvdTitleAssignments(jobs, dvdGroup);
        var matches = jobs.ToDictionary(x => x.Id, x => _episodeIdentificationService.Match(x, seasonNumber, episodes, showTitle));

        var conflictingTitleCardEpisodeNumbers = titleCardAssignments.Values
            .SelectMany(x => x)
            .Where(x => x != null)
            .GroupBy(x => x!.Episode.EpisodeNumber)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();

        var collisions = matches.Values
            .Where(x => x.SuggestedEpisode != null)
            .GroupBy(x => x.SuggestedEpisode!.EpisodeNumber)
            .Where(x => x.Count() > 1)
            .SelectMany(x => x)
            .ToHashSet();

        foreach (var job in jobs)
        {
            if (dvdGroup != null &&
                dvdAssignments.TryGetValue(job.Id, out var dvdEpisodes) &&
                dvdEpisodes.Count > 0)
            {
                AddDvdOrderProposals(proposals, job, episodes, dvdGroup, dvdEpisodes);
                continue;
            }

            var analysis = _structureService.Analyze(job, episodes);
            titleCardAssignments.TryGetValue(job.Id, out var cardMatches);
            var match = matches[job.Id];
            var proposedSingleCardMatch = cardMatches?.Count == 1 ? cardMatches[0] : null;
            var singleCardMatch = !analysis.IsMultiEpisode && proposedSingleCardMatch != null &&
                !conflictingTitleCardEpisodeNumbers.Contains(proposedSingleCardMatch.Episode.EpisodeNumber)
                ? proposedSingleCardMatch
                : null;
            var selectedEpisode = singleCardMatch?.Episode ?? (collisions.Contains(match) ? null : match.SuggestedEpisode);
            var matchDetail = collisions.Contains(match)
                ? "More than one source title matched this episode. Resolve the duplicate assignments manually."
                : match.Detail;
            var crossSourceEvidence = EvaluateCrossSourceEvidence(selectedEpisode ?? match.Candidates.FirstOrDefault()?.Episode, tvMazeCatalog);
            var numberingConflict = singleCardMatch == null && selectedEpisode != null && crossSourceEvidence.HasMatch && !crossSourceEvidence.NumberingAgrees;
            if (crossSourceEvidence.HasMatch)
            {
                matchDetail += $" Independent metadata cross-check: {crossSourceEvidence.Detail}. " +
                    (crossSourceEvidence.NumberingAgrees
                        ? "TMDB and TVmaze aired-order season/episode numbers agree."
                        : "TMDB and TVmaze aired-order season/episode numbers differ; confirm the numbering scheme before applying.");
            }

            var matchDisplay = singleCardMatch != null
                ? $"Auto • title card {singleCardMatch.Confidence}%"
                : collisions.Contains(match)
                    ? "Review • duplicate"
                    : numberingConflict
                        ? "Review • numbering differs"
                        : match.SuggestedEpisode != null
                            ? (crossSourceEvidence.HasMatch && crossSourceEvidence.NumberingAgrees ? $"Auto • {match.Confidence}% • corroborated" : $"Auto • {match.Confidence}%")
                            : match.Candidates.Count > 0
                                ? $"Review • {match.Candidates[0].Score}%"
                                : "Unmatched";

            // Runtime can indicate a compilation, but it cannot identify the component
            // episodes or their order. Offer reviewable chapter ranges and require the
            // user to choose each episode rather than assuming aired order.
            if (analysis.IsMultiEpisode && analysis.Confidence >= 85 &&
                analysis.ChapterRanges.Count == analysis.EstimatedEpisodeCount && !IsAlreadyEncoded(job))
            {
                for (var segmentIndex = 0; segmentIndex < analysis.ChapterRanges.Count; segmentIndex++)
                {
                    var range = analysis.ChapterRanges[segmentIndex];
                    var proposedCardMatch = cardMatches != null && cardMatches.Count == analysis.ChapterRanges.Count
                        ? cardMatches[segmentIndex]
                        : null;
                    var cardMatch = proposedCardMatch != null &&
                        !conflictingTitleCardEpisodeNumbers.Contains(proposedCardMatch.Episode.EpisodeNumber)
                        ? proposedCardMatch
                        : null;
                    proposals.Add(new EpisodeMappingProposal(
                        Job: job,
                        Episodes: episodes,
                        SelectedEpisode: cardMatch?.Episode,
                        ChapterStart: range.Start,
                        ChapterEnd: range.End,
                        IsSplitSegment: true,
                        StructureLabel: analysis.StructureLabel,
                        StructureConfidence: analysis.Confidence,
                        StructureDetail: analysis.Detail + (cardMatch != null
                            ? " The title card was read locally and matched against show metadata."
                            : " Chapter boundaries are provisional; select the episode for this segment."),
                        MatchDisplay: cardMatch != null ? $"Title card OCR • {cardMatch.Confidence}%" : "Review segment",
                        MatchDetail: cardMatch != null
                            ? $"Recognized title card text: {cardMatch.RecognizedText}"
                            : proposedCardMatch != null
                                ? "The title card matched an episode that was assigned to multiple segments. Resolve the duplicate assignments manually."
                                : "A runtime/chapter pattern suggests a segment, but it does not identify the episode."));
                }
                continue;
            }

            proposals.Add(new EpisodeMappingProposal(
                Job: job,
                Episodes: episodes,
                SelectedEpisode: singleCardMatch != null ? singleCardMatch.Episode : numberingConflict ? null : selectedEpisode,
                ChapterStart: job.ChapterStart,
                ChapterEnd: job.ChapterEnd,
                IsSplitSegment: false,
                StructureLabel: analysis.StructureLabel,
                StructureConfidence: analysis.Confidence,
                StructureDetail: analysis.Detail,
                MatchDisplay: matchDisplay,
                MatchDetail: singleCardMatch != null
                    ? $"Recognized title card text: {singleCardMatch.RecognizedText}"
                    : matchDetail));
        }

        return proposals;
    }

    private void AddDvdOrderProposals(
        List<EpisodeMappingProposal> proposals,
        MediaJob job,
        IReadOnlyList<TmdbEpisode> visibleEpisodes,
        TmdbEpisodeGroupSetDto dvdGroup,
        IReadOnlyList<TmdbEpisode> groupEpisodes)
    {
        var resolved = groupEpisodes.Select(mapped => visibleEpisodes.FirstOrDefault(ep => ep.Id == mapped.Id) ?? mapped).ToList();
        var analysis = _structureService.Analyze(job, resolved);
        var ranges = analysis.ChapterRanges.Count == resolved.Count ? analysis.ChapterRanges : Array.Empty<ChapterRangeSuggestion>();
        var titleOrder = EpisodeIdentificationService.GetTitleOrder(job);
        var titleLabel = titleOrder.HasValue ? $"MakeMKV title t{titleOrder.Value:00}" : job.SourceName;

        for (var i = 0; i < resolved.Count; i++)
        {
            var episode = resolved[i];
            var hasRange = ranges.Count == resolved.Count;
            var range = hasRange ? ranges[i] : null;
            proposals.Add(new EpisodeMappingProposal(
                Job: job,
                Episodes: visibleEpisodes,
                SelectedEpisode: episode,
                ChapterStart: range?.Start,
                ChapterEnd: range?.End,
                IsSplitSegment: resolved.Count > 1,
                StructureLabel: resolved.Count > 1 ? "DVD group split" : analysis.StructureLabel,
                StructureConfidence: hasRange ? analysis.Confidence : 0,
                StructureDetail: resolved.Count > 1
                    ? analysis.Detail + (hasRange
                        ? " TMDB DVD ordering identifies the component episodes; review chapter boundaries."
                        : " TMDB DVD ordering identifies the component episodes, but chapter boundaries still need manual review.")
                    : analysis.Detail,
                MatchDisplay: resolved.Count > 1 && !hasRange ? "DVD order • chapter review" : "TMDB DVD order",
                MatchDetail: $"Matched {titleLabel} against TMDB DVD group '{dvdGroup.Name}': {episode.Display}."));
        }
    }

    public static TvApplyPlanResult ValidateAndPlanTvApply(
        TmdbSearchResult selectedShow,
        IReadOnlyList<TvEpisodeSelection> selections,
        IEnumerable<long> existingJobIds,
        Func<MediaJob, bool>? isAlreadyEncodedOverride = null)
    {
        if (selections.Count == 0 || selections.Any(x => x.SelectedEpisode == null))
            return TvApplyPlanResult.Fail("Select a season and map every title to an episode.");

        if (selections.Any(row => row.IsSplitSegment &&
            (row.ChapterStart is not > 0 || row.ChapterEnd is not > 0 || row.ChapterEnd.Value < row.ChapterStart.Value)))
            return TvApplyPlanResult.Fail("Episode order is known, but set valid chapter ranges before applying a multi-episode split.");

        if (selections.GroupBy(x => new { x.SelectedEpisode!.SeasonNumber, x.SelectedEpisode.EpisodeNumber }).Any(g => g.Count() > 1))
            return TvApplyPlanResult.Fail("Each TMDB episode can only be assigned once in this import.");

        var checkEncoded = isAlreadyEncodedOverride ?? IsAlreadyEncoded;
        var rowsByJob = selections.GroupBy(x => x.Job.Id).ToList();
        foreach (var group in rowsByJob)
        {
            var original = group.First().Job;
            if (group.Count() > 1 && checkEncoded(original))
                return TvApplyPlanResult.Fail($"Cannot split '{original.SourceName}' because it is already encoded. Split the MKV before encoding.");
        }

        var usedIds = existingJobIds.ToHashSet();
        var toUpsert = new List<MediaJob>();
        foreach (var group in rowsByJob)
        {
            var original = group.First().Job;
            var rows = group.OrderBy(x => x.SegmentNumber).ToList();
            var targets = rows.Select((_, i) => i == 0 ? original : CloneJob(original)).ToList();

            foreach (var target in targets.Skip(1))
            {
                while (usedIds.Contains(target.Id)) target.Id++;
                usedIds.Add(target.Id);
            }

            var originalSourceName = original.SourceName;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var target = targets[i];
                ApplyTvMetadata(target, selectedShow, row.SelectedEpisode!, row.ChapterStart, row.ChapterEnd, checkEncoded);
                if (rows.Count > 1)
                {
                    target.SourceName = BuildSegmentSourceName(originalSourceName, row.ChapterStart, row.ChapterEnd, row.SelectedEpisode!.EpisodeNumber);
                    target.OutputPath = null;
                    target.ErrorMessage = null;
                    target.Progress = 0;
                    target.EncodedSizeBytes = null;
                    target.Status = JobStatus.Identify;
                    target.Stage = "Identified - split from multi-episode source";
                }
                toUpsert.Add(target);
            }
        }

        return TvApplyPlanResult.Ok(toUpsert);
    }

    public static void ApplyTvMetadata(
        MediaJob job,
        TmdbSearchResult selectedShow,
        TmdbEpisode episode,
        int? chapterStart,
        int? chapterEnd,
        Func<MediaJob, bool>? isAlreadyEncodedOverride = null)
    {
        var checkEncoded = isAlreadyEncodedOverride ?? IsAlreadyEncoded;
        job.MediaType = "TV Show";
        job.Title = selectedShow.Title;
        job.Year = int.TryParse(selectedShow.Year, out var year) ? year : null;
        job.TmdbId = selectedShow.Id;
        job.TmdbType = "tv";
        job.Season = episode.SeasonNumber;
        job.Episode = episode.EpisodeNumber;
        job.EpisodeTitle = episode.Name;
        job.ChapterStart = chapterStart;
        job.ChapterEnd = chapterEnd;

        var wasEncoded = checkEncoded(job);
        job.Status = wasEncoded ? JobStatus.Encoded : JobStatus.Identify;
        job.Stage = wasEncoded ? "Identified - ready to organize" : "Identified";
    }

    public static bool IsAlreadyEncoded(MediaJob job) =>
        (job.Status == JobStatus.Encoded || job.Status == JobStatus.Completed) &&
        !string.IsNullOrWhiteSpace(job.OutputPath) && File.Exists(job.OutputPath);

    public static MediaJob CloneJob(MediaJob source) => new()
    {
        Id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        SourceName = source.SourceName,
        SourcePath = source.SourcePath,
        Status = JobStatus.Identify,
        Stage = "Identified - split from multi-episode source",
        Progress = 0,
        SourceDurationSeconds = source.SourceDurationSeconds,
        SourceChapterCount = source.SourceChapterCount,
        SourceKind = source.SourceKind,
        MediaType = source.MediaType,
        Title = source.Title,
        Year = source.Year,
        TmdbId = source.TmdbId,
        TmdbType = source.TmdbType,
        RippedSizeBytes = source.RippedSizeBytes
    };

    public static string BuildSegmentSourceName(string original, int? start, int? end, int episode)
    {
        var suffix = start is > 0 && end is > 0 ? $" [Ch {start}-{end}]" : $" [Episode {episode:00}]";
        return original.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? original : original + suffix;
    }
}
