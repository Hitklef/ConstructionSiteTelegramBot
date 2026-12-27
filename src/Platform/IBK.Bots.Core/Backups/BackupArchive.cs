using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IBK.Bots.Core.Backups;

/// <summary>
/// The encrypted form of a dump (plan/21 §4): AES-256-GCM under <c>Backup:Key</c>, written and read by this same
/// binary so that a server needs no other tool to get its data back (<c>--decrypt-backup</c>).
/// <para>
/// Encrypting the whole file as one buffer is fine for a small SQLite copy and wrong
/// here: a <c>pg_dump</c> grows with the business, and holding it twice in memory is a limit nobody wants to meet at
/// two in the morning. So <c>IBK1</c> is framed — the file is a header and then frames of at most
/// <see cref="FrameSize"/> plaintext bytes, each sealed on its own, and both directions stream.
/// </para>
/// <para>
/// Framing an AEAD needs care, because on its own it lets somebody reorder, drop or splice frames without breaking
/// any single tag. Each frame is therefore sealed over associated data of its own index and whether it is the last
/// one, so a truncated file fails on the missing end marker, a reordered one fails on the index, and frames from two
/// different backups cannot be mixed. That is the whole reason this is not a loop around the simple version.
/// </para>
/// </summary>
public static class BackupArchive
{
    /// <summary>Plaintext per frame: four mebibytes, so a large dump costs a bounded amount of memory.</summary>
    public const int FrameSize = 4 * 1024 * 1024;

    /// <summary>The extension an encrypted copy carries.</summary>
    public const string Extension = ".enc";

    private const int NonceSize = 12;

    private const int TagSize = 16;

    private const int KeySize = 32;

    private const int LengthSize = 4;

    /// <summary>The one plaintext byte of a frame header: whether this frame ends the file. It is also sealed into
    /// the associated data, so flipping it in the file breaks the tag — the reader may trust it and need not guess.</summary>
    private const int FlagSize = 1;

    private static ReadOnlySpan<byte> Magic => "IBK1"u8;

    private static int HeaderSize => LengthSize + FlagSize + NonceSize + TagSize;

