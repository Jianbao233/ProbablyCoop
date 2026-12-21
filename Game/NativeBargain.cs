using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeWorld
{
    private static readonly FieldInfo[] BargainFields = new[]{"baseTradeRepMultiplier","discountOffered","discountPercent",
        "markupOffered","markupPercent","markupApplied","blackmailOffered","blackmailApplied","buyingMarkupOffered",
        "buyingMarkupPercent","buyingDiscountOffered","buyingDiscountPercent","buyingDiscountApplied","threatenOffered","threatenApplied"}
        .Select(n=>AccessTools.Field(typeof(BargainUIManager),n)).ToArray();
    internal static JObject CaptureBargain()
    {
        var ui=BargainUIManager.Instance;
        // Same refresh the original CanOffer queries use; never perform a bargain here.
        AccessTools.Method(typeof(BargainUIManager),"Refresh").Invoke(ui,null);
        var data=new JObject(); foreach(var f in BargainFields) data[f.Name]=JToken.FromObject(f.GetValue(ui));
        var client=PlayerStore.Instance.currentClientInstance?.GetClientBlueprint();
        if(client!=null && StockPageHelper.GetPageCount(client)>1)
        {
            data["stockCount"]=StockPageHelper.GetPageCount(client);
            data["stockIndex"]=StockPageHelper.GetCurrentPage(client);
            data["stockHeld"]=StockPageHelper.HasHeldStock(client);
        }
        return data;
    }
    internal static void ApplyBargain(JObject data)
    {
        if(NativeGuest.Active && Guest!=null) Guest.ReadStockPages(data);
        var ui=BargainUIManager.Instance;
        AccessTools.Field(typeof(BargainUIManager),"trackedClient").SetValue(ui,PlayerStore.Instance.currentClientInstance?.GetClientBlueprint());
        foreach(var f in BargainFields) f.SetValue(ui,data[f.Name].ToObject(f.FieldType));
        if(ui.IsOpen) ui.RefreshUI();
    }
    private StoreClient stockClient;
    private int stockCount,stockIndex;
    private bool stockHeld;

    private void ReadStockPages(JObject data)
    {
        stockCount=(int?)data["stockCount"] ?? 0;
        stockIndex=(int?)data["stockIndex"] ?? 0;
        stockHeld=(bool?)data["stockHeld"] ?? false;
        stockClient=stockCount>1 && stockIndex>=0 && stockIndex<stockCount
            ? PlayerStore.Instance.currentClientInstance?.GetClientBlueprint() : null;
    }

    // Hidden pages stay in the authority's native inventories. Only the
    // currently displayed counter and page selector are mirrored.
    internal static bool PageInfo(StoreClient client,out int count,out int index,out bool held)
    {
        count=index=0; held=false;
        if(!NativeGuest.Active || Guest==null || client==null || !ReferenceEquals(client,Guest.stockClient)) return false;
        count=Guest.stockCount; index=Guest.stockIndex; held=Guest.stockHeld;
        return true;
    }
    internal void RequestStockPage(int offset)
    {
        if(Ready && stockClient!=null && offset is -1 or 1 && !NegociationUIManager.IsTradeLocked() &&
           ReferenceEquals(stockClient,PlayerStore.Instance.currentClientInstance?.GetClientBlueprint()))
            RequestBargain("StockPage",offset);
    }

    internal void RequestBargain(string action,int percent) => Submit(new JObject {
        ["kind"]="bargain",["action"]=action,["percent"]=percent,["token"]=tradeToken });
    private ushort ExecuteBargain(JObject command)
    {
        if(shop.Settling || NegociationUIManager.IsTradeLocked()) return (ushort)ShopResult.Busy;
        if((string)command["token"]!=TradeToken()) return (ushort)ShopResult.Stale;
        var store=PlayerStore.Instance; var client=store.currentClientInstance?.GetClientBlueprint();
        if((string)command["action"]=="StockPage")
        {
            if(client==null || client.isBusinessComplete || StockPageHelper.GetPageCount(client)<2 ||
                command["percent"]?.Type!=JTokenType.Integer || (long)command["percent"] is not (-1 or 1))
                return (ushort)ShopResult.Unavailable;
            if(PartnerHasHand || ItemMultiSelectHandler.current?.IsGroupDragging==true ||
                ItemMouseDragHandler.current?.IsDraggingItem==true || shop.HeldForInteraction!=null)
                return (ushort)ShopResult.Busy;
            var tablet=NegociationUIManager.Instance;
            if((int)command["percent"]<0) tablet.OnStockPagePrevClick();
            else tablet.OnStockPageNextClick();
            nextCapture=0;
            return (ushort)ShopResult.Applied;
        }
        if(client==null || client.isBusinessComplete || !store.isClientArrived || !client.isBargainAvailable ||
            !store.isBargainIntroduced || MapUIManager.Instance.IsOutside || StartingPerk.IsAwfulNegotiator()) return (ushort)ShopResult.Unavailable;
        int percent=(int)command["percent"]; string action=(string)command["action"];
        if(action=="Blackmail" || action=="ThreatenAug") { if(percent!=0) return (ushort)ShopResult.Unavailable; }
        else if(!new[]{10,25,50,75}.Contains(percent)) return (ushort)ShopResult.Unavailable;
        var ui=BargainUIManager.Instance;
        switch(action)
        {
            case "OfferDiscount": if(!ui.CanOfferDiscount()) return (ushort)ShopResult.Unavailable; ui.OfferDiscount(percent); break;
            case "OfferMarkup": if(!ui.CanOfferMarkup()) return (ushort)ShopResult.Unavailable; ui.OfferMarkup(percent); break;
            case "Blackmail": if(!ui.CanBlackmail()) return (ushort)ShopResult.Unavailable; ui.Blackmail(); break;
            case "OfferBuyingMarkup": if(!ui.CanOfferBuyingMarkup()) return (ushort)ShopResult.Unavailable; ui.OfferBuyingMarkup(percent); break;
            case "DemandBuyingDiscount": if(!ui.CanDemandBuyingDiscount()) return (ushort)ShopResult.Unavailable; ui.DemandBuyingDiscount(percent); break;
            case "ThreatenAug": if(!ui.CanThreatenAug()) return (ushort)ShopResult.Unavailable; ui.ThreatenAug(); break;
            default: return (ushort)ShopResult.Unavailable;
        }
        nextCapture=0; return (ushort)ShopResult.Applied;
    }
}

