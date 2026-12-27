using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// Every deployment migrates the live database, and nothing a migration takes away comes back (part 21, runbook §5.1).
/// So the migrations only ever add: a table, a column, an index, a constraint, a trigger. What drops or renames a table
/// or a column, changes a column's type, or deletes and rewrites rows fails here — before a push, not on the server —
/// and the second reason is as strong as the first: when a deployment is rolled back, the previous version runs against
/// the database the new one migrated, and it still reads the old names. A change that has to take something away is
/// done in two releases (add the new, move the reads, then — reviewed — retire the old), and its finding goes into
/// <see cref="Reviewed"/> with the reason, which is where the owner sees it.
/// Each migration is read as EF would run it: its <c>Up</c> operations, and in the hand-written SQL every statement
/// that runs now — a function's body is not run by the migration, a <c>DO</c> block's is. Dynamic SQL assembled from
/// strings inside a block is left to the review.
/// </summary>
public sealed class MigrationSafetyTests
{
    private const string Provider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    /// <summary>
    /// Findings that were reviewed and are safe, as the test prints them (<c>migration id: what it does</c>) → why. Empty:
    /// no migration so far has taken anything away. An entry whose finding disappears fails the next test, so the list
    /// never outlives the migrations it speaks for.
    /// </summary>
    private static readonly Dictionary<string, string> Reviewed = new(StringComparer.Ordinal);

    [Fact]
    public void NoMigrationDestroysRewritesOrRenamesWhatIsStored()
    {
        List<string> findings = [.. Findings().Where(static finding => !Reviewed.ContainsKey(finding))];

        Assert.True(
            findings.Count == 0,
            "These migrations take something away from the live database, and a deployment would run them on it:\n  "
            + string.Join("\n  ", findings)
            + "\nAdd instead (a new column, a new table) and retire the old in a later release; a finding that is safe after review "
            + "goes into MigrationSafetyTests.Reviewed with the reason.");
    }

    [Fact]
    public void EveryReviewedFindingStillExists()
    {
        HashSet<string> findings = [.. Findings()];

        Assert.All(Reviewed.Keys, reviewed => Assert.True(findings.Contains(reviewed), $"Reviewed lists a finding no migration has any more: {reviewed}"));
    }

    /// <summary>
    /// The guard reads what the Host ships: every context the product assemblies declare has its migrations in view, so
    /// a module added later is guarded the day it arrives — and the test cannot pass because it found nothing.
    /// </summary>
    [Fact]
    public void TheGuardSeesTheMigrationsOfEveryContext()
    {
        Type[] contexts = [.. ProductAssemblies()
            .SelectMany(static assembly => assembly.GetTypes())
            .Where(static type => type is { IsAbstract: false, IsInterface: false } && typeof(IMigratableContext).IsAssignableFrom(type))];
        ILookup<Type?, Type> migrations = Migrations().ToLookup(static migration => migration.GetCustomAttribute<DbContextAttribute>()?.ContextType);

        Assert.Contains(contexts, static context => context.Name == "CoreDbContext");
        Assert.True(contexts.Length >= 4, $"only {contexts.Length} migratable contexts found: {string.Join(", ", contexts.Select(static context => context.Name))}");
        Assert.All(contexts, context => Assert.NotEmpty(migrations[context]));
        Assert.Empty(migrations[null]);
    }

    // ---- the classifier, on operations of its own ----

    [Fact]
    public void WhatTakesAwayIsFound()
    {
        Assert.NotNull(Hazard(new DropTableOperation { Schema = "core", Name = "users" }));
        Assert.NotNull(Hazard(new DropColumnOperation { Schema = "core", Table = "users", Name = "phone" }));
        Assert.NotNull(Hazard(new DropSchemaOperation { Name = "materials" }));
        Assert.NotNull(Hazard(new DropSequenceOperation { Schema = "core", Name = "counter_seq" }));
        Assert.NotNull(Hazard(new RenameTableOperation { Schema = "core", Name = "users", NewName = "people" }));
        Assert.NotNull(Hazard(new RenameColumnOperation { Schema = "core", Table = "users", Name = "phone", NewName = "mobile" }));
        Assert.NotNull(Hazard(new DeleteDataOperation { Schema = "core", Table = "roles", KeyColumns = ["code"], KeyValues = new object[,] { { "x" } } }));
        Assert.NotNull(Hazard(new UpdateDataOperation
        {
            Schema = "core",
            Table = "roles",
            KeyColumns = ["code"],
            KeyValues = new object[,] { { "x" } },
            Columns = ["name"],
            Values = new object[,] { { "y" } },
        }));
        Assert.NotNull(Hazard(new AlterColumnOperation
        {
            Schema = "core",
            Table = "users",
            Name = "phone",
            ClrType = typeof(long),
            ColumnType = "bigint",
            OldColumn = new AddColumnOperation { Name = "phone", Table = "users", ClrType = typeof(string), ColumnType = "text" },
        }));
    }

