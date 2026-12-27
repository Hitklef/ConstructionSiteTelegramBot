namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.modules</c> (DB_SCHEMA §1.1): one row per module of the solution, seeded from <see cref="Abstractions.ModuleCodes"/>
/// on every start. <see cref="IsEnabled"/> is left to the admin (part 18) once the row exists; rows are never deleted.
/// Named <c>RegisteredModule</c> rather than <c>Module</c>, which is a reserved word in other .NET languages (CA1716).
/// </summary>
public sealed class RegisteredModule
{
    /// <summary>Module code (<c>core</c>, <c>expenses</c>, …); primary key.</summary>
    public required string Code { get; set; }

    /// <summary>Resource key of the display name (<c>module.&lt;code&gt;.name</c>).</summary>
    public required string NameKey { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>Hidden pseudo-modules (<c>core</c>) never appear in menus.</summary>
    public bool IsHidden { get; set; }

    /// <summary>Set by the database (<c>now()</c>) when the row is inserted.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
