using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ProbablyCoop;

internal static class NativeContainerAccess
{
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
            if (isContent && NativeContainerAccess.IsHiddenStash(owner) && !owner.IsTag(HiddenStashHelper.LOOTED_TAG))
                unlootedStash = owner;
        }
        if (unlootedStash != null) NativeWorld.Guest?.RequestItem(unlootedStash, "activate");
        return true;
    }
}