[HarmonyPatch(typeof(StockPageHelper),nameof(StockPageHelper.GetPageCount))]
internal static class ReplicaStockCount
{
    private static void Postfix(StoreClient __0,ref int __result)
    { if(NativeWorld.PageInfo(__0,out var count,out _,out _)) __result=count; }
}
[HarmonyPatch(typeof(StockPageHelper),nameof(StockPageHelper.GetCurrentPage))]
internal static class ReplicaStockIndex
{
    private static void Postfix(StoreClient __0,ref int __result)
    { if(NativeWorld.PageInfo(__0,out _,out var index,out _)) __result=index; }
}
[HarmonyPatch(typeof(StockPageHelper),nameof(StockPageHelper.HasHeldStock))]
internal static class ReplicaStockHeld
{
    private static void Postfix(StoreClient __0,ref bool __result)
    { if(NativeWorld.PageInfo(__0,out _,out _,out var held)) __result=held; }
}
[HarmonyPatch(typeof(NegociationUIManager),"CycleStockPage")]
internal static class ReplicaStockPage
{
    private static bool Prefix(int __0)
    {
        if(!NativeGuest.Active) return true;
        NativeWorld.Guest?.RequestStockPage(__0);
        return false;
    }
}

[HarmonyPatch]
internal static class NativeBargainRequests
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach(string n in new[]{"OfferDiscount","OfferMarkup","Blackmail","OfferBuyingMarkup","DemandBuyingDiscount","ThreatenAug"})
            yield return AccessTools.Method(typeof(BargainUIManager),n);
    }
    private static bool Prefix(MethodBase __originalMethod,object[] __args)
    {
        if(!NativeGuest.Active) return true;
        NativeWorld.Guest?.RequestBargain(__originalMethod.Name,__args.Length==0 ? 0 : (int)__args[0]); return false;
    }
}
