using Plutus.Capture;

namespace Plutus.Storage;

/// <summary>
/// This character's starred items (favorites-{cid}.json — per character, like every other Plutus file: 4 clients
/// share the folder). One list for the whole plugin: the Market Board section's star and Favorites node, and the
/// Item Search section's Favorites switch.
/// </summary>
internal sealed class FavoritesStore(string configDir)
{
    private CharacterFavorites _favorites = new();
    private ulong _for;

    /// <summary>Goes up whenever the list changes, so a cached search knows to run again.</summary>
    public int Version { get; private set; }

    /// <summary>False until a character is logged in: nothing to star against.</summary>
    public bool Available => _for != 0;

    /// <summary>In the order they were starred.</summary>
    public IReadOnlyList<uint> ItemIds => _favorites.ItemIds;

    public bool Contains(uint itemId) => _favorites.ItemIds.Contains(itemId);

    private string PathFor(ulong cid) => Path.Combine(configDir, $"favorites-{cid}.json");

    /// <summary>Call before reading: loads the logged-in character's list when the character changed.</summary>
    public void Refresh()
    {
        var cid = GameContext.ContentId;
        if (cid == _for)
            return;
        _for = cid;
        _favorites = cid == 0 ? new CharacterFavorites() : JsonStore.Load<CharacterFavorites>(PathFor(cid));
        Version++;
    }

    public void Toggle(uint itemId)
    {
        if (_for == 0)
            return;
        if (!_favorites.ItemIds.Remove(itemId))
            _favorites.ItemIds.Add(itemId);
        JsonStore.Save(PathFor(_for), _favorites);
        Version++;
    }
}
