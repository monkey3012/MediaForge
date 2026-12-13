using MediaForge.Models;
using MediaForge.Services;
using Xunit;

namespace MediaForge.Tests;

public sealed class IdentificationCoordinatorTests
{
    [Theory]
    [InlineData("Gilmore Girls Season 7 Disc 2_t01", "Gilmore Girls")]
    [InlineData("Naruto_HD_Set_Disc_1_A1_t00", "Naruto")]
    [InlineData("District.9.2009.1080p.BluRay.x264", "District 9 2009")]
    [InlineData("title_01", "")]
    [InlineData("playlist", "")]
    public void CleanSourceName_StripsAuthoringAndGenericNoise(string input, string expected)
    {
        Assert.Equal(expected, TextNormalizer.CleanSourceName(input));
    }

    [Fact]
    public void BuildIdentificationQuery_WalksAncestorFoldersForOpaqueMakeMkvFiles()
    {
        var path = Path.Combine("D:", "TV Shows", "Gilmore Girls", "Season 7", "Disc 2", "A1_t00.mkv");
        var job = new MediaJob { SourceName = "A1_t00.mkv", SourcePath = path };

        Assert.Equal("Gilmore Girls", TextNormalizer.BuildIdentificationQuery(new[] { job }));
    }

    [Fact]
    public void EpisodeMatcher_AutoSuppressesRecurringShowMotifsWithoutHardcoding()
    {
        var matcher = new EpisodeIdentificationService();
        var friendsEpisodes = new[]
        {
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 1, Name = "The One Where Monica Gets a Roommate" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 2, Name = "The One with the Sonogram at the End" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 3, Name = "The One with the Thumb" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 4, Name = "The One with George Stephanopoulos" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 5, Name = "The One with the East German Laundry Detergent" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 6, Name = "The One with the Butt" },
            new TmdbEpisode { SeasonNumber = 1, EpisodeNumber = 7, Name = "The One with the Blackout" }
        };

        var job = new MediaJob
        {
            SourceName = "A1_t03 - The One with the Blackout.mkv",
            SourcePath = Path.Combine("D:", "DVD", "Friends S1", "A1_t03 - The One with the Blackout.mkv")
        };

