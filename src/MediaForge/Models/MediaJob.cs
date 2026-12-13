using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace MediaForge.Models;

public enum JobStatus { Queued, Ripping, Ripped, Encoding, Encoded, Identify, Organizing, Completed, Failed, Cancelled }

public sealed class MediaJob : INotifyPropertyChanged
{
    private string _sourceName = "";
    private string _sourcePath = "";
    private JobStatus _status = JobStatus.Queued;
    private string _stage = "Queued";
    private int _progress;
    private string? _mediaType;
    private string? _title;
    private int? _year;
    private int? _season;
    private int? _episode;
    private string? _episodeTitle;
    private string? _outputPath;
    private string? _errorMessage;
    private int _queuePosition;
    private long? _rippedSizeBytes;
    private long? _encodedSizeBytes;

    public event PropertyChangedEventHandler? PropertyChanged;

    public long Id { get; set; }

    public string SourceName
    {
        get => _sourceName;
        set => SetField(ref _sourceName, value);
    }

    public string SourcePath
    {
        get => _sourcePath;
        set
        {
            if (SetField(ref _sourcePath, value))
                OnPropertyChanged(nameof(FileName));
        }
    }

    public string FileName => string.IsNullOrWhiteSpace(SourcePath) ? "" : Path.GetFileName(SourcePath);
    public int? ChapterStart { get; set; }
    public int? ChapterEnd { get; set; }
    public long? SourceDurationSeconds { get; set; }
    public int? SourceChapterCount { get; set; }
    public List<double> ChapterDurationsSeconds { get; set; } = new();
    public MediaSourceKind SourceKind { get; set; } = MediaSourceKind.Unknown;

    public JobStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    public string Stage
    {
        get => _stage;
        set => SetField(ref _stage, value);
    }

    public int Progress
    {
        get => _progress;
        set => SetField(ref _progress, value);
    }

    public string? MediaType
    {
        get => _mediaType;
        set => SetField(ref _mediaType, value);
    }

    public string? Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public int? Year
    {
        get => _year;
        set => SetField(ref _year, value);
    }

    public int? Season
    {
        get => _season;
        set => SetField(ref _season, value);
    }

    public int? Episode
    {
        get => _episode;
        set => SetField(ref _episode, value);
    }

    public string? EpisodeTitle
    {
        get => _episodeTitle;
        set => SetField(ref _episodeTitle, value);
    }

    public string? OutputPath
    {
        get => _outputPath;
        set => SetField(ref _outputPath, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    public int QueuePosition
    {
        get => _queuePosition;
        set => SetField(ref _queuePosition, value);
    }

    public int? TmdbId { get; set; }
    public string? TmdbType { get; set; }

    // Actual bytes on disk at the major workflow boundaries.
    // RippedSizeBytes is the MKV size after MakeMKV/import.
    // EncodedSizeBytes is the MP4 size after HandBrake finishes.
    public long? RippedSizeBytes
    {
        get => _rippedSizeBytes;
        set
        {
            if (SetField(ref _rippedSizeBytes, value))
            {
                OnPropertyChanged(nameof(RippedSizeDisplay));
                OnPropertyChanged(nameof(SizeSavingsDisplay));
            }
        }
    }

    public long? EncodedSizeBytes
    {
        get => _encodedSizeBytes;
        set
        {
            if (SetField(ref _encodedSizeBytes, value))
            {
                OnPropertyChanged(nameof(EncodedSizeDisplay));
                OnPropertyChanged(nameof(SizeSavingsDisplay));
            }
        }
    }

    public string RippedSizeDisplay => FormatSize(RippedSizeBytes);
    public string EncodedSizeDisplay => FormatSize(EncodedSizeBytes);

    public string SizeSavingsDisplay
    {
        get
        {
            if (RippedSizeBytes is not > 0 || EncodedSizeBytes is not > 0) return "—";
            var saved = RippedSizeBytes.Value - EncodedSizeBytes.Value;
            var percent = saved / (double)RippedSizeBytes.Value * 100.0;
            return saved >= 0
                ? $"{FormatSize(saved)} ({percent:0.0}%)"
                : $"+{FormatSize(-saved)}";
        }
    }

    public static string FormatSize(long? bytes)
    {
        if (bytes is null || bytes <= 0) return "—";
        const double mb = 1_000_000d;
        const double gb = 1_000_000_000d;
        return bytes.Value >= gb
            ? $"{bytes.Value / gb:0.00} GB"
            : $"{bytes.Value / mb:0.00} MB";
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
