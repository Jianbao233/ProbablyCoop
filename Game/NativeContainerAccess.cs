using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ProbablyCoop;

internal static class NativeContainerAccess
{
    internal static bool Ruin(GameItem item) => NativePlatform.IsAudited101Runtime &&
        item?.identifier is "ruined_machine_small" or "ruined_machine_medium" or "ruined_machine_large" &&
        item.IsTag("RUINED_MACHINE_V2_TAG");

    internal static bool NeedsParts(GameItem item) => Ruin(item) && GeneralHelper.IsItemOwned(item) &&
        !item.IsTag("RUINED_MACHINE_POPULATED_TAG");

    // Replicas have no factory callbacks. Rebuild the native visual layers
    // from already replicated tags. Never roll loot or reveal hidden panels here.
    internal static void RestoreRuin(GameItem item)
    {
        if (item.contentWindow?.childElement is not MachineryPanelRow row) return;
        const string atlas = "Items/items_broken_machine";
        GameGridInventory Grid(string role)
        {
            var content = row.GetPanel(role)?.content;
            return (content is MachineryIntake intake ? intake.content : content) as GameGridInventory;
        }
        var external = Grid("external");
        var inner = Grid("internal");
        var cache = Grid("cache");
        if (external == null || inner == null || cache == null) return;
        external.SetBackgroundSprite(atlas,"rm_component_background");
        inner.SetBackgroundSprite(atlas,item.IsTag("RUINED_MACHINE_REVEALED_TAG") ? "rm_component_background" : "rm_reinforced_panel");
        cache.SetBackgroundSprite(atlas,"rm_background");
        external.SetSolidSprite(atlas,"rm_reinforced_panel");
        inner.SetSolidSprite(atlas,"rm_reinforced_panel");
        external.ClearCellBackdrops(); inner.ClearCellBackdrops(); cache.ClearCellBackdrops();
        var text=item.GetTagReadonly("RUINED_BACKDROP_CELLS_STRING").GetString();
        if (!string.IsNullOrEmpty(text))
        {
            var sprite=RenderHandler.LoadFromAtlas(atlas,"rm_background");
            foreach(var cell in text.Split(';'))
            {
                var fields=cell.Split(':',',');
                if(fields.Length!=3 || !int.TryParse(fields[1],out int x) || !int.TryParse(fields[2],out int y)) continue;
                var grid=fields[0] switch { "rm_external_grid"=>external, "rm_internal_grid"=>inner, "rm_cache_grid"=>cache, _=>null };
                if(grid!=null && x>=0 && y>=0 && x<grid.inventoryShape.width && y<grid.inventoryShape.height)
                    grid.SetCellBackdrop(x,y,sprite);
            }
        }
        NativeReplicaGraph.Validate(row);
    }

    internal static bool IsHiddenStash(GameItem item) =>
        item?.identifier == HiddenStashHelper.IDENTIFIER && NativePlatform.IsAudited101Runtime && HiddenStashHelper.IsStash(item);

    internal static bool IsSealed(GameItem item) =>
        item != null && ((item.IsTag(LockHelper.LOCKED_CONTAINER_TAG) && item.GetTagReadonly(LockHelper.LOCK_STATUS).GetBool()) ||
            (IsHiddenStash(item) && !HiddenStashHelper.IsRepaired(item)));

    internal static bool BehindLock(GameInventory inventory)
    {
        if(inventory?.parent==null || inventory.parent is PixelWindow { parentItems.Count: 0 }) return false;
        return GraphUtils.FindParentType<GameItem>(inventory,IsSealed,passthrough:static _=>true)!=null;
    }

    internal static void HideContents(GameItem container)
    {
        var window=container.contentWindow;
        if(window.handler!=null && window.IsVisible()) window.Hide();
        foreach(var child in GraphUtils.FindAllChildrenType<GameItem>(window,passthrough:static _=>true))
        {
            Hide(child.contentWindow);
            Hide(child.examineWindow);
        }
    }

    private static void Hide(PixelWindow window)
    {
        if(window?.handler!=null && window.IsVisible()) window.Hide();
    }
}

[HarmonyPatch]
internal static class ReplicaLockedContainerWindow
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(PixelWindow),nameof(PixelWindow.Show),System.Type.EmptyTypes);
        yield return AccessTools.Method(typeof(PixelWindow),nameof(PixelWindow.Show),new[]{typeof(Vector2),typeof(Vector2),typeof(bool)});
    }

    private static bool Prefix(PixelWindow __instance,ref PixelWindow __result)
    {
        if(!NativeGuest.Active) return true;
        GameItem unlootedStash = null;
        foreach(var owner in __instance.parentItems)
        {
            bool isContent = ReferenceEquals(owner.contentWindow, __instance);
            if (NativeContainerAccess.BehindLock(owner.parentInventory) || isContent && NativeContainerAccess.IsSealed(owner))
            {
                __result = __instance;
                return false;
            }
            if (isContent && (NativeContainerAccess.NeedsParts(owner) ||
                NativeContainerAccess.IsHiddenStash(owner) && !owner.IsTag(HiddenStashHelper.LOOTED_TAG)))
                unlootedStash = owner;
        }
        if (unlootedStash != null) NativeWorld.Guest?.RequestItem(unlootedStash, "activate");
        return true;
    }
}
