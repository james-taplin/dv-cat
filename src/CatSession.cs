using DV.Utils;
using UnityEngine;

namespace DVCat
{
    // A loaded-world flag is true during bootstrap when no WorldStreamingInit exists.
    // Observe the game's manager; this mod must never create it as a side effect of polling.
    public static class CatSession
    {
        public static bool TryGetSaveManager(out SaveGameManager manager)
        {
            manager = null;
            if (UnloadWatcher.isUnloading || !PlayerManager.PlayerTransform || !WorldStreamingInit.IsLoaded) return false;
            var existing = Object.FindObjectOfType<SaveGameManager>();
            if (!existing || existing.data == null) return false;
            manager = existing;
            return true;
        }
    }
}
