using System.Security.Cryptography;
using IBK.Bots.Core.Backups;

namespace IBK.Bots.Core.Tests.Backups;

/// <summary>
/// The encrypted copy (plan/21 §4). What is worth testing here is not that AES works — it is that the framing does
/// not undo it: a file that was cut short, a frame that was moved, or an end marker that was flipped must all fail,
/// because each of them is a way to hand somebody a backup that restores to less than it should.
/// </summary>
public sealed class BackupArchiveTests
{
    private static readonly string Key = BackupArchive.NewKey();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024)]
    [InlineData(BackupArchive.FrameSize - 1)]
    [InlineData(BackupArchive.FrameSize)]
    [InlineData(BackupArchive.FrameSize + 1)]
    [InlineData((BackupArchive.FrameSize * 2) + 77)]
    public async Task WhatGoesInComesOutAsync(int size)
    {
        byte[] original = RandomNumberGenerator.GetBytes(size);

        Assert.Equal(original, await RoundTripAsync(original));
    }

    [Fact]
    public async Task AnotherKeyDoesNotOpenItAsync()
    {
        byte[] encrypted = await EncryptAsync(RandomNumberGenerator.GetBytes(4096));

        await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(encrypted, BackupArchive.NewKey()));
    }

    [Fact]
    public async Task SomethingThatIsNotABackupIsRefusedAsync()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync("MFB1 plus some bytes"u8.ToArray(), Key));
    }

    /// <summary>
    /// The one that framing exists for. Cutting the file after a whole frame leaves every remaining tag valid, so
    /// without the end marker in the sealed data this would decrypt happily to half a database.
    /// </summary>
    [Fact]
    public async Task ATruncatedFileIsRefusedRatherThanRestoredInPartAsync()
    {
        // Two frames and a bit, so there is a frame boundary to cut on.
        byte[] encrypted = await EncryptAsync(RandomNumberGenerator.GetBytes((BackupArchive.FrameSize * 2) + 10));
        int oneFrame = 4 + 4 + 1 + 12 + 16 + BackupArchive.FrameSize;

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(
            () => DecryptAsync(encrypted[..oneFrame], Key));

        Assert.Contains("неповний", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Flipping the "this is the last frame" byte is caught, because it is sealed as well as written.</summary>
    [Fact]
    public async Task ChangingTheEndMarkerBreaksTheTagAsync()
    {
        byte[] encrypted = await EncryptAsync(RandomNumberGenerator.GetBytes(64));
        int flagAt = 4 + 4;
        Assert.Equal(1, encrypted[flagAt]);
        encrypted[flagAt] = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(encrypted, Key));
    }

    [Fact]
    public async Task ChangingOneByteOfTheCipherTextBreaksTheTagAsync()
    {
        byte[] encrypted = await EncryptAsync(RandomNumberGenerator.GetBytes(64));
        encrypted[^1] ^= 0xFF;

        await Assert.ThrowsAsync<InvalidDataException>(() => DecryptAsync(encrypted, Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64 at all !!")]
    [InlineData("c2hvcnQ=")]
    public void AKeyThatIsNotOneIsRefusedBeforeAnythingIsWritten(string? key)
    {
        Assert.False(BackupArchive.IsKeyUsable(key));
    }

    [Fact]
    public void AFreshKeyIsUsableAndDifferentEveryTime()
    {
        string one = BackupArchive.NewKey();
        string two = BackupArchive.NewKey();

        Assert.True(BackupArchive.IsKeyUsable(one));
        Assert.NotEqual(one, two);
    }

    [Theory]
    [InlineData("ibk-20260922.dump", "2026-09-22")]
    [InlineData("ibk-20260922.dump.enc", "2026-09-22")]
    public void ADayIsReadBackFromTheName(string name, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), BackupNames.DayOf(name));
    }

    [Theory]
    [InlineData("something-else.dump")]
    [InlineData("ibk-notaday.dump")]
    [InlineData("ibk-.dump")]
    public void AFileThatIsNotOursHasNoDay(string name)
    {
        Assert.Null(BackupNames.DayOf(name));
    }

    private static async Task<byte[]> RoundTripAsync(byte[] original) =>
        await DecryptAsync(await EncryptAsync(original), Key);

    private static async Task<byte[]> EncryptAsync(byte[] plaintext)
    {
        using MemoryStream input = new(plaintext);
        using MemoryStream output = new();
        await BackupArchive.EncryptAsync(input, output, Key, CancellationToken.None);
        return output.ToArray();
    }

    private static async Task<byte[]> DecryptAsync(byte[] payload, string key)
    {
        using MemoryStream input = new(payload);
        using MemoryStream output = new();
        await BackupArchive.DecryptAsync(input, output, key, CancellationToken.None);
        return output.ToArray();
    }
}
