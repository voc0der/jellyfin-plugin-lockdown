using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Lockdown.Tests;

public sealed class TagSignerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lockdown-tests").FullName;
    private readonly Clock _clock = new();
    private readonly Caller _caller = new(Guid.NewGuid(), 0x0123456789abcdef);
    private readonly MediaRequest _wanted = new(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "live");
    private readonly LockdownPaths _paths;
    private readonly TagSigner _signer;

    public TagSignerTests()
    {
        _paths = new LockdownPaths(Path.Join(_folder, "lockdown"));
        _signer = Signer();
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ATagSaysWhoItIsForAndUntilWhen()
    {
        var tag = Sign();

        Assert.Matches("^[A-Za-z0-9_-]{131}$", tag);
        Assert.Equal((_caller, _clock.Now + TimeSpan.FromHours(6)), _signer.Read(tag, TagPurpose.Playback, _wanted));
    }

    [Fact]
    public void ATagIsGoodForNothingElse()
    {
        var tag = Sign();

        Assert.Null(_signer.Read(tag, TagPurpose.Attachment, _wanted));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { ItemId = Guid.NewGuid() }));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { ItemId = null }));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { MediaSourceId = "another" }));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { MediaSourceId = null }));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { LiveStreamId = "another" }));
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted with { LiveStreamId = null }));
    }

    [Fact]
    public void AClientMayWriteTheMediaSourceItsOwnWay()
    {
        var dashed = Guid.Parse(_wanted.MediaSourceId!).ToString("D").ToUpperInvariant();

        Assert.NotNull(_signer.Read(Sign(), TagPurpose.Playback, _wanted with { MediaSourceId = dashed }));
    }

    [Fact]
    public void ATagEnds()
    {
        var tag = Sign();

        _clock.Now += TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1);
        Assert.NotNull(_signer.Read(tag, TagPurpose.Playback, _wanted));
        _clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted));
    }

    [Fact]
    public void ATagWithAnyCharacterChangedIsRefused()
    {
        var tag = Sign();
        for (var i = 0; i < tag.Length; i++)
        {
            var changed = tag.ToCharArray();
            // Far enough along the alphabet to change bits that count, even in the last character.
            changed[i] = changed[i] == 'A' ? 'Q' : 'A';
            Assert.True(_signer.Read(new string(changed), TagPurpose.Playback, _wanted) is null, $"changed at {i}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64url!")]
    [InlineData("dG9vIHNob3J0")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    public void AnythingElseIsRefused(string tag) => Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted));

    [Fact]
    public void ATagHoldsNoSecret()
    {
        var token = Guid.NewGuid().ToString("N");
        var tag = _signer.Sign(TagPurpose.Playback, new Caller(Guid.NewGuid(), Caller.Hash(token)), _wanted with { PlaySessionId = "the session" }, _clock.Now);
        var bytes = System.Buffers.Text.Base64Url.DecodeFromChars(tag);

        Assert.Equal(-1, bytes.AsSpan().IndexOf(Convert.FromHexString(token)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf("the session"u8));
    }

    [Fact]
    public void TagsSurviveARestart() => Assert.NotNull(Signer().Read(Sign(), TagPurpose.Playback, _wanted));

    [Fact]
    public void ANewKeyEndsThem()
    {
        var tag = Sign();
        _signer.Rotate();

        Assert.Null(_signer.Read(tag, TagPurpose.Playback, _wanted));
        Assert.Null(Signer().Read(tag, TagPurpose.Playback, _wanted));
        Assert.NotNull(Signer().Read(Sign(), TagPurpose.Playback, _wanted));
    }

    [Fact]
    public void OnlyTheServerCanReadTheKey()
    {
        Sign();

        Assert.Equal(32, File.ReadAllBytes(_paths.SigningKey).Length);
        Assert.Equal([_paths.SigningKey], Directory.GetFiles(_paths.Folder));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_paths.SigningKey));
        }
    }

    [Fact]
    public void ADamagedKeyIsReplaced()
    {
        Directory.CreateDirectory(_paths.Folder);
        File.WriteAllBytes(_paths.SigningKey, [1, 2, 3]);

        Assert.NotNull(_signer.Read(Sign(), TagPurpose.Playback, _wanted));
        Assert.Equal(32, File.ReadAllBytes(_paths.SigningKey).Length);
    }

    private TagSigner Signer() => new(_paths, _clock, NullLogger<TagSigner>.Instance);

    private string Sign() => _signer.Sign(TagPurpose.Playback, _caller, _wanted, _clock.Now + TimeSpan.FromHours(6));
}
