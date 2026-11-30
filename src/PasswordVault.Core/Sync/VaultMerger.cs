using PasswordVault.Core.Model;

namespace PasswordVault.Core.Sync;

/// <summary>
/// Merges two copies of a vault edited on different devices: per entry, the newest edit wins.
/// Deletions are tombstones, so a delete on one device beats an older edit on another.
/// </summary>
public static class VaultMerger
{
    public static VaultData Merge(VaultData local, VaultData remote)
    {
        var byId = new Dictionary<Guid, VaultEntry>();
        foreach (var e in remote.Entries) byId[e.Id] = e.Clone();
        foreach (var e in local.Entries)
        {
            if (!byId.TryGetValue(e.Id, out var other) || IsNewer(e, other))
                byId[e.Id] = e.Clone();
        }
        return new VaultData { Entries = byId.Values.OrderBy(e => e.CreatedUtc).ThenBy(e => e.Id).ToList() };
    }

    // Ties go to the tombstone, then to the local copy, so the result is deterministic.
    private static bool IsNewer(VaultEntry local, VaultEntry remote) =>
        local.ModifiedUtc > remote.ModifiedUtc ||
        (local.ModifiedUtc == remote.ModifiedUtc && (local.Deleted || !remote.Deleted));
}
