using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;

internal static class Beta101TradeProof
{
    internal static void Run(Type world)
    {
        var capture = world.GetMethod("CaptureTradeItemProof", BindingFlags.NonPublic | BindingFlags.Static)!;
        var tradeToken = world.GetMethod("TradeToken", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var item = (GameItem)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
        item.identifier = "qa-counter-goods";
        item.unitCount = 1;
        item.modifiedState = new TagSystem();
        item.modifiedState.EnableTag("IS_OWNED_TAG");
        item.itemFeatures = new List<ItemFeature>();
        item.itemTypes = new List<string>();
        var buyer = new StoreClient();
        buyer.clientBuyingTagList.Add("ALL_TYPE");
        JObject Capture() => (JObject)capture.Invoke(null, new object[] { 1u, item, 60L, buyer })!;

        var query = world.GetMethod("ClientItemMask", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<StoreClient,GameItem,Func<GameItem,bool>,bool,int>>();
        int Mask(bool fast) => query(buyer, item, buyer.willAcceptItem, fast);
        Require(Mask(true)==3 && Mask(false)==3,"ordinary accepted item");
        buyer.clientBlackIdList.Add(item.identifier);
        Require(Mask(true)==12 && Mask(false)==12,"same item newly blacklisted");
        buyer.clientBlackIdList.Clear();
        buyer.clientBuyingTagList.Clear();
        Require(Mask(true)==0 && Mask(false)==0,"uninterested is not a refusal");
        bool wants=false;
        int calls=0;
        buyer.willAcceptItem=_=>{ calls++; return wants; };
        Require(Mask(true)==0 && calls==3,"custom predicate lost calls");
        wants=true;
        Require(Mask(true)==19 && calls==6,"stateful preference became stale");
        buyer.willAcceptItem=null;
        buyer.clientBuyingTagList.Add("ALL_TYPE");
        Console.WriteLine("PASS 101 customer acceptance, rejection, changed lists and stateful custom preference");

        var inside=(GameItemElement)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
        inside.identifier="qa-inside"; inside.modifiedState=new TagSystem();
        inside.itemTypes=new List<string>(); inside.itemFeatures=new List<ItemFeature>();
        var window=(PixelWindow)RuntimeHelpers.GetUninitializedObject(typeof(PixelWindow));
        typeof(PixelWindow).GetProperty("childElement")!.SetValue(window,inside);
        typeof(GameItem).GetProperty("contentWindow")!.SetValue(item,window);
        buyer.clientBlackIdList.Add(inside.identifier);
        Require(Mask(true)==6 && Mask(false)==6,"container contents refused but empty container accepted");
        buyer.clientBlackIdList.Clear();
        Require(Mask(true)==3 && Mask(false)==3,"recheck contents after changing the customer");
        typeof(GameItem).GetProperty("contentWindow")!.SetValue(item,null);
        Console.WriteLine("PASS 101 full container vs ignoring contents and newly accepted nested item");

        var unpinned = Capture();
        item.modifiedState.EnableTag(ItemPinHelper.PINNED_TAG);
        var pinned = Capture();
        Require((bool)unpinned["buying"]! && (bool)pinned["buying"]!, "the buyer predicate alone still accepts the pinned item");
        Require(!(bool)unpinned["pinned"]! && (bool)pinned["pinned"]!, "pinning changes the exact quote payload");
        Require(JToken.DeepEquals(unpinned["price"], pinned["price"]), "pinning does not change the quoted price");
        item.modifiedState.DisableTag(ItemPinHelper.PINNED_TAG);
        Require(JToken.DeepEquals(unpinned, Capture()), "unpinning restores the original item quote payload");

        var proofCode = PatchProcessor.GetOriginalInstructions(tradeToken);
        var projectors = proofCode.Select(row => row.operand).OfType<MethodInfo>()
            .Where(method => method.DeclaringType?.DeclaringType == world).Distinct();
        Require(projectors.Any(method => PatchProcessor.GetOriginalInstructions(method).Any(row => row.Calls(capture))),
            "the authority's existing trade token uses the price and pin state from the production projector");
        Console.WriteLine("PASS 101 pinning invalidates an in-flight guest bulk sale quote without changing the wire format");
    }

    private static void Require(bool condition, string expected)
    {
        if (!condition) throw new InvalidOperationException(expected);
    }
}