    [Fact]
    public void WhatOnlyAddsIsNotFound()
    {
        Assert.Null(Hazard(new AddColumnOperation { Schema = "core", Table = "users", Name = "nickname", ClrType = typeof(string), IsNullable = true }));
        Assert.Null(Hazard(new CreateTableOperation { Schema = "core", Name = "notes" }));
        Assert.Null(Hazard(new CreateIndexOperation { Schema = "core", Table = "users", Name = "ix_users_phone", Columns = ["phone"] }));
        Assert.Null(Hazard(new DropIndexOperation { Schema = "core", Table = "users", Name = "ix_users_phone" }));
        Assert.Null(Hazard(new DropForeignKeyOperation { Schema = "core", Table = "users", Name = "fk_users_roles" }));
        Assert.Null(Hazard(new EnsureSchemaOperation { Name = "materials" }));

        // A column that only becomes optional, or gets a default, keeps what it holds.
        Assert.Null(Hazard(new AlterColumnOperation
        {
            Schema = "core",
            Table = "users",
            Name = "phone",
            ClrType = typeof(string),
            ColumnType = "text",
            IsNullable = true,
            OldColumn = new AddColumnOperation { Name = "phone", Table = "users", ClrType = typeof(string), ColumnType = "text", IsNullable = false },
        }));
    }

    [Theory]
    [InlineData("DROP TABLE core.users;")]
    [InlineData("drop schema materials cascade")]
    [InlineData("DROP SEQUENCE IF EXISTS core.counter_seq;")]
    [InlineData("TRUNCATE core.tg_updates;")]
    [InlineData("DELETE FROM core.users WHERE id > 10;")]
    [InlineData("UPDATE core.users SET phone = NULL;")]
    [InlineData("UPDATE ONLY core.users u SET phone = NULL WHERE u.id = 1;")]
    [InlineData("ALTER TABLE core.users DROP COLUMN phone;")]
    [InlineData("ALTER TABLE core.users DROP IF EXISTS phone;")]
    [InlineData("ALTER TABLE core.users ADD COLUMN nickname text, DROP phone;")]
    [InlineData("ALTER TABLE core.users RENAME COLUMN phone TO mobile;")]
    [InlineData("ALTER TABLE core.users RENAME phone TO mobile;")]
    [InlineData("ALTER TABLE core.users RENAME TO people;")]
    [InlineData("ALTER TABLE core.users ALTER COLUMN phone TYPE bigint USING phone::bigint;")]
    [InlineData("ALTER TABLE core.users ALTER phone SET DATA TYPE varchar(10);")]
    [InlineData("ALTER TABLE core.users SET SCHEMA archive;")]
    [InlineData("ALTER SCHEMA materials RENAME TO stock;")]
    [InlineData("DROP TYPE core.kind CASCADE;")]
    [InlineData("INSERT INTO core.settings (key, value) VALUES ('a', '1') ON CONFLICT (key) DO UPDATE SET value = excluded.value;")]
    [InlineData("SELECT 1; DELETE FROM core.drafts;")]
    [InlineData("DO $do$ BEGIN DELETE FROM core.drafts; END $do$;")]
    [InlineData("DO $do$ BEGIN IF true THEN TRUNCATE core.drafts; END IF; END $do$;")]
    [InlineData("DO LANGUAGE plpgsql $$ BEGIN IF true THEN UPDATE core.users SET phone = NULL; END IF; END $$;")]
    [InlineData("DO $do$ BEGIN EXECUTE $q$DROP TABLE core.users$q$; END $do$;")]
    public void SqlThatTakesAwayIsFound(string sql) => Assert.NotNull(Hazard(new SqlOperation { Sql = sql }));

