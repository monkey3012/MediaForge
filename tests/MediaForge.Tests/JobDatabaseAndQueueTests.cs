using MediaForge.Models;
using MediaForge.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MediaForge.Tests;

public sealed class JobDatabaseAndQueueTests
{
    [Fact]
    public void JobDatabase_RoundTripsJobMetadataChaptersAndDelete()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MediaForgeDbTest-" + Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(tempDir, "test.db");
        Directory.CreateDirectory(tempDir);

        try
        {
            var db = new JobDatabase(dbPath);
            var job = new MediaJob
            {
                Id = 42,
                SourceName = "A1_t00.mkv",
                SourcePath = @"D:\Rips\Naruto\A1_t00.mkv",
                Status = JobStatus.Identify,
                Stage = "Identified",
                Progress = 35,
                SourceDurationSeconds = 5400,
                SourceChapterCount = 5,
                ChapterDurationsSeconds = new List<double> { 90, 300, 300, 300, 300 },
                SourceKind = MediaSourceKind.BluRay,
                MediaType = "TV Show",
                Title = "Naruto",
                Year = 2002,
                Season = 3,
                Episode = 84,
                EpisodeTitle = "Roar, Chidori!",
                ChapterStart = 1,
                ChapterEnd = 5,
                RippedSizeBytes = 2_000_000_000,
                EncodedSizeBytes = 500_000_000
            };

            db.Upsert(job);

            var fetched = db.GetById(42);
            Assert.NotNull(fetched);
            Assert.Equal("Naruto", fetched!.Title);
            Assert.Equal(MediaSourceKind.BluRay, fetched.SourceKind);
            Assert.Equal(new double[] { 90, 300, 300, 300, 300 }, fetched.ChapterDurationsSeconds);
            Assert.Equal("1.50 GB (75.0%)", fetched.SizeSavingsDisplay);
            Assert.Single(db.LoadAll());

            db.Delete(42);
            Assert.Null(db.GetById(42));
            Assert.Empty(db.LoadAll());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsService_RoundTripsAppSettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MediaForgeSettings-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(tempDir, "settings.json");
        try
        {
            var svc = new SettingsService(path);
            var settings = new AppSettings { HandBrakePresetName = "Custom 1080p", IsDarkMode = false };
            svc.Save(settings);

            var loaded = svc.Load();
            Assert.Equal("Custom 1080p", loaded.HandBrakePresetName);
            Assert.False(loaded.IsDarkMode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ForgeQueueManager_EnforcesOrderPauseAndActiveIdentity()
    {
        var queue = new ForgeQueueManager();
        var j1 = new MediaJob { Id = 1, Status = JobStatus.Queued };
        var j2 = new MediaJob { Id = 2, Status = JobStatus.Queued };
        var j3 = new MediaJob { Id = 3, Status = JobStatus.Queued };
        var done = new MediaJob { Id = 4, Status = JobStatus.Completed };

        Assert.True(queue.TryEnqueue(j1));
        Assert.False(queue.TryEnqueue(j1)); // No duplicate enqueue
        Assert.True(queue.TryEnqueue(j2));
        Assert.True(queue.TryEnqueue(j3));
        Assert.False(queue.TryEnqueue(done)); // Completed skipped

        queue.MoveUp(new long[] { 3 });
        var positions = queue.GetQueuePositions();
        Assert.Equal(1, positions[1]);
        Assert.Equal(2, positions[3]);
        Assert.Equal(3, positions[2]);

        Assert.True(queue.TryDequeueNext(out var firstId));
        Assert.Equal(1, firstId);

        queue.SetActive(new MediaJob { Id = 1, Status = JobStatus.Encoding });
        Assert.True(queue.IsActive(1));
        Assert.False(queue.TryEnqueue(new MediaJob { Id = 1, Status = JobStatus.Queued }));

        queue.MarkRemoveAfterStop(1);
        Assert.True(queue.ConsumeRemoveAfterStop(1));
        Assert.False(queue.ConsumeRemoveAfterStop(1));

        Assert.True(queue.TogglePause());
        Assert.False(queue.TogglePause());
    }
}
