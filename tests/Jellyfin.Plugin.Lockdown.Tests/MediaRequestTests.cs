using Jellyfin.Plugin.Lockdown.Modules;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class MediaRequestTests : IDisposable
{
    private readonly World _world = new();
    private readonly Guid _item = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public void Dispose() => _world.Dispose();

    [Fact]
    public void AStreamIsReadFromItsPathAndQuery()
    {
        Assert.Equal(new MediaRequest(_item, "source", "live", "session"), Stream("MEDIASOURCEID=source&liveStreamId=live&playSessionId=session"));
        Assert.Equal(new MediaRequest(_item), Stream("mediaSourceId=&playSessionId=%20"));
    }

    [Fact]
    public void TheOldParamsValueReplacesTheOthers()
    {
        var parts = new string[29];
        parts[2] = "source2";
        parts[20] = "session2";
        parts[22] = "live2";

        Assert.Equal(
            new MediaRequest(_item, "source2", "live2", "session2"),
            Stream($"params={string.Join(';', parts)}&mediaSourceId=source&playSessionId=session"));
        Assert.Equal(new MediaRequest(_item, "source"), Stream("params=;;&mediaSourceId=source"));
    }

    [Fact]
    public void ARunningTranscodeIsWhatWillBeServed()
    {
        _world.Transcoding("session", "running");

        Assert.Equal("running", Stream("playSessionId=session").RunningSourceId);
        Assert.True(Stream("playSessionId=session&mediaSourceId=source").RunsAnotherSource);
        Assert.False(Stream("playSessionId=session&mediaSourceId=running").RunsAnotherSource);

        // Except when a live stream is asked for, which goes first.
        Assert.Null(Stream("playSessionId=session&liveStreamId=live").RunningSourceId);
        Assert.False(Stream("playSessionId=another").RunsAnotherSource);
    }

    [Fact]
    public void SubtitlesComeFromTheQueryBeforeThePath()
    {
        (string, string)[] route = [("routeItemId", _item.ToString("N")), ("routeMediaSourceId", "source")];

        Assert.Equal(new MediaRequest(_item, "source", PlaySessionId: "session"), MediaRequest.FromSubtitle(_world.Request("playSessionId=session", route).Request));
        Assert.Equal(
            new MediaRequest(_other, "source2"),
            MediaRequest.FromSubtitle(_world.Request($"itemId={_other}&itemId={_item}&mediaSourceId=source2", route).Request));
        Assert.Equal(new MediaRequest(_item, "source"), MediaRequest.FromSubtitle(_world.Request("itemId=", route).Request));
    }

    [Fact]
    public void AttachmentsComeFromThePath()
    {
        var http = _world.Request($"itemId={_other}&mediaSourceId=other", ("videoId", _item.ToString()), ("mediaSourceId", "source"));

        Assert.Equal(new MediaRequest(_item, "source"), MediaRequest.FromAttachment(http.Request));
    }

    [Fact]
    public void ASegmentIsTracedToTheTranscodeItIsAPartOf()
    {
        const string Playlist = "0123456789abcdef0123456789abcdef";
        _world.TranscodingTo(Playlist, "running");

        var wanted = Segment(Playlist + "17", "playSessionId=session");
        Assert.Equal((_item, "running", Playlist, "session", false), (wanted.ItemId, wanted.RunningSourceId, wanted.Playlist, wanted.PlaySessionId, wanted.IsUntraceable));
        // The start of an fMP4 stream, and a name in capitals.
        Assert.False(Segment(Playlist + "-1").IsUntraceable);
        Assert.Equal(Playlist, Segment(Playlist.ToUpperInvariant() + "0").Playlist);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef1x")]
    [InlineData("0123456789abcdef0123456789abcdef--1")]
    [InlineData("0123456789abcdef0123456789abcdef1\n")]
    [InlineData("../0123456789abcdef0123456789abcdef1")]
    [InlineData("fedcba9876543210fedcba98765432101")]
    public void AFileThatIsNoPartOfARunningTranscodeIsNot(string? segment)
    {
        _world.TranscodingTo("0123456789abcdef0123456789abcdef", "running");

        Assert.True(Segment(segment).IsUntraceable);
        Assert.Null(Segment(segment).RunningSourceId);
    }

    [Fact]
    public void ArtworkNamesItsItemOnly()
    {
        Assert.Equal(new MediaRequest(_item), MediaRequest.FromItem(_world.Request("tag=x", ("itemId", _item.ToString())).Request));
        Assert.Equal(MediaRequest.Unknown, MediaRequest.FromItem(_world.Request(null, ("itemId", "nonsense")).Request));
    }

    private MediaRequest Segment(string? segment, string? query = null)
        => MediaRequest.FromSegment(_world.Request(query, ("itemId", _item.ToString("N")), ("segmentId", segment!)).Request);

    private MediaRequest Stream(string query) => MediaRequest.FromStream(_world.Request(query, ("itemId", _item.ToString("N"))).Request);
}
