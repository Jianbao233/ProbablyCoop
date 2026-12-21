using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace ProbablyCoop;

internal sealed partial class NativeWorld
{
    private List<(uint Id,int Mask)> lastClientRows;

    private JObject CaptureClientItemQueries(StoreClient client, NativeDeferredFields fields)
    {
        using var timing=NativePerformance.Measure("host.client_item_queries");
        var preference=client.willAcceptItem;
        bool foldQueries=preference==null && NativeClientItemQueries.CanFoldQueries();
        var rows=new NativeDeferredFields.ClientRows(lastClientRows);
        foreach(var pair in model.Objects)
        {
            if(pair.Value is not GameItem item) continue;
            rows.Add(pair.Key,ClientItemMask(client,item,preference,foldQueries));
        }
        lastClientRows=rows.Finish();
        return fields.StageClientQueries(preference!=null,lastClientRows);
    }

    // Rev5 only consults ignoreContents for a content window. Preserve the
    // original invocation order for custom buyers and patched queries.
    internal static int ClientItemMask(StoreClient client,GameItem item,Func<GameItem,bool> preference,bool foldQueries)
    {
        if(foldQueries && preference==null)
        {
            bool refuses=client.IsClientRefusingItem(item,false);
            bool buys=!refuses && NativeClientItemQueries.BuyAfterRefusalCheck(client,item);
            // Ignoring contents can remove a rejection but cannot add one.
            // If the whole item passed, both purchase modes use the same rules.
            int mask=(buys ? 3 : 0) | (refuses ? 12 : 0);
            bool leaf=item.contentWindow==null;
            if(!leaf && refuses && !client.IsClientRefusingItem(item,true))
                mask=4 | (client.IsClientBuyingThisItem(item,true) ? 2 : 0);
            bool exposes=client.CanClientExposeAnyFeature(item);
            // A feature or ammo check may invoke a mod-provided delegate twice.
            bool deep=leaf && item.itemFeatures.Count==0 && !AmmoBoxHelper.IsAmmoBox(item)
                ? exposes : client.CanClientExposeAnyFeatureDeep(item);
            return mask | (exposes ? 32 : 0) | (deep ? 64 : 0);
        }
        return (client.IsClientBuyingThisItem(item,false) ? 1 : 0) |
            (client.IsClientBuyingThisItem(item,true) ? 2 : 0) |
            (client.IsClientRefusingItem(item,false) ? 4 : 0) |
            (client.IsClientRefusingItem(item,true) ? 8 : 0) |
            (preference?.Invoke(item)==true ? 16 : 0) |
            (client.CanClientExposeAnyFeature(item) ? 32 : 0) |
            (client.CanClientExposeAnyFeatureDeep(item) ? 64 : 0);
    }
    private void BindClientItemQueries(StoreClient client,JObject data)
    {
        if(data?["items"] is not JArray rows || rows.Count>model.Objects.Count || data["preference"]?.Type!=JTokenType.Boolean)
            throw new InvalidDataException("Invalid native customer query projection");
        var values=new Dictionary<GameItem,byte>();
        foreach(var token in rows)
        {
            if(token is not JArray row || row.Count!=2 || row[0].Type!=JTokenType.Integer || row[1].Type!=JTokenType.Integer ||
                !uint.TryParse(row[0].ToString(),out uint id) || !model.Objects.TryGetValue(id,out var obj) || obj is not GameItem item ||
                !byte.TryParse(row[1].ToString(),out byte mask) || mask>127 || values.ContainsKey(item))
                throw new InvalidDataException("Invalid native customer item query");
            values.Add(item,mask);
        }
        NativeClientItemQueries.Bind(client,values,(bool)data["preference"]);
    }
}

// Pure query results owned by the same complete snapshot as the customer/items.
// No factory or business callback is copied/executed on the guest. Missing local
// items fail closed until their authoritative projection has arrived.
internal static class NativeClientItemQueries
{
    // On unmodified Rev5 the first call in Buying is Refusing with the same
    // arguments. Consume that result once. No later sale, child or actor can
    // see it, even if native code throws or another callback re-enters.
    [ThreadStatic] private static StoreClient checkedClient;
    [ThreadStatic] private static GameItem checkedItem;
    internal static bool BuyAfterRefusalCheck(StoreClient client,GameItem item)
    {
        checkedClient=client; checkedItem=item;
        try { return client.IsClientBuyingThisItem(item,false); }
        finally { checkedClient=null; checkedItem=null; }
    }

