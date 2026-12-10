namespace Enhance.Api.Domain;

/// <summary>
/// One attempt to get back into an account, and the two things that have to line up before the password changes.
///
/// The row is the link, and the link is a random value that exists only in the mail: what is stored here is the
/// SHA-256 of it, so a database that leaks does not hand anybody a working link. The same is true of the six digit
/// code, which is stored hashed beside it.
///
/// A row belongs to one person in one workspace, and it is read the way every tenant row is read, through the query
/// filter on <see cref="TenantId"/>. The reset routes are the one place that starts with no workspace at all, so they
/// find the row unfiltered, take the workspace from it, and only then read anything else.
///
/// The link is spent when the password actually changes (<see cref="UsedAt"/>), not when it is opened, so somebody who
/// clicks and closes the tab can come back inside the window. A newer request marks the older row
/// <see cref="SupersededAt"/>, which leaves one live link per person.
/// </summary>
public class PasswordResetToken : ITenantEntity
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>The SHA-256 of the value in the link, as upper-case hex. The value itself is never written down.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set when a password was changed with this row. One row, one change.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>Set when a later request replaced this one. Refused the same way a used row is.</summary>
    public DateTimeOffset? SupersededAt { get; set; }

    /// <summary>The language the request came from, so the mail reads in it. Falls back to the workspace default.</summary>
    public string? Language { get; set; }

    /// <summary>The SHA-256 of the six digit code, as upper-case hex. Null until a code is sent.</summary>
    public string? CodeHash { get; set; }

    public DateTimeOffset? CodeExpiresAt { get; set; }
    public DateTimeOffset? CodeSentAt { get; set; }

    /// <summary>How many codes this row has sent, so one link cannot be used to pump a phone full of messages.</summary>
    public int CodeSends { get; set; }

    /// <summary>How many wrong codes have been tried against the current one.</summary>
    public int CodeAttempts { get; set; }

    /// <summary>
    /// The number the code went to, kept on the row. A code is bound to the number it was sent to: changing the
    /// account's number afterwards cannot redirect a code that is already in the air.
    /// </summary>
    public string? Phone { get; set; }
}
