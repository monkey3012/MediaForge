using MediaForge.Services;
using Xunit;

namespace MediaForge.Tests;

public sealed class PlexNamingServiceTests
{
    private readonly PlexNamingService _plex = new();

    [Fact]
    public void MovieAndTvNaming_SanitizeInvalidCharactersAndPadNumbers()
    {
        Assert.Equal("District 9 (2009)", _plex.MovieFolder("District 9", 2009));
        Assert.Equal("District 9 (2009).mp4", _plex.MovieFile("District 9", 2009));
        Assert.Equal("Season 03", _plex.SeasonFolder(3));

        var episodeFile = _plex.EpisodeFile("Paw Patrol", 2013, 11, 28, "Air Rescue: Pups Save the Airport");
        Assert.DoesNotContain(':', episodeFile);
        Assert.StartsWith("Paw Patrol (2013) - s11e28 - ", episodeFile);
        Assert.EndsWith(".mp4", episodeFile);
    }

    [Fact]
    public void UniquePath_AppendsIncrementingCounterWhenFilesExist()
    {
        var dir = Path.Combine(Path.GetTempPath(), "MediaForgeTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var basePath = Path.Combine(dir, "District 9 (2009).mp4");
            Assert.Equal(basePath, _plex.UniquePath(basePath));

            File.WriteAllText(basePath, "v1");
            var second = Path.Combine(dir, "District 9 (2009) (2).mp4");
            Assert.Equal(second, _plex.UniquePath(basePath));

            File.WriteAllText(second, "v2");
            var third = Path.Combine(dir, "District 9 (2009) (3).mp4");
            Assert.Equal(third, _plex.UniquePath(basePath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
