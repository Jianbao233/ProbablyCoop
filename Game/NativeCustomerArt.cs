using System;
using UnityEngine;

namespace ProbablyCoop;

internal static class NativeCustomerArt
{
    // Both the stock catalog and enabled content packs expose named sprites.
    // Sample after the native arrival callback, when local portrait mods have run.
    internal static string Capture()
    {
        var fallback = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint()?.spriteName ?? "";
        var shown = StoreClientMono.Instance?.image?.sprite;
        var stock = SpriteDict.Instance.spriteDictionary;
        if (shown == null || stock.TryGetValue(fallback, out var original) && original == shown) return fallback;
        foreach (var row in stock)
            if (row.Value == shown) return row.Key;
        foreach (var mod in ModLoader.Mods)
        {
            if (!mod.IsEnabled || mod.Sprites == null) continue;
            foreach (var row in mod.Sprites)
                if (row.Value == shown && row.Key.Length is > 0 and <= 160 &&
                    !stock.ContainsKey(row.Key) && Registered(row.Key) == shown) return row.Key;
        }
        return fallback;
    }

    private static Sprite Registered(string key)
    {
        Sprite found = null;
        foreach (var mod in ModLoader.Mods)
        {
            if (!mod.IsEnabled || mod.Sprites == null || !mod.Sprites.TryGetValue(key, out var value) || value == null) continue;
            if (found != null && found != value) return null;
            found = value;
        }
        return found;
    }

    internal static Sprite Resolve(string key)
    {
        var dict = SpriteDict.Instance;
        if (string.IsNullOrEmpty(key)) key = "default";
        if (dict.spriteDictionary.ContainsKey(key)) return dict.ShowClientSprite(key);
        var addon = Registered(key);
        if (addon != null) return addon;
        // Allow native lookup hooks to supply unregistered art. If the game
        // substituted a random stock sprite, prefer the visitor's native one.
        var fromLookup = dict.ShowClientSprite(key);
        var fallback = PlayerStore.Instance.currentClientInstance?.GetClientBlueprint()?.spriteName;
        if (!string.IsNullOrEmpty(fallback) && !string.Equals(fallback, key, StringComparison.Ordinal) &&
            dict.spriteDictionary.TryGetValue(fallback, out var original) && dict.spriteDictionary.ContainsValue(fromLookup))
            return original;
        return fromLookup;
    }
}