        var match = matcher.Match(job, 1, friendsEpisodes, "Friends");
        Assert.NotNull(match.SuggestedEpisode);
        Assert.Equal(7, match.SuggestedEpisode!.EpisodeNumber);
    }

    [Fact]
    public void Coordinator_FlagsTvMazeNumberingConflictInsteadOfAutoAssigning()
    {
        var coordinator = new IdentificationCoordinator();
        var tmdbEpisodes = new[]
        {
            new TmdbEpisode { Id = 1, SeasonNumber = 1, EpisodeNumber = 4, Name = "Firefly Train Job", AirDate = "2002-09-20", RuntimeMinutes = 44 },
            new TmdbEpisode { Id = 2, SeasonNumber = 1, EpisodeNumber = 5, Name = "Bushwhacked", AirDate = "2002-09-27", RuntimeMinutes = 44 }
        };
        var tvMaze = new TvMazeCatalog
        {
            Show = new TvMazeShowDto { Id = 99, Name = "Firefly" },
            Episodes = new List<TvMazeEpisodeDto>
            {
                new() { Id = 500, Season = 1, Number = 1, Name = "Firefly Train Job", AirDate = "2002-09-20", Runtime = 44 }
            }
        };
        var job = new MediaJob
        {
            Id = 10,
            SourceName = "Firefly Train Job.mkv",
            SourcePath = Path.Combine("D:", "Rips", "Firefly Train Job.mkv")
        };

        var proposals = coordinator.BuildMappingProposals(
            new[] { job },
            tmdbEpisodes,
            seasonNumber: 1,
            showTitle: "Firefly",
            dvdGroup: null,
            tvMazeCatalog: tvMaze,
            titleCardAssignments: new Dictionary<long, IReadOnlyList<EpisodeTitleCardMatch?>>());

        Assert.Single(proposals);
        Assert.Null(proposals[0].SelectedEpisode);
        Assert.Contains("numbering differs", proposals[0].MatchDisplay, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateAndPlanTvApply_SplitsMultiEpisodeSourceWithCleanUniqueNamesAndIds()
    {
        var show = new TmdbSearchResult { Id = 46260, Title = "Naruto", Date = "2002-10-03", MediaType = "tv" };
        var ep83 = new TmdbEpisode { Id = 1083, SeasonNumber = 3, EpisodeNumber = 83, Name = "Ep 83" };
        var ep84 = new TmdbEpisode { Id = 1084, SeasonNumber = 3, EpisodeNumber = 84, Name = "Ep 84" };
        var original = new MediaJob
        {
            Id = 500,
            SourceName = "A1_t00.mkv",
            SourcePath = @"D:\DVD\Naruto\A1_t00.mkv",
            SourceKind = MediaSourceKind.BluRay,
            RippedSizeBytes = 10_000_000_000
        };

        var selections = new[]
        {
            new TvEpisodeSelection(original, ep83, ChapterStart: 1, ChapterEnd: 5, IsSplitSegment: true),
            new TvEpisodeSelection(original, ep84, ChapterStart: 6, ChapterEnd: 10, IsSplitSegment: true)
        };

        var plan = IdentificationCoordinator.ValidateAndPlanTvApply(
            show,
            selections,
            existingJobIds: new long[] { 500 },
            isAlreadyEncodedOverride: _ => false);

        Assert.True(plan.Success);
        Assert.Equal(2, plan.JobsToUpsert.Count);
        Assert.Equal(500, plan.JobsToUpsert[0].Id);
        Assert.NotEqual(500, plan.JobsToUpsert[1].Id);
        Assert.Equal("A1_t00.mkv [Ch 1-5]", plan.JobsToUpsert[0].SourceName);
        Assert.Equal("A1_t00.mkv [Ch 6-10]", plan.JobsToUpsert[1].SourceName);
        Assert.Equal(original.SourcePath, plan.JobsToUpsert[0].SourcePath);
        Assert.Equal(original.SourcePath, plan.JobsToUpsert[1].SourcePath);
        Assert.Equal(1, plan.JobsToUpsert[0].ChapterStart);
        Assert.Equal(5, plan.JobsToUpsert[0].ChapterEnd);
        Assert.Equal(6, plan.JobsToUpsert[1].ChapterStart);
        Assert.Equal(10, plan.JobsToUpsert[1].ChapterEnd);
    }

    [Fact]
    public void ValidateAndPlanTvApply_RejectsDuplicateEpisodesAndInvalidChapterRanges()
    {
        var show = new TmdbSearchResult { Id = 1, Title = "Test Show", Date = "2020-01-01", MediaType = "tv" };
        var ep1 = new TmdbEpisode { Id = 101, SeasonNumber = 1, EpisodeNumber = 1, Name = "Pilot" };
        var ep2 = new TmdbEpisode { Id = 102, SeasonNumber = 1, EpisodeNumber = 2, Name = "Second" };
        var job = new MediaJob { Id = 10, SourceName = "t00.mkv", SourcePath = @"D:\t00.mkv" };

        var dupPlan = IdentificationCoordinator.ValidateAndPlanTvApply(
            show,
            new[]
            {
                new TvEpisodeSelection(job, ep1, 1, 5, true),
                new TvEpisodeSelection(job, ep1, 6, 10, true)
            },
            new long[] { 10 },
            _ => false);
        Assert.False(dupPlan.Success);

        var badRangePlan = IdentificationCoordinator.ValidateAndPlanTvApply(
            show,
            new[]
            {
                new TvEpisodeSelection(job, ep1, 5, 2, true),
                new TvEpisodeSelection(job, ep2, 6, 10, true)
            },
            new long[] { 10 },
            _ => false);
        Assert.False(badRangePlan.Success);
    }
}