    private static class NativeBuyContract
    {
        internal static readonly System.Reflection.MethodInfo[] Queries={
            AccessTools.Method(typeof(StoreClient),nameof(StoreClient.IsClientBuyingThisItem),new[]{typeof(GameItem),typeof(bool)}),
            AccessTools.Method(typeof(StoreClient),nameof(StoreClient.IsClientRefusingItem),new[]{typeof(GameItem),typeof(bool)}),
            AccessTools.Method(typeof(StoreClient),nameof(StoreClient.CanClientExposeAnyFeature)),
            AccessTools.Method(typeof(StoreClient),nameof(StoreClient.CanClientExposeAnyFeatureDeep)),
            AccessTools.Method(typeof(StoreClient),nameof(StoreClient.GetInspectableChildren)),
            AccessTools.Method(typeof(GameItem),nameof(GameItem.IsTag),new[]{typeof(string)}),
            AccessTools.Method(typeof(GameItem),nameof(GameItem.GetGameItemType))
        };
    }

    internal static bool CanFoldQueries()
    {
        if(NativePlatform.IsAndroid || !NativePlatform.IsPublicRev5) return false;
        // Check once per capture, not once per item. Late Harmony installs
        // must get the full call set even for an already present customer.
        foreach(var method in NativeBuyContract.Queries)
        {
            if(method==null) return false;
            var info=Harmony.GetPatchInfo(method);
            if(info==null) continue;
            foreach(var owner in info.Owners)
                if(owner!="mod.probably_coop") return false;
        }
        return true;
    }

    private static readonly ConditionalWeakTable<StoreClient,Dictionary<GameItem,byte>> views=new ConditionalWeakTable<StoreClient,Dictionary<GameItem,byte>>();
    internal static void Bind(StoreClient client,Dictionary<GameItem,byte> values,bool preference)
    {
        views.Remove(client); views.Add(client,values);
        client.willAcceptItem=null;
        if(preference) client.willAcceptItem=item=>item!=null && values.TryGetValue(item,out byte mask) && (mask&16)!=0;
    }
    internal static bool Read(StoreClient client,GameItem item,out byte mask)
    {
        mask=12;
        if(client==null || !views.TryGetValue(client,out var values)) return false;
        if(item!=null && values.TryGetValue(item,out byte found)) mask=found;
        return true;
    }
    [HarmonyPatch(typeof(StoreClient),nameof(StoreClient.IsClientBuyingThisItem),typeof(GameItem),typeof(bool))]
    private static class Buying
    {
        private static bool Prefix(StoreClient __instance,GameItem __0,bool __1,ref bool __result)
        { if(!Read(__instance,__0,out byte mask)) return true; __result=(mask&(__1 ? 2 : 1))!=0; return false; }
    }
    [HarmonyPatch(typeof(StoreClient),nameof(StoreClient.IsClientRefusingItem),typeof(GameItem),typeof(bool))]
    private static class Refusing
    {
        private static bool Prefix(StoreClient __instance,GameItem __0,bool __1,ref bool __result)
        {
            if(checkedClient!=null && !__1 && ReferenceEquals(checkedClient,__instance) && ReferenceEquals(checkedItem,__0))
            {
                checkedClient=null; checkedItem=null; __result=false; return false;
            }
            if(!Read(__instance,__0,out byte mask)) return true;
            __result=(mask&(__1 ? 8 : 4))!=0; return false;
        }
    }
    [HarmonyPatch(typeof(StoreClient),nameof(StoreClient.CanClientExposeAnyFeature))]
    private static class Exposing
    {
        private static bool Prefix(StoreClient __instance,GameItem __0,ref bool __result)
        { if(!Read(__instance,__0,out byte mask)) return true; __result=(mask&32)!=0; return false; }
    }
    [HarmonyPatch(typeof(StoreClient),nameof(StoreClient.CanClientExposeAnyFeatureDeep))]
    private static class ExposingDeep
    {
        private static bool Prefix(StoreClient __instance,GameItem __0,ref bool __result)
        { if(!Read(__instance,__0,out byte mask)) return true; __result=(mask&64)!=0; return false; }
    }
}
