using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MediaForge.Models;
using MediaForge.Services;

namespace MediaForge;

public partial class IdentifyWindow : Window
{
    private readonly IReadOnlyList<MediaJob> _jobs;
    private readonly AppSettings _settings;
    private readonly JobDatabase _db;
    private TmdbService? _tmdb;
    private TvMazeCatalog? _tvMazeCatalog;
    private IReadOnlyList<TmdbEpisodeGroupDetailsDto> _tmdbEpisodeGroupCatalogs = Array.Empty<TmdbEpisodeGroupDetailsDto>();
    private int _tmdbEpisodeGroupsForShowId;
    private int _tvMazeForTmdbShowId;
    private readonly ObservableCollection<TmdbSearchResult> _results = new();
    private readonly ObservableCollection<TvMappingRow> _mappingRows = new();
    private TmdbSearchResult? _selected;
    private TmdbSeason? _season;
    private IReadOnlyList<TmdbSeasonSummary> _availableSeasons = Array.Empty<TmdbSeasonSummary>();
    private bool _isTv;
    private bool _loadingSeasons;
    private bool _loadingEpisodes;
    private bool _settingAutoSelection;
    private readonly EpisodeStructureService _structureService = new();
    private readonly EpisodeIdentificationService _episodeIdentificationService = new();
    private readonly EpisodeTitleCardMatcher _titleCardMatcher = new();
    private readonly IdentificationCoordinator _coordinator;
    private readonly Dictionary<long, IReadOnlyList<EpisodeTitleCardMatch?>> _titleCardAssignments = new();

