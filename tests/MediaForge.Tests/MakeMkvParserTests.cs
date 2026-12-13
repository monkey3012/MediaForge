using MediaForge.Models;
using MediaForge.Services;
using Xunit;

namespace MediaForge.Tests;

public sealed class MakeMkvParserTests
{
    [Fact]
    public void ParseDrives_SkipsUnusedSlotsAndExtractsDriveLetters()
    {
        const string robotOutput = """
            DRV:0,2,999,1,"BD-RE HL-DT-ST WH16NS40","PAW_PATROL_AIR_RESCUE","E:"
            DRV:1,256,999,0,"","",""
            DRV:2,0,999,0,"DVD-ROM Virtual","","F:\\"
            """;

        var drives = MakeMkvService.ParseDrives(robotOutput);

        Assert.Equal(2, drives.Count);
        Assert.Equal(0, drives[0].Index);
        Assert.Equal("E:", drives[0].DriveLetter);
        Assert.Equal("PAW_PATROL_AIR_RESCUE", drives[0].DiscName);
        Assert.Equal(2, drives[1].Index);
        Assert.Equal("F:", drives[1].DriveLetter);
    }

    [Fact]
    public void ParseTitles_DetectsSourceKindAndPrioritizesRuntimeOverRawSize()
    {
        const string robotOutput = """
            CINFO:1,6209,"Blu-ray disc"
            TINFO:0,2,0,"Feature Film"
            TINFO:0,8,0,"24"
            TINFO:0,9,0,"1:52:10"
            TINFO:0,11,0,"25300000000"
            TINFO:0,16,0,"00800.mpls"
            SINFO:0,0,1,6201,"Video"
            SINFO:0,1,1,6202,"Audio"
            TINFO:1,2,0,"Menu Bumper"
            TINFO:1,8,0,"1"
            TINFO:1,9,0,"0:00:45"
            TINFO:1,11,0,"9000000000"
            SINFO:1,0,1,6201,"Video"
            """;

        var titles = MakeMkvService.ParseTitles(robotOutput);

        Assert.Equal(2, titles.Count);
        var main = titles[0];
        var bumper = titles[1];

        Assert.Equal(0, main.Index);
        Assert.Equal(MediaSourceKind.BluRay, main.SourceKind);
        Assert.Equal(24, main.Chapters);
        Assert.True(main.IsLikelyMainTitle);
        Assert.Equal("25.30 GB", main.DisplaySize);

        Assert.Equal(1, bumper.Index);
        Assert.False(bumper.IsLikelyMainTitle);
        Assert.True(main.MainScore > bumper.MainScore);
    }

    [Fact]
    public void HandBrakeBuildArguments_IncludesChaptersAndClampsEndToStart()
    {
        var hb = new HandBrakeService(new ProcessRunner());
        var args = hb.BuildArguments("D:\\in.mkv", "E:\\out.mp4", "Fast 1080p30", presetFile: null, chapterStart: 6, chapterEnd: 10);
        Assert.Contains("--preset \"Fast 1080p30\"", args);
        Assert.Contains("--format av_mp4", args);
        Assert.Contains("--chapters 6-10", args);

        var clamped = hb.BuildArguments("D:\\in.mkv", "E:\\out.mp4", "Fast 1080p30", presetFile: null, chapterStart: 8, chapterEnd: 3);
        Assert.Contains("--chapters 8-8", clamped);
    }
}
