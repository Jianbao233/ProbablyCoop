#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool MixedWaterSaleQa =
        Array.IndexOf(Environment.GetCommandLineArgs(), "--probably-coop-qa-mixed-water-sale") >= 0;
    private const string TestQualityWater = "QA water 9900", TestPureWater = "QA water 9990";
    private const string TestWaterBuyer = "thirstySpacer";
    private GameItem mixedQualityWater;
    private int mixedWaterPrice, mixedWaterCash;

    private void TickMixedWaterSaleHost(RoomSelector room, double now)
    {
        if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
            NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
        var store = PlayerStore.Instance;
        if (stage == 1)
        {
            AdvCalendarUIManager.Instance?.CloseUI();
            EmporiumOption.Instance.autoNextDialog = false;
            mixedQualityWater = SeedMixedWater(TestQualityWater, 9900);
            SeedMixedWater(TestPureWater, 9990);
            var feature = WaterFeatureHelper.GetWaterFeature(mixedQualityWater);
            Record("PASS host localized water source",
                $"locale={LocHelper.GetCurrentLocaleCode()} raw={feature.GetCurrentItemCondition().display} label={feature.GetPublicDisplay()}");
            Require(store.storeState == PlayerStore.StoreState.MORNING && store.CanStartDay(), "water trade fixture cannot open the store");
            StoreShutterButton.Instance.OnClick();
            mixedWaterCash = store.playerCash;
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (store.storeState != PlayerStore.StoreState.OPEN || store.IsClientPresent() || store.lockNextBellFlag != 0) return;
            var buyer = StoreClientListTier.CreateThirstySpacer();
            buyer.OverrideBudget(1852);
            store.storeClientManager.clientStack.Clear();
            store.storeClientManager.AddNextClient(buyer);
            store.TryCallNextClient();
            stage = 3;
            return;
        }
        if (GeneralHelper.IsItemOwned(mixedQualityWater)) return;
        Require(ReferenceEquals(mixedQualityWater.parentInventory, EmporiumEntry.Instance.soldElement) &&
            mixedQualityWater.unitCount == 1 && store.playerCash > mixedWaterCash,
            "host did not receive payment and transfer the original water");
        Record("PASS host water sale", $"locale={LocHelper.GetCurrentLocaleCode()} cash={mixedWaterCash}->{store.playerCash} purity=9900");
        done = true;
    }

    private static GameItem SeedMixedWater(string label, int purity)
    {
        var item = DirectoryMaster.Item("large_bottled_water");
        WaterHelper.EmptyContainer(item);
        WaterHelper.AddWater(item, 0, -1, true, purity, purity);
        WaterFeatureHelper.SetPresumedPurity(item, purity);
        Require(WaterHelper.GetWaterPurity(item) == purity, "fixture purity mismatches its label");
        // The archived shop can retain Chinese condition templates even on an
        // English host. Simulate a label serialized in the host's active language
        // without modifying the native templates used by other bottles.
        var feature = WaterFeatureHelper.GetWaterFeature(item);
        var condition = JObject.FromObject(feature.fakeCondition).ToObject<ItemCondition>();
        condition.display = WaterFeatureHelper.GetWaterDisplayName(purity);
        condition.identifier = condition.display;
        feature.fakeCondition = condition;
        GeneralHelper.SetItemOwned(item, true);
        GeneralHelper.SetCustomName(item, label);
        var shop = EmporiumEntry.Instance;
        Require(GraphUtils.TryAcceptAll(shop.invElement, item) == 0 ||
            GraphUtils.TryAcceptAll(shop.showcaseElement, item) == 0, "water fixture does not fit outside the counter");
        return item;
    }

    private void TickMixedWaterSaleGuest(RoomSelector room, double now)
    {
        Require(now - started < 95, "water trade did not finish in the isolated guest");
        var world = NativeWorld.Guest;
        var link = room.Session.Native;
        if (!world.Ready || now < next || QaWaiting(link)) return;
        var store = PlayerStore.Instance;
        var buyer = store.currentClientInstance?.GetClientBlueprint();
        if (buyer?.identifier != TestWaterBuyer || !store.isClientArrived) return;
        var stock = EmporiumEntry.Instance;
        var quality = world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == TestQualityWater);
        if (quality == null) return;
        if (stage == 2)
        {
            Require(QaResult(link) == (ushort)ShopResult.Applied && store.playerCash == mixedWaterCash + mixedWaterPrice &&
                !GeneralHelper.IsItemOwned(quality) && ReferenceEquals(quality.parentInventory, stock.soldElement) && quality.unitCount == 1,
                "guest sale receipt, amount or exact water ownership did not match");
            Record("PASS guest water sale", $"locale={LocHelper.GetCurrentLocaleCode()} cash={mixedWaterCash}->{store.playerCash} quote={mixedWaterPrice} purity=9900");
            done = true;
            return;
        }
        if (world.HasDialogue)
        {
            DialogUIManager.Instance.OnAdvancePressed();
            next = now + 0.35;
            return;
        }
        if (world.PendingMainDialogue) return;
        if (stage == 0)
        {
            var pure = world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == TestPureWater);
            if (pure == null) return;
            var feature = WaterFeatureHelper.GetWaterFeature(quality);
            string raw = feature.GetCurrentItemCondition().display;
            string local = LocHelper.GetLocalizedMechanic("mech_condition_high_quality_water");
            string caption = feature.GetPublicDisplay();
            Require(WaterHelper.GetWaterPurity(quality) == 9900 && WaterHelper.GetWaterPurity(pure) == 9990 &&
                caption.StartsWith("-" + local + " (", StringComparison.Ordinal),
                $"water label mismatch raw={raw} expected={local} rendered={caption}");
            Require(buyer.IsClientBuyingThisItem(quality) && !buyer.IsClientBuyingThisItem(pure),
                "projected water buyer decisions lost the original grade distinction");
            Record("PASS guest localized water label and quote",
                $"locale={LocHelper.GetCurrentLocaleCode()} raw={raw} label={caption} accepts=9900 rejects=9990");
            var destination = stock.backInvinvElement.TryFindOneValidInventorySlot(quality);
            Require(destination?.IsValid() == true && destination.targetItem == null, "water sale cannot reach the original counter");
            destination.TryAcceptOnce();
            Require(QaWaiting(link), "original counter move did not reach the host");
            stage = 1;
            return;
        }
        if (!ReferenceEquals(quality.parentInventory, stock.backInvinvElement)) return;
        var ui = NegociationUIManager.Instance;
        ui.OpenUI();
        ui.RefreshUI();
        var button = (TabletButton)AccessTools.Field(typeof(NegociationUIManager), "primaryButton").GetValue(ui);
        var sold = ui.GetSellableItem();
        Require(button?.Interactable == true && sold.Count == 1 && ReferenceEquals(sold[0], quality),
            "native guest negotiation did not offer the intended bottle for sale");
        mixedWaterPrice = ui.GetMultiSellValue();
        mixedWaterCash = store.playerCash;
        Require(mixedWaterPrice > 0 && ui.IsClientHaveEnoughToBuy(), "water sale has no payable quote");
        button.button.onClick.Invoke();
        Require(QaWaiting(link), "original Sell button did not submit a network operation");
        stage = 2;
    }
}
#endif
