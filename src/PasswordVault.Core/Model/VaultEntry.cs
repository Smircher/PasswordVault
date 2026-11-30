namespace PasswordVault.Core.Model;

/// <summary>One stored secret. Deleted entries are kept as tombstones so deletions sync across devices.</summary>
public sealed class VaultEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Url { get; set; } = "";
    public string Category { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Deleted { get; set; }

    public VaultEntry Clone() => (VaultEntry)MemberwiseClone();

    /// <summary>Turns the entry into a tombstone: secret fields are wiped, the id remains.</summary>
    public void MarkDeleted()
    {
        Title = Username = Password = Url = Category = Notes = "";
        Deleted = true;
        ModifiedUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class VaultData
{
    public List<VaultEntry> Entries { get; set; } = new();

    public IEnumerable<VaultEntry> Live => Entries.Where(e => !e.Deleted);
}
