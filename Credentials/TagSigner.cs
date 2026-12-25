using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Lockdown.Modules;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Lockdown.Credentials;

/// <summary>
/// What a signed tag is for. One made for one purpose is no good for the other.
/// </summary>
public enum TagPurpose
{
    /// <summary>Playing a media source.</summary>
    Playback = 1,

    /// <summary>Fetching the files inside it.</summary>
    Attachment = 2
}

/// <summary>
/// Makes and checks tags that say which login may fetch which media source, and until when.
/// </summary>
/// <remarks>
/// A tag ends up in URLs and proxy logs, so it holds neither the login token nor the playback session.
/// It is the following, then an HMAC-SHA256 of it, in base64url: version (1 byte), purpose (1), expiry
/// in Unix seconds (8), user (16, empty for an API key), item (16), a hash of the media source and
/// live stream (16), and a hash of the login token (8).
/// </remarks>
public sealed class TagSigner
{
    private const byte Version = 1;
    private const int KeyLength = 32;
    private const int PurposeAt = 1, ExpiryAt = 2, UserAt = 10, ItemAt = 26, SourceAt = 42, TokenAt = 58, SignatureAt = 66;
    private const int SourceLength = TokenAt - SourceAt;
    private const int TagLength = SignatureAt + HMACSHA256.HashSizeInBytes;

    private readonly LockdownPaths _paths;
    private readonly TimeProvider _clock;
    private readonly ILogger<TagSigner> _logger;
    private readonly Lock _lock = new();
    private volatile byte[]? _key;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagSigner"/> class.
    /// </summary>
    /// <param name="paths">Where the key goes.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Logger.</param>
    public TagSigner(LockdownPaths paths, TimeProvider clock, ILogger<TagSigner> logger)
    {
        _paths = paths;
        _clock = clock;
        _logger = logger;
    }

    private byte[] Key
    {
        get
        {
            if (_key is { } known)
            {
                return known;
            }

            lock (_lock)
            {
                return _key ??= Load();
            }
        }
    }

    /// <summary>
    /// Makes a tag.
    /// </summary>
    /// <param name="purpose">What it is for.</param>
    /// <param name="caller">The login it is for.</param>
    /// <param name="wanted">The item, media source and live stream it is good for.</param>
    /// <param name="expires">When it ends.</param>
    /// <returns>The tag.</returns>
    public string Sign(TagPurpose purpose, Caller caller, MediaRequest wanted, DateTimeOffset expires)
    {
        Span<byte> tag = stackalloc byte[TagLength];
        tag[0] = Version;
        tag[PurposeAt] = (byte)purpose;
        BinaryPrimitives.WriteInt64BigEndian(tag[ExpiryAt..], expires.ToUnixTimeSeconds());
        caller.UserId.TryWriteBytes(tag[UserAt..]);
        wanted.ItemId.GetValueOrDefault().TryWriteBytes(tag[ItemAt..]);
        HashSource(wanted, tag[SourceAt..TokenAt]);
        BinaryPrimitives.WriteUInt64BigEndian(tag[TokenAt..], caller.TokenHash);
        HMACSHA256.HashData(Key, tag[..SignatureAt], tag[SignatureAt..]);
        return Base64Url.EncodeToString(tag);
    }

    /// <summary>
    /// Checks a tag.
    /// </summary>
    /// <param name="tag">The tag as sent.</param>
    /// <param name="purpose">What it is being used for.</param>
    /// <param name="wanted">What the request asks for.</param>
    /// <returns>The login it was made for and when it ends, or <c>null</c> if it is no good here.</returns>
    public (Caller Caller, DateTimeOffset Expires)? Read(string tag, TagPurpose purpose, MediaRequest wanted)
    {
        Span<byte> bytes = stackalloc byte[TagLength];
        if (!Base64Url.IsValid(tag, out var length)
            || length != TagLength
            || !Base64Url.TryDecodeFromChars(tag, bytes, out _))
        {
            return null;
        }

        Span<byte> signature = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(Key, bytes[..SignatureAt], signature);
        if (!CryptographicOperations.FixedTimeEquals(signature, bytes[SignatureAt..]))
        {
            return null;
        }

        // The signature is good, so this server wrote the rest.
        Span<byte> source = stackalloc byte[SourceLength];
        HashSource(wanted, source);
        var expires = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt64BigEndian(bytes[ExpiryAt..]));
        return bytes[0] == Version
            && bytes[PurposeAt] == (byte)purpose
            && expires > _clock.GetUtcNow()
            && new Guid(bytes[ItemAt..SourceAt]) == wanted.ItemId
            && source.SequenceEqual(bytes[SourceAt..TokenAt])
                ? (new Caller(new Guid(bytes[UserAt..ItemAt]), BinaryPrimitives.ReadUInt64BigEndian(bytes[TokenAt..])), expires)
                : null;
    }

    /// <summary>
    /// Makes a new key, which ends every tag signed so far.
    /// </summary>
    public void Rotate()
    {
        lock (_lock)
        {
            _key = Create();
        }

        _logger.LogInformation("Made a new signing key. Tags signed with the old one no longer work");
    }

    private static void HashSource(MediaRequest wanted, Span<byte> destination)
    {
        // Clients do not all write an ID the way they were given it.
        var source = Guid.TryParse(wanted.MediaSourceId, out var id) ? id.ToString("N") : wanted.MediaSourceId;
        SHA256.HashData(Encoding.UTF8.GetBytes($"{source}\n{wanted.LiveStreamId}")).AsSpan(..SourceLength).CopyTo(destination);
    }

    private byte[] Load()
    {
        if (!File.Exists(_paths.SigningKey))
        {
            return Create();
        }

        var key = File.ReadAllBytes(_paths.SigningKey);
        if (key.Length == KeyLength)
        {
            return key;
        }

        _logger.LogWarning("The signing key in {Path} is damaged, so a new one replaces it", _paths.SigningKey);
        return Create();
    }

    private byte[] Create()
    {
        Directory.CreateDirectory(_paths.Folder);
        var key = RandomNumberGenerator.GetBytes(KeyLength);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Written beside the old one and then moved over it, so a crash cannot leave half a key.
        var temporary = _paths.SigningKey + ".new";
        File.Delete(temporary);
        using (var file = new FileStream(temporary, options))
        {
            file.Write(key);
        }

        File.Move(temporary, _paths.SigningKey, overwrite: true);
        return key;
    }
}