    public IdentifyWindow(IReadOnlyList<MediaJob> jobs, AppSettings settings, JobDatabase db, bool autoIdentify = false)
    {
        InitializeComponent();
        ThemeManager.Apply(this, settings.IsDarkMode);
        _jobs = jobs;
        _settings = settings;
        _db = db;
        _coordinator = new IdentificationCoordinator(_structureService, _episodeIdentificationService);
        ResultsGrid.ItemsSource = _results;
        MappingGrid.ItemsSource = _mappingRows;
        SetMediaType(jobs.FirstOrDefault()?.MediaType == "TV Show", false);
        QueryBox.Text = TextNormalizer.BuildIdentificationQuery(jobs);
        SourceText.Text = $"{jobs.Count} queued item(s) selected — {string.Join(", ", jobs.Take(3).Select(x => x.SourceName))}";
        if (jobs.Count == 1)
        {
            ManualShowBox.Text = jobs[0].Title ?? TextNormalizer.CleanSourceName(Path.GetFileNameWithoutExtension(jobs[0].FileName));
            ManualYearBox.Text = jobs[0].Year?.ToString() ?? "";
            ManualSeasonBox.Text = jobs[0].Season?.ToString() ?? "1";
            ManualEpisodeBox.Text = jobs[0].Episode?.ToString() ?? "1";
            ManualEpisodeTitleBox.Text = jobs[0].EpisodeTitle ?? "";
        }
        MappingHint.Text = "Auto Identify analyzes filenames, folders, batch structure and TMDB artwork/metadata; manual override remains available.";
        if (autoIdentify) Loaded += async (_, _) => await AutoIdentifyAsync();
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync(!_isTv);

    private void MovieButton_Click(object sender, RoutedEventArgs e) => SetMediaType(false, true);
    private void TvButton_Click(object sender, RoutedEventArgs e) => SetMediaType(true, true);

    private void SetMediaType(bool tv, bool clearSelection)
    {
        _isTv = tv;
        MovieButton.Background = tv ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(31, 41, 55)) : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
        MovieButton.Foreground = System.Windows.Media.Brushes.White;
        TvButton.Background = tv ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)) : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(31, 41, 55));
        TvButton.Foreground = System.Windows.Media.Brushes.White;
        if (clearSelection)
        {
            _selected = null;
            ResultsGrid.SelectedItem = null;
            SeasonBox.ItemsSource = null;
            _season = null;
            _mappingRows.Clear();
            MappingHint.Text = tv ? "TV Show selected — choose a season after selecting a show." : "Movie selected — TV season/episode mapping is disabled.";
        }
        else if (!tv)
        {
            SeasonBox.ItemsSource = null;
            _season = null;
            _mappingRows.Clear();
        }
    }

    private async Task SearchAsync(bool moviesOnly, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.TmdbAccessToken)) { StatusText.Text = "Add your TMDB token in Settings."; return; }
        if (string.IsNullOrWhiteSpace(QueryBox.Text)) { StatusText.Text = "Enter a title or use Auto Identify."; return; }
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            StatusText.Text = "Searching TMDB...";
            _results.Clear();
            var list = moviesOnly ? await _tmdb.SearchMoviesAsync(QueryBox.Text, token) : await _tmdb.SearchTvAsync(QueryBox.Text, token);
            foreach (var x in list) _results.Add(x);
            StatusText.Text = $"{_results.Count} result(s).";
        }
        catch (Exception ex) { MediaForgeLogger.Error("TMDB search failed.", ex); StatusText.Text = ex.Message; }
    }

    private async void AutoIdentify_Click(object sender, RoutedEventArgs e) => await AutoIdentifyAsync();

    public async Task AutoIdentifyAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.TmdbAccessToken)) { StatusText.Text = "Add your TMDB token in Settings first."; return; }
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            var query = TextNormalizer.BuildIdentificationQuery(_jobs);
            if (string.IsNullOrWhiteSpace(query))
            {
                StatusText.Text = "MediaForge could not derive a usable title from the source metadata. Rename the File Name to something descriptive and retry.";
                return;
            }

            QueryBox.Text = query;
            StatusText.Text = $"Analyzing '{query}' against TMDB...";

            var candidates = (await _tmdb.SearchBothAsync(query)).ToList();
            if (candidates.Count == 0)
            {
                StatusText.Text = "TMDB returned no movie or TV matches. Try a more descriptive source name.";
                return;
            }

            var ranked = _coordinator.RankSearchCandidates(candidates, query, _jobs.Count);
            _results.Clear();
            foreach (var x in ranked.Take(15)) _results.Add(x);
            _selected = ranked[0];
            _settingAutoSelection = true;
            ResultsGrid.SelectedItem = _selected;
            _settingAutoSelection = false;
            ResultsGrid.ScrollIntoView(_selected);
            SetMediaType(_selected.MediaType == "tv", false);

            StatusText.Text = $"Auto Identify selected {_selected.DisplayName} ({(_selected.MediaType == "tv" ? "TV" : "Movie")}). Poster artwork and overview are shown for confirmation.";
            if (_selected.MediaType == "tv") await LoadSeasonsAndAutoMapAsync();
        }
        catch (Exception ex)
        {
            MediaForgeLogger.Error("Auto identification failed.", ex);
            StatusText.Text = "Auto identification failed: " + ex.Message;
        }
    }

    private async void ResultsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingAutoSelection) return;
        _selected = ResultsGrid.SelectedItem as TmdbSearchResult;
        _mappingRows.Clear();
        SeasonBox.ItemsSource = null;
        _season = null;
        if (_selected == null || _selected.MediaType != "tv") return;
        await LoadSeasonsAndAutoMapAsync();
    }

    private async Task LoadSeasonsAndAutoMapAsync()
    {
        if (_selected == null || _selected.MediaType != "tv") return;
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            StatusText.Text = "Loading seasons...";
            await LoadTvMazeCatalogAsync();
            await LoadTmdbEpisodeGroupsAsync();
            var seasons = (await _tmdb.GetSeasonsAsync(_selected.Id)).Where(x => x.SeasonNumber >= 0).ToList();
            _availableSeasons = seasons;
            TmdbSeasonSummary? target = null;
            _loadingSeasons = true;
            try
            {
                SeasonBox.ItemsSource = seasons;
                var dvdGroup = FindDvdGroupForDisc();
                var dvdGroupSeason = _coordinator.GetUniqueDvdSeason(dvdGroup);
                var inferredSeason = TextNormalizer.InferSeasonNumber(_jobs);
                // A matched release-specific DVD catalog is stronger evidence than a
                // previously saved season assignment, which may itself be the error.
                target = dvdGroupSeason.HasValue
                    ? seasons.FirstOrDefault(x => x.SeasonNumber == dvdGroupSeason.Value)
                    : inferredSeason.HasValue
                        ? seasons.FirstOrDefault(x => x.SeasonNumber == inferredSeason.Value)
                        : await InferSeasonFromDiscContextAsync(seasons);
                if (dvdGroupSeason.HasValue && inferredSeason.HasValue && dvdGroupSeason.Value != inferredSeason.Value)
                    StatusText.Text = $"Disc release metadata corrected the saved season {inferredSeason.Value:00} to Season {dvdGroupSeason.Value:00}.";
                if (target != null) SeasonBox.SelectedItem = target;
                else StatusText.Text = seasons.Count == 0 ? "The show was found, but TMDB returned no seasons." : "Could not reliably infer the season from source metadata. Choose a season from the list.";
            }
            finally
            {
                _loadingSeasons = false;
            }
            // Initial selection is suppressed while binding; load episodes after releasing the guard.
            if (target != null) await LoadEpisodesAsync(target.SeasonNumber);
        }
        catch (Exception ex) { StatusText.Text = "Season lookup failed: " + ex.Message; }
    }

    private async Task LoadTvMazeCatalogAsync()
    {
        if (_selected == null || _selected.MediaType != "tv" || _tvMazeForTmdbShowId == _selected.Id) return;
        _tvMazeForTmdbShowId = _selected.Id;
        _tvMazeCatalog = null;
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            string? imdbId = null;
            try { imdbId = (await _tmdb.GetExternalIdsAsync(_selected.Id)).ImdbId; }
            catch (Exception ex) { MediaForgeLogger.Warn($"TMDB external IDs unavailable for '{_selected.Title}': {ex.Message}"); }
            var service = new TvMazeService();
            _tvMazeCatalog = await service.FindCatalogAsync(_selected.Title, _selected.Year, imdbId);
        }
        catch (Exception ex)
        {
            MediaForgeLogger.Warn($"TVmaze cross-reference unavailable for '{_selected.Title}': {ex.Message}");
        }
    }

    private async Task LoadTmdbEpisodeGroupsAsync()
    {
        if (_selected == null || _selected.MediaType != "tv" || _tmdbEpisodeGroupsForShowId == _selected.Id) return;
        _tmdbEpisodeGroupsForShowId = _selected.Id;
        _tmdbEpisodeGroupCatalogs = Array.Empty<TmdbEpisodeGroupDetailsDto>();
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            var summaries = await _tmdb.GetEpisodeGroupsAsync(_selected.Id);
            var dvdSummaries = summaries.Where(x => x.Type == 3).Take(12).ToList();
            var details = await Task.WhenAll(dvdSummaries.Select(x => _tmdb.GetEpisodeGroupDetailsAsync(x.Id)));
            _tmdbEpisodeGroupCatalogs = details;
        }
        catch (Exception ex)
        {
            MediaForgeLogger.Warn($"TMDB DVD episode groups unavailable for '{_selected.Title}': {ex.Message}");
        }
    }

    private TmdbEpisodeGroupSetDto? FindDvdGroupForDisc() =>
        _coordinator.FindDvdGroupForDisc(_jobs, _selected?.Title, _tmdbEpisodeGroupCatalogs);

    private async Task<TmdbSeasonSummary?> InferSeasonFromDiscContextAsync(IReadOnlyList<TmdbSeasonSummary> seasons)
    {
        var candidates = seasons.Where(x => x.SeasonNumber > 0).ToList();
        if (candidates.Count <= 1) return candidates.FirstOrDefault() ?? seasons.FirstOrDefault();
        var dvdGroup = FindDvdGroupForDisc();
        var dvdSeasonNum = _coordinator.GetUniqueDvdSeason(dvdGroup);
        if (dvdSeasonNum.HasValue)
        {
            var dvdSeason = candidates.FirstOrDefault(x => x.SeasonNumber == dvdSeasonNum.Value);
            if (dvdSeason != null)
            {
                StatusText.Text = $"TMDB DVD order group matched Season {dvdSeason.SeasonNumber:00}.";
                return dvdSeason;
            }
        }

        StatusText.Text = $"Comparing disc/file clues across {candidates.Count} seasons...";
        var ranked = new List<(TmdbSeasonSummary Season, int Score, int Support)>();
        foreach (var summary in candidates)
        {
            var catalog = await _tmdb!.GetSeasonAsync(_selected!.Id, summary.SeasonNumber);
            var bestByEpisode = new Dictionary<int, int>();
            foreach (var job in _jobs)
            {
                var match = _episodeIdentificationService.Match(job, summary.SeasonNumber, catalog.Episodes, _selected.Title, useDiscContext: true);
                if (match.Candidates.Count == 0) continue;
                var best = match.Candidates[0];
                bestByEpisode[best.Episode.EpisodeNumber] = Math.Max(bestByEpisode.GetValueOrDefault(best.Episode.EpisodeNumber), best.Score);
            }
            var evidence = bestByEpisode.Values.OrderByDescending(x => x).Take(3).ToList();
            ranked.Add((summary, evidence.Sum(), evidence.Count(x => x >= 55)));
        }

        var ordered = ranked.OrderByDescending(x => x.Support).ThenByDescending(x => x.Score).ToList();
        if (ordered.Count > 1 && ordered[0].Support > 0 &&
            (ordered[0].Support > ordered[1].Support || ordered[0].Score - ordered[1].Score >= 18))
        {
            StatusText.Text = $"Disc and file title clues suggest Season {ordered[0].Season.SeasonNumber:00}; verify episode matches below.";
            return ordered[0].Season;
        }
        return null;
    }

    private async void AutoSeason_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _selected.MediaType != "tv")
        {
            StatusText.Text = "Select a TV show first, or use Auto Identify to search for one.";
            return;
        }
        await LoadSeasonsAndAutoMapAsync();
    }

    private void EpisodeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox box && box.SelectedItem is TmdbEpisode ep && !string.IsNullOrWhiteSpace(ep.StillUrl))
            EpisodePreviewImage.Source = new BitmapImage(new Uri(ep.StillUrl));
    }

    private async void SeasonBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSeasons || _loadingEpisodes) return;
        if (_selected == null || _selected.MediaType != "tv") return;
        if (SeasonBox?.SelectedItem is not TmdbSeasonSummary season) return;

        try
        {
            await LoadEpisodesAsync(season.SeasonNumber);
        }
        catch (Exception ex)
        {
            MediaForgeLogger.Error("Season selection failed.", ex);
            StatusText.Text = "Season selection failed: " + ex.Message;
        }
    }

    private async Task LoadEpisodesAsync(int seasonNumber)
    {
        if (_selected == null || _selected.Id <= 0 || _loadingEpisodes) return;
        _loadingEpisodes = true;
        try
        {
            _tmdb ??= new TmdbService(_settings.TmdbAccessToken);
            StatusText.Text = "Loading episodes and reading source chapter timings...";
            _season = await _tmdb.GetSeasonAsync(_selected.Id, seasonNumber);
            await LoadChapterTimingsAsync();

            IReadOnlyList<TmdbEpisode> catalogEpisodes = _season.Episodes;
            var dvdGroup = FindDvdGroupForDisc();
            var dvdAssignments = _coordinator.GetDvdTitleAssignments(_jobs, dvdGroup);
            var hasCompilation = _jobs.Any(job => _structureService.Analyze(job, _season.Episodes).EstimatedEpisodeCount > 1) ||
                                 dvdAssignments.Values.Any(assigned => assigned.Count > 1);
            if (hasCompilation && _availableSeasons.Count > 1)
            {
                // Compilation segments can cross a season boundary, so expose the
                // complete show episode catalog as candidate choices.
                var otherSeasonNumbers = _availableSeasons.Select(x => x.SeasonNumber).Where(x => x != seasonNumber);
                var otherSeasons = await Task.WhenAll(otherSeasonNumbers.Select(x => _tmdb.GetSeasonAsync(_selected.Id, x)));
                catalogEpisodes = _season.Episodes.Concat(otherSeasons.SelectMany(x => x.Episodes))
                    .OrderBy(x => x.SeasonNumber).ThenBy(x => x.EpisodeNumber).ToList();
            }

            if (dvdGroup != null)
            {
                var releaseEpisodes = dvdGroup.Episodes.Select(x => new TmdbEpisode
                {
                    Id = x.Id, Name = x.Name, SeasonNumber = x.SeasonNumber,
                    EpisodeNumber = x.EpisodeNumber, RuntimeMinutes = x.RuntimeMinutes, AirDate = x.AirDate
                }).ToList();
                var releaseKeys = releaseEpisodes.Select(x => (x.SeasonNumber, x.EpisodeNumber)).ToHashSet();
                var availableEpisodes = catalogEpisodes;
                catalogEpisodes = availableEpisodes.Where(x => releaseKeys.Contains((x.SeasonNumber, x.EpisodeNumber)))
                    .Concat(releaseEpisodes.Where(x => !availableEpisodes.Any(existing => existing.SeasonNumber == x.SeasonNumber && existing.EpisodeNumber == x.EpisodeNumber)))
                    .OrderBy(x => x.SeasonNumber).ThenBy(x => x.EpisodeNumber).ToList();
            }

            _titleCardAssignments.Clear();
            await AnalyzeTitleCardsAsync(catalogEpisodes);
            BuildMappingRows(catalogEpisodes, seasonNumber);
            MappingGrid.Items.Refresh();
            var splitCount = _mappingRows.Count(x => x.IsSplitSegment);
            var splitSources = _mappingRows.Where(x => x.IsSplitSegment).Select(x => x.Job.Id).Distinct().Count();
            var sourceSummary = dvdGroup != null
                ? $"TMDB DVD group {dvdGroup.Name} + TMDB/TVmaze"
                : _tvMazeCatalog == null ? "TMDB" : $"TMDB + TVmaze ({_tvMazeCatalog.DvdLists.Count} DVD alternate list(s))";
            MappingHint.Text = splitSources > 0
                ? $"{sourceSummary}: {catalogEpisodes.Count} episode candidates; runtime/chapter patterns suggest {splitSources} compilation(s) and {splitCount} provisional ranges. Select the episode for each segment."
                : $"{sourceSummary}: loaded {_season.Episodes.Count} episodes for Season {seasonNumber:00}. Cross-source title, date, runtime, and DVD-order evidence appears in each match tooltip.";
            StatusText.Text = $"Season {seasonNumber:00}: {_season.Episodes.Count} episodes loaded.";
        }
        catch (Exception ex) { MediaForgeLogger.Error("Episode lookup failed.", ex); StatusText.Text = "Episode lookup failed: " + ex.Message; }
        finally { _loadingEpisodes = false; }
    }

    private async Task AnalyzeTitleCardsAsync(IReadOnlyList<TmdbEpisode> episodes)
    {
        if (string.IsNullOrWhiteSpace(_settings.FfmpegPath) || !File.Exists(_settings.FfmpegPath) ||
            string.IsNullOrWhiteSpace(_settings.TesseractPath) || !File.Exists(_settings.TesseractPath))
            return;

        var reader = new TitleCardOcrService(new ProcessRunner());
        foreach (var job in _jobs.Where(x => !string.IsNullOrWhiteSpace(x.SourcePath) && File.Exists(x.SourcePath)))
        {
            var structure = _structureService.Analyze(job, episodes);
            IReadOnlyList<double> times = structure.IsMultiEpisode &&
                structure.ChapterRanges.Count == structure.EstimatedEpisodeCount &&
                job.ChapterDurationsSeconds.Count > 0
                ? TitleCardOcrService.PlanSampleTimes(job.ChapterDurationsSeconds, structure.ChapterRanges)
                : new[] { 45d };

            try
            {
                StatusText.Text = $"Reading title card(s): {job.SourceName}";
                var samples = await reader.ReadFramesAsync(job, times, _settings.FfmpegPath, _settings.TesseractPath);
                var matches = samples.Select(sample => _titleCardMatcher.Match(sample.Text, episodes)).ToList();
                if (matches.Any(match => match != null)) _titleCardAssignments[job.Id] = matches;
            }
            catch (Exception ex)
            {
                MediaForgeLogger.Warn($"Title-card OCR was skipped for '{job.SourceName}': {ex.Message}");
            }
        }
    }

    private async Task LoadChapterTimingsAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.HandBrakeCliPath) || !File.Exists(_settings.HandBrakeCliPath)) return;
        var scanner = new HandBrakeService(new ProcessRunner());
        foreach (var job in _jobs.Where(x => x.ChapterDurationsSeconds.Count == 0 &&
                     !string.IsNullOrWhiteSpace(x.SourcePath) && File.Exists(x.SourcePath) &&
                     x.Status != JobStatus.Encoding && x.Status != JobStatus.Ripping))
        {
            try
            {
                StatusText.Text = $"Reading chapter timings: {job.SourceName}";
                job.ChapterDurationsSeconds = (await scanner.ScanChapterDurationsAsync(_settings.HandBrakeCliPath, job.SourcePath)).ToList();
                job.SourceChapterCount = job.ChapterDurationsSeconds.Count;
                if (job.SourceDurationSeconds is null)
                    job.SourceDurationSeconds = (long)Math.Round(job.ChapterDurationsSeconds.Sum());
                _db.Upsert(job);
            }
            catch (Exception ex)
            {
                MediaForgeLogger.Warn($"Could not scan chapters for '{job.SourceName}': {ex.Message}");
            }
        }
    }

    private void BuildMappingRows(IReadOnlyList<TmdbEpisode> episodes, int seasonNumber)
    {
        _mappingRows.Clear();
        var proposals = _coordinator.BuildMappingProposals(
            _jobs,
            episodes,
            seasonNumber,
            _selected?.Title,
            FindDvdGroupForDisc(),
            _tvMazeCatalog,
            _titleCardAssignments);

        foreach (var proposal in proposals)
        {
            _mappingRows.Add(new TvMappingRow(proposal.Job, proposal.Episodes)
            {
                SelectedEpisode = proposal.SelectedEpisode,
                ChapterStart = proposal.ChapterStart,
                ChapterEnd = proposal.ChapterEnd,
                IsSplitSegment = proposal.IsSplitSegment,
                StructureLabel = proposal.StructureLabel,
                StructureConfidence = proposal.StructureConfidence,
                StructureDetail = proposal.StructureDetail,
                MatchDisplay = proposal.MatchDisplay,
                MatchDetail = proposal.MatchDetail
            });
        }
    }

    private void AutoMap_Click(object sender, RoutedEventArgs e)
    {
        if (_season == null) { StatusText.Text = "Select a season first."; return; }
        BuildMappingRows(_season.Episodes, _season.SeasonNumber);
        MappingGrid.Items.Refresh();
        var reviewCount = _mappingRows.Count(x => x.SelectedEpisode == null);
        StatusText.Text = reviewCount > 0
            ? $"Episode evidence matched where strong; {reviewCount} segment(s) need review."
            : "Episode assignments use explicit numbering or a unique title match.";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) { StatusText.Text = "Select or Auto Identify a TMDB result first."; return; }
        var isTv = _selected.MediaType == "tv";
        if (!isTv && _jobs.Count > 1) { StatusText.Text = "A movie identification can only be applied to one source title."; return; }
        if (isTv)
        {
            if (_season == null)
            {
                StatusText.Text = "Select a season and map every title to an episode.";
                return;
            }

            var selections = _mappingRows
                .Select(row => new TvEpisodeSelection(row.Job, row.SelectedEpisode, row.ChapterStart, row.ChapterEnd, row.IsSplitSegment))
                .ToList();
            var existingIds = _db.LoadAll().Select(x => x.Id);
            var plan = IdentificationCoordinator.ValidateAndPlanTvApply(_selected, selections, existingIds);
            if (!plan.Success)
            {
                StatusText.Text = plan.ErrorMessage ?? "Could not apply TV identification.";
                return;
            }

            foreach (var target in plan.JobsToUpsert)
                _db.Upsert(target);
        }
        else
        {
            var j = _jobs[0];
            j.MediaType = "Movie";
            j.Title = _selected.Title;
            j.Year = int.TryParse(_selected.Year, out var y) ? y : null;
            j.TmdbId = _selected.Id;
            j.TmdbType = "movie";
            var wasEncoded = IdentificationCoordinator.IsAlreadyEncoded(j);
            j.Status = wasEncoded ? JobStatus.Encoded : JobStatus.Identify;
            j.Stage = wasEncoded ? "Identified - ready to organize" : "Identified";
            _db.Upsert(j);
        }
        Close();
    }

    private void ManualTvApply_Click(object sender, RoutedEventArgs e)
    {
        if (_jobs.Count != 1) { StatusText.Text = "Select exactly one source for Manual TV Entry."; return; }
        if (string.IsNullOrWhiteSpace(ManualShowBox.Text) || !int.TryParse(ManualYearBox.Text, out var year) || !int.TryParse(ManualSeasonBox.Text, out var season) || !int.TryParse(ManualEpisodeBox.Text, out var episode) || episode < 1 || string.IsNullOrWhiteSpace(ManualEpisodeTitleBox.Text))
        {
            StatusText.Text = "Enter show, year, season, episode, and episode title.";
            return;
        }
        var j = _jobs[0];
        j.MediaType = "TV Show";
        j.Title = ManualShowBox.Text.Trim();
        j.Year = year;
        j.Season = season;
        j.Episode = episode;
        j.EpisodeTitle = ManualEpisodeTitleBox.Text.Trim();
        j.TmdbId = null;
        j.TmdbType = "tv-manual";
        var encoded = j.Status == JobStatus.Encoded && !string.IsNullOrWhiteSpace(j.OutputPath) && File.Exists(j.OutputPath);
        j.Status = encoded ? JobStatus.Encoded : JobStatus.Identify;
        j.Stage = encoded ? "Manual TV metadata entered - ready to organize" : "Manual TV metadata entered";
        _db.Upsert(j);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    public sealed class TvMappingRow : INotifyPropertyChanged
    {
        public MediaJob Job { get; }
        public IReadOnlyList<TmdbEpisode> Episodes { get; }
        private TmdbEpisode? _selectedEpisode;
        private int? _chapterStart;
        private int? _chapterEnd;
        public int? ChapterStart { get => _chapterStart; set { if (_chapterStart == value) return; _chapterStart = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChapterStart))); } }
        public int? ChapterEnd { get => _chapterEnd; set { if (_chapterEnd == value) return; _chapterEnd = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChapterEnd))); } }
        public TmdbEpisode? SelectedEpisode { get => _selectedEpisode; set { if (ReferenceEquals(_selectedEpisode, value)) return; _selectedEpisode = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedEpisode))); } }
        public bool IsSplitSegment { get; set; }
        public int StructureConfidence { get; set; }
        public string StructureLabel { get; set; } = "";
        public string StructureDetail { get; set; } = "";
        public string MatchDisplay { get; set; } = "";
        public string MatchDetail { get; set; } = "";
        public string StructureDisplay => IsSplitSegment
            ? $"{StructureLabel} • {StructureConfidence}% • Ch. {ChapterStart}-{ChapterEnd}"
            : $"{StructureLabel} • {StructureConfidence}%";
        public int SegmentNumber => IsSplitSegment && ChapterStart.HasValue ? ChapterStart.Value : 0;
        public TvMappingRow(MediaJob job, IReadOnlyList<TmdbEpisode> episodes) { Job = job; Episodes = episodes; }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