    [Theory]
    [InlineData("CREATE TABLE core.notes (id bigint PRIMARY KEY);")]
    [InlineData("ALTER TABLE core.users ADD CONSTRAINT ck_users_phone CHECK (phone <> '');")]
    [InlineData("ALTER TABLE core.users DROP CONSTRAINT IF EXISTS ck_users_phone;")]
    [InlineData("ALTER TABLE core.users ALTER COLUMN phone DROP NOT NULL, ALTER COLUMN phone SET DEFAULT '';")]
    [InlineData("ALTER TABLE core.users ALTER COLUMN phone DROP DEFAULT;")]
    [InlineData("ALTER TABLE core.users RENAME CONSTRAINT ck_a TO ck_b;")]
    [InlineData("DROP INDEX IF EXISTS core.ix_users_phone;")]
    [InlineData("DROP TRIGGER IF EXISTS trg_users_forbid_delete ON core.users;")]
    [InlineData("DROP FUNCTION IF EXISTS core.fn_report(bigint);")]
    [InlineData("CREATE OR REPLACE TRIGGER trg_users_forbid_delete BEFORE DELETE ON core.users FOR EACH ROW EXECUTE FUNCTION core.fn_forbid_delete();")]
    [InlineData("ALTER TABLE core.users ADD CONSTRAINT fk_users_roles FOREIGN KEY (role_id) REFERENCES core.roles (id) ON DELETE RESTRICT ON UPDATE CASCADE;")]
    [InlineData("INSERT INTO core.settings (key, value) VALUES ('a', '1') ON CONFLICT DO NOTHING;")]
    [InlineData("CREATE OR REPLACE TRIGGER trg_users_notify AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON core.users FOR EACH STATEMENT EXECUTE FUNCTION core.fn_notify();")]
    [InlineData("GRANT SELECT, TRUNCATE ON core.tg_updates TO ibk_owner;")]
    [InlineData("GRANT SELECT ON ALL TABLES IN SCHEMA core TO ibk_reports_ro; REVOKE DELETE ON core.users FROM ibk_runtime;")]
    [InlineData("COMMENT ON TABLE core.users IS 'we never DELETE FROM this table, nor DROP TABLE it';")]
    [InlineData("-- DROP TABLE core.users;\nSELECT 1; /* TRUNCATE core.users; */")]
    [InlineData("SELECT E'it\\'s; DROP TABLE core.users';")]
    [InlineData("CREATE OR REPLACE FUNCTION core.fn_purge() RETURNS void LANGUAGE plpgsql AS $body$ BEGIN DELETE FROM core.tg_updates; END $body$;")]
    [InlineData("CREATE OR REPLACE FUNCTION core.fn_touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.updated_at := now(); RETURN NEW; END $$;")]
    [InlineData("SELECT * FROM core.users FOR UPDATE;")]
    public void SqlThatOnlyAddsIsNotFound(string sql) => Assert.Null(Hazard(new SqlOperation { Sql = sql }));

    // ---- reading the migrations ----

