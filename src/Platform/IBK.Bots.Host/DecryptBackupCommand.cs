using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Backups;

namespace IBK.Bots.Host;

/// <summary>
/// <c>--decrypt-backup &lt;in.enc&gt; &lt;out.dump&gt;</c> (plan/21 §4/§5): turns an encrypted copy back into a
/// <c>pg_dump</c> file, with the same binary that wrote it.
/// <para>
/// This exists so that restoring needs nothing on the server but the image that is already there — no openssl
/// incantation copied from a wiki, no second tool to install on the worst day of the year. The key comes from the
/// environment (<c>Backup__Key</c>), never from an argument, because arguments are visible in <c>ps</c> and end up
/// in shell history.
/// </para>
/// <para>
/// It deliberately does not talk to the database. Restoring is <c>pg_restore</c>'s job and the runbook's, and a
/// command that decrypts and restores in one step is a command that overwrites a live database by typo.
/// </para>
/// </summary>
internal static class DecryptBackupCommand
{
    public const string Argument = "--decrypt-backup";

    /// <summary>Where the key is read from; the same name the container already has in its environment.</summary>
    public static readonly string KeyVariable = ConfigurationSections.ToEnvironmentVariable(BackupOptions.SectionName + ":Key");

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        int at = IndexOf(args);
        if (at < 0 || args.Count < at + 3)
        {
            await error.WriteLineAsync($"Використання: IBK.Bots.Host {Argument} <вхід.dump.enc> <вихід.dump>").ConfigureAwait(false);
            return 2;
        }

        string source = args[at + 1];
        string destination = args[at + 2];
        string? key = Environment.GetEnvironmentVariable(KeyVariable);
        if (!BackupArchive.IsKeyUsable(key))
        {
            await error.WriteLineAsync($"Не задано {KeyVariable} — ключ шифрування бекапів (base64, 32 байти).").ConfigureAwait(false);
            return 2;
        }

        if (!File.Exists(source))
        {
            await error.WriteLineAsync($"Файл не знайдено: {source}").ConfigureAwait(false);
            return 2;
        }

        try
        {
            await using (FileStream input = File.OpenRead(source))
            await using (FileStream result = File.Create(destination))
            {
                await BackupArchive.DecryptAsync(input, result, key!, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (InvalidDataException exception)
        {
            // A half-written output is worse than none: somebody would try to restore it.
            File.Delete(destination);
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 1;
        }

        long bytes = new FileInfo(destination).Length;
        await output.WriteLineAsync($"Розшифровано: {destination} ({bytes} байт).").ConfigureAwait(false);
        await output.WriteLineAsync("Відновлення: pg_restore --clean --if-exists -h db -U ibk_owner -d ibk_bots " + destination).ConfigureAwait(false);
        return 0;
    }

    private static int IndexOf(IReadOnlyList<string> args)
    {
        for (int at = 0; at < args.Count; at++)
        {
            if (string.Equals(args[at], Argument, StringComparison.OrdinalIgnoreCase))
            {
                return at;
            }
        }

        return -1;
    }
}