    /// <summary>A fresh key in the shape <c>.env</c> wants, for the runbook's "generate one" step.</summary>
    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));

    /// <summary>Whether this text is a usable key, without saying which half is wrong to anybody but the caller.</summary>
    public static bool IsKeyUsable(string? keyBase64) => TryParseKey(keyBase64, out _, out _);

    public static async Task EncryptAsync(Stream plaintext, Stream destination, string keyBase64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentNullException.ThrowIfNull(destination);

        byte[] key = ParseKey(keyBase64);
        await destination.WriteAsync(Magic.ToArray(), cancellationToken).ConfigureAwait(false);

        using AesGcm aes = new(key, TagSize);
        byte[] frame = new byte[FrameSize];
        byte[] lookahead = new byte[FrameSize];
        byte[] header = new byte[HeaderSize];
        long index = 0;

        // One frame is read ahead, because a frame cannot be sealed until it is known whether another follows — and
        // "this is the last one" is exactly what makes a truncated file detectable. An empty input writes one empty
        // final frame, which decrypts to nothing and is still a well-formed file.
        int filled = await ReadFrameAsync(plaintext, frame, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            int next = filled == frame.Length
                ? await ReadFrameAsync(plaintext, lookahead, cancellationToken).ConfigureAwait(false)
                : 0;
            bool isLast = next == 0;

            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] ciphertext = new byte[filled];
            byte[] tag = new byte[TagSize];
            aes.Encrypt(nonce, frame.AsSpan(0, filled), ciphertext, tag, AssociatedData(index, isLast));

            BinaryPrimitives.WriteInt32BigEndian(header, filled);
            header[LengthSize] = isLast ? (byte)1 : (byte)0;
            nonce.CopyTo(header.AsSpan(LengthSize + FlagSize));
            tag.CopyTo(header.AsSpan(LengthSize + FlagSize + NonceSize));
            await destination.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await destination.WriteAsync(ciphertext, cancellationToken).ConfigureAwait(false);

            if (isLast)
            {
                return;
            }

            // The read-ahead buffer becomes the frame to seal; they swap so nothing is copied.
            (frame, lookahead) = (lookahead, frame);
            filled = next;
            index++;
        }
    }

    public static async Task DecryptAsync(Stream payload, Stream destination, string keyBase64, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(destination);

        byte[] key = ParseKey(keyBase64);
        byte[] magic = new byte[Magic.Length];
        if (!await FillAsync(payload, magic, cancellationToken).ConfigureAwait(false) || !magic.AsSpan().SequenceEqual(Magic))
        {
            throw new InvalidDataException("Це не файл бекапу цієї системи (немає заголовка IBK1).");
        }

        using AesGcm aes = new(key, TagSize);
        byte[] header = new byte[HeaderSize];
        long index = 0;

        while (await FillAsync(payload, header, cancellationToken).ConfigureAwait(false))
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            if (length < 0 || length > FrameSize)
            {
                throw new InvalidDataException("Файл бекапу пошкоджено: неможлива довжина блоку.");
            }

            bool isLast = header[LengthSize] != 0;
            byte[] ciphertext = new byte[length];
            if (length > 0 && !await FillAsync(payload, ciphertext, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("Файл бекапу обірвано посеред блоку.");
            }

            byte[] plaintext = new byte[length];
            try
            {
                aes.Decrypt(
                    header.AsSpan(LengthSize + FlagSize, NonceSize),
                    ciphertext,
                    header.AsSpan(LengthSize + FlagSize + NonceSize, TagSize),
                    plaintext,
                    AssociatedData(index, isLast));
            }
            catch (AuthenticationTagMismatchException exception)
            {
                // Wrong key, damaged bytes, a reordered frame or a flipped end marker all land here, and the message
                // says so without telling anybody which — the difference is only useful to somebody guessing.
                throw new InvalidDataException(
                    "Ключ не підходить або файл пошкоджено — перевірка автентичності не пройшла.", exception);
            }

            await destination.WriteAsync(plaintext, cancellationToken).ConfigureAwait(false);
            if (isLast)
            {
                return;
            }

            index++;
        }

        // Every frame opened, and none of them said it was the end: the file was cut short after a whole frame.
        throw new InvalidDataException("Файл бекапу неповний — бракує завершального блоку.");
    }

    /// <summary>What each frame is sealed over besides its bytes: where it sits, and whether anything follows.</summary>
    private static byte[] AssociatedData(long index, bool isLast)
    {
        byte[] data = new byte[sizeof(long) + 1];
        BinaryPrimitives.WriteInt64BigEndian(data, index);
        data[^1] = isLast ? (byte)1 : (byte)0;
        return data;
    }

    private static async Task<int> ReadFrameAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await source.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }

    /// <summary><see langword="false"/> only at a clean end of stream; a partial read is a broken file.</summary>
    private static async Task<bool> FillAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        int filled = await ReadFrameAsync(source, buffer, cancellationToken).ConfigureAwait(false);
        return filled == buffer.Length
            ? true
            : filled == 0 ? false : throw new InvalidDataException("Файл бекапу обірвано.");
    }

    private static byte[] ParseKey(string? keyBase64) =>
        TryParseKey(keyBase64, out byte[]? key, out string? problem) ? key! : throw new InvalidDataException(problem!);

    private static bool TryParseKey(string? keyBase64, out byte[]? key, out string? problem)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(keyBase64))
        {
            problem = "Backup:Key не задано — це ключ шифрування бекапів (base64, 32 байти).";
            return false;
        }

        Span<byte> decoded = stackalloc byte[KeySize + 1];
        if (!Convert.TryFromBase64String(keyBase64.Trim(), decoded, out int written))
        {
            problem = "Backup:Key має бути base64.";
            return false;
        }

        if (written != KeySize)
        {
            problem = $"Backup:Key має бути {KeySize} байти (AES-256), а не {written}.";
            return false;
        }

        key = decoded[..written].ToArray();
        problem = null;
        return true;
    }
}

/// <summary>A word the runbook and the tests share: what the daily copy of a database is called on disk.</summary>
public static class BackupNames
{
    /// <summary>The directory under <c>Storage:DataDirectory</c> the copies live in.</summary>
    public const string Directory = "backups";

    private const string Prefix = "ibk-";

    private const string DumpExtension = ".dump";

    /// <summary>The plain dump of one day: <c>ibk-20260922.dump</c>.</summary>
    public static string Dump(DateOnly day) => Prefix + day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + DumpExtension;

    /// <summary>The same day, encrypted.</summary>
    public static string Encrypted(DateOnly day) => Dump(day) + BackupArchive.Extension;

    /// <summary>The day a file name carries, or <see langword="null"/> when it is not one of ours.</summary>
    public static DateOnly? DayOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        string name = Path.GetFileName(fileName);
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || name.Length < Prefix.Length + 8)
        {
            return null;
        }

        return DateOnly.TryParseExact(
            name.Substring(Prefix.Length, 8),
            "yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out DateOnly day)
            ? day
            : null;
    }
}