    /// <summary>The product's assemblies beside this test: the Host references every module, so every migration is here.</summary>
    private static IEnumerable<Assembly> ProductAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "IBK.Bots.*.dll")
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .Where(static name => !name.EndsWith(".Tests", StringComparison.Ordinal) && name != "IBK.Bots.Testing")
            .Order(StringComparer.Ordinal)
            .Select(static name => Assembly.Load(new AssemblyName(name)));

    private static IEnumerable<Type> Migrations() =>
        ProductAssemblies()
            .SelectMany(static assembly => assembly.GetTypes())
            .Where(static type => !type.IsAbstract && type.IsSubclassOf(typeof(Migration)) && type.GetCustomAttribute<MigrationAttribute>() is not null)
            .OrderBy(static type => type.GetCustomAttribute<MigrationAttribute>()!.Id, StringComparer.Ordinal);

    /// <summary>Every hazard of every migration, as <c>migration id: what it does</c>.</summary>
    private static IEnumerable<string> Findings()
    {
        foreach (Type type in Migrations())
        {
            Migration migration = (Migration)Activator.CreateInstance(type)!;
            migration.ActiveProvider = Provider;
            string id = type.GetCustomAttribute<MigrationAttribute>()!.Id;
            foreach (MigrationOperation operation in migration.UpOperations)
            {
                if (Hazard(operation) is { } hazard)
                {
                    yield return $"{id}: {hazard}";
                }
            }
        }
    }

    // ---- the classifier ----

    /// <summary>What <paramref name="operation"/> takes away from the stored data or from the version before it; null when nothing.</summary>
    private static string? Hazard(MigrationOperation operation) => operation switch
    {
        DropTableOperation drop => $"drops the table {Name(drop.Schema, drop.Name)}",
        DropColumnOperation drop => $"drops the column {Name(drop.Schema, drop.Table)}.{drop.Name}",
        DropSchemaOperation drop => $"drops the schema {drop.Name}",
        DropSequenceOperation drop => $"drops the sequence {Name(drop.Schema, drop.Name)}",
        RenameTableOperation rename => $"renames the table {Name(rename.Schema, rename.Name)}",
        RenameColumnOperation rename => $"renames the column {Name(rename.Schema, rename.Table)}.{rename.Name}",
        RenameSequenceOperation rename => $"renames the sequence {Name(rename.Schema, rename.Name)}",
        DeleteDataOperation delete => $"deletes rows of {Name(delete.Schema, delete.Table)}",
        UpdateDataOperation update => $"rewrites rows of {Name(update.Schema, update.Table)}",
        AlterColumnOperation alter when alter.ClrType != alter.OldColumn.ClrType
            || !string.Equals(alter.ColumnType, alter.OldColumn.ColumnType, StringComparison.OrdinalIgnoreCase)
            => $"changes the type of the column {Name(alter.Schema, alter.Table)}.{alter.Name}",
        SqlOperation sql => SqlHazard(sql.Sql),
        _ => null,
    };

    private static string Name(string? schema, string name) => schema is null ? name : schema + "." + name;

    /// <summary>The first statement of <paramref name="sql"/> that takes something away, described; null when none does.</summary>
    private static string? SqlHazard(string sql)
    {
        foreach (string statement in Executed(sql).Split(';'))
        {
            string text = Regex.Replace(statement, @"\s+", " ").Trim();
            if (text.Length == 0)
            {
                continue;
            }

            foreach ((Regex pattern, string what) in StatementHazards)
            {
                if (pattern.IsMatch(text))
                {
                    return $"{what}: {Shorten(text)}";
                }
            }

            if (AlterTableHazard(text) is { } alter)
            {
                return $"{alter}: {Shorten(text)}";
            }
        }

        return null;
    }

    private static readonly (Regex Pattern, string What)[] StatementHazards =
    [
        (Words(@"DROP (TABLE|SCHEMA|SEQUENCE|MATERIALIZED VIEW|DATABASE|OWNED)\b"), "drops what holds data"),
        (Words(@"DROP\b.*\bCASCADE\b"), "drops with CASCADE, which takes whatever depends on it — columns included"),
        // As a statement only: a trigger fires AFTER ... OR TRUNCATE, and a role may be granted TRUNCATE.
        (Words(@"(?<=(^|\b(BEGIN|THEN|ELSE|LOOP|EXECUTE) ))TRUNCATE\b"), "empties a table"),
        (Words(@"DELETE FROM\b"), "deletes rows"),
        (Words(@"UPDATE (ONLY )?[\w.""]+( (AS )?\w+)? SET\b"), "rewrites rows"),
        (Words(@"DO UPDATE SET\b"), "rewrites rows that exist (an upsert)"),
        (Words(@"ALTER (SCHEMA|SEQUENCE) [\w.""]+ RENAME\b"), "renames what the version before still reads"),
    ];

    /// <summary>A pattern that matches whole words anywhere in a statement, in any case.</summary>
    private static Regex Words(string pattern) => new(@"\b" + pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The actions of an <c>ALTER TABLE</c>, one by one: dropping or renaming a column or the table, a new type, a new schema.</summary>
    private static string? AlterTableHazard(string statement)
    {
        Match alter = Regex.Match(statement, @"\bALTER TABLE (IF EXISTS )?(ONLY )?[\w.""]+ (?<actions>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!alter.Success)
        {
            return null;
        }

        foreach (string action in TopLevel(alter.Groups["actions"].Value))
        {
            string upper = action.Trim().ToUpperInvariant();
            if (upper.StartsWith("DROP ", StringComparison.Ordinal) && !upper.StartsWith("DROP CONSTRAINT ", StringComparison.Ordinal))
            {
                return "drops a column";
            }

            if (upper.StartsWith("RENAME ", StringComparison.Ordinal) && !upper.StartsWith("RENAME CONSTRAINT ", StringComparison.Ordinal))
            {
                return "renames what the version before still reads";
            }

            if (Regex.IsMatch(upper, @"^ALTER (COLUMN )?[\w""]+ (SET DATA )?TYPE\b", RegexOptions.CultureInvariant))
            {
                return "changes a column's type";
            }

            if (upper.StartsWith("SET SCHEMA ", StringComparison.Ordinal))
            {
                return "moves a table out of its schema";
            }
        }

        return null;
    }

    /// <summary>The comma-separated parts of <paramref name="actions"/> that are not inside parentheses.</summary>
    private static IEnumerable<string> TopLevel(string actions)
    {
        int depth = 0;
        int start = 0;
        for (int index = 0; index < actions.Length; index++)
        {
            switch (actions[index])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return actions[start..index];
                    start = index + 1;
                    break;
            }
        }

        yield return actions[start..];
    }

    /// <summary>
    /// What of <paramref name="sql"/> runs when the migration does: comments and quoted strings out, a function's
    /// dollar-quoted body out (it runs later, when called), a <c>DO</c> block's body and an <c>EXECUTE</c> of a
    /// dollar-quoted string in, read the same way.
    /// </summary>
    private static string Executed(string sql)
    {
        StringBuilder kept = new(sql.Length);
        int index = 0;
        while (index < sql.Length)
        {
            char current = sql[index];
            char next = index + 1 < sql.Length ? sql[index + 1] : '\0';
            if (current == '-' && next == '-')
            {
                int end = sql.IndexOf('\n', index);
                index = end < 0 ? sql.Length : end;
            }
            else if (current == '/' && next == '*')
            {
                int end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = end < 0 ? sql.Length : end + 2;
                kept.Append(' ');
            }
            else if (current == '\'')
            {
                bool backslashes = index > 0 && (sql[index - 1] is 'E' or 'e') && (index < 2 || !char.IsLetterOrDigit(sql[index - 2]));
                index = AfterQuoted(sql, index, backslashes);
                kept.Append("''");
            }
            else if (current == '$' && Regex.Match(sql[index..], @"^\$([A-Za-z_][A-Za-z_0-9]*)?\$") is { Success: true } tag)
            {
                int bodyStart = index + tag.Length;
                int end = sql.IndexOf(tag.Value, bodyStart, StringComparison.Ordinal);
                string body = sql[bodyStart..(end < 0 ? sql.Length : end)];
                index = end < 0 ? sql.Length : end + tag.Length;
                kept.Append(RunsNow(kept) ? " " + Executed(body) + " ;" : " $$ ");
            }
            else
            {
                kept.Append(current);
                index++;
            }
        }

        return kept.ToString();
    }

    /// <summary>Whether the dollar-quoted string about to be read is run now: the body of a <c>DO</c>, or what an <c>EXECUTE</c> runs.</summary>
    private static bool RunsNow(StringBuilder kept)
    {
        string before = kept.ToString();
        string statement = before[(before.LastIndexOf(';') + 1)..].TrimStart();
        bool doBlock = Regex.IsMatch(statement, @"^DO\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            && !statement.Contains("$$", StringComparison.Ordinal);
        return doBlock || Regex.IsMatch(before, @"\bEXECUTE\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>The index after the single-quoted string that starts at <paramref name="start"/>; <c>''</c> is a quote inside it.</summary>
    private static int AfterQuoted(string sql, int start, bool backslashes)
    {
        int index = start + 1;
        while (index < sql.Length)
        {
            if (backslashes && sql[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (sql[index] == '\'')
            {
                if (index + 1 < sql.Length && sql[index + 1] == '\'')
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            index++;
        }

        return sql.Length;
    }

    private static string Shorten(string statement) => statement.Length <= 120 ? statement : statement[..117] + "...";
}
