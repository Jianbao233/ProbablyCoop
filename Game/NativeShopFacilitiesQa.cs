#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool ShopFacilitiesQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-shop-facilities");
    private readonly bool facilitiesRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-facilities-rejoined");
    private readonly bool facilitiesGuestBuys = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-guest-buys-market");
    private const string Marketplace = "MARKETPLACE_REQUESTS", FirstTap = "GUTTERFLOW_TAP", SecondTap = "RUSTWATER_TAP";
    private const string FacilityBottle = "QA facility bottle", FacilitySignal = "qa-facilities-next.txt";
    private int facilityFunds;
    private int marketQuote, guestMarketStep;

    private void TickShopFacilitiesHost(RoomSelector room)
    {
        var store = PlayerStore.Instance;
        if (stage == 1)
        {
            if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
                NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
            AdvCalendarUIManager.Instance?.CloseUI();
            Require(!NetworkUpgrade.IsMarketplaceRequestsUnlocked() && !EmporiumEntry.IsWaterTapUnlocked(),
                "the source checkpoint has already purchased the facilities");
            store.playerCash = 1200;
            store.isAfterhoursIntroduced = true;
            store.isStampIntroduced = true;
            NetworkUpgrade.MarkUnlockedSilently("WATER_TRADER");
            foreach (string id in new[] { Marketplace, FirstTap, SecondTap }) store.networkUpgrade[id].state = 1;
            var bottle = DirectoryMaster.Item("small_bottled_water");
            WaterHelper.EmptyContainer(bottle);
            PlaceReloadFixture(bottle, FacilityBottle);
            facilityFunds = CombinedFacilityFunds(store);
            marketQuote = store.networkUpgrade[Marketplace].GetCost();
            PrepareSettlementEvening();
            stage = 2;
            return;
        }
        string signal = ModHelper.ReadModDataFileText("probably_coop", FacilitySignal);
        if (stage is >= 2 and <= 4)
        {
            if (signal != reloadQaRoom + ":" + stage) return;
            string id = stage switch { 2 => Marketplace, 3 => FirstTap, _ => SecondTap };
            var upgrade = store.networkUpgrade[id];
            if (facilitiesGuestBuys && stage == 2)
            {
                if (!upgrade.IsUnlocked()) return;
                facilityFunds -= marketQuote;
                Require(CombinedFacilityFunds(store) == facilityFunds && !WildNetworkUI.IsOpen,
                    "guest market purchase changed the host window or charged the wrong amount");
                Record("PASS host confirmed guest facility purchase", id + " cost=" + marketQuote);
                stage++;
                return;
            }
            Require(upgrade.IsReady() && !upgrade.IsUnlocked(), "native facility is not available to buy: " + id);
            int cost = upgrade.GetCost();
            WildNetworkUI.Open();
            AccessTools.Method(typeof(WildNetworkUI), "OnSlotClicked").Invoke(null, new object[] { id });
            var frame = (WildNetworkFrame)AccessTools.Field(typeof(WildNetworkUI), "frame").GetValue(null);
            Require(frame.useButton.interactable, "original Wild Network purchase button was disabled: " + id);
            frame.useButton.onClick.Invoke();
            WildNetworkUI.Close();
            facilityFunds -= cost;
            Require(upgrade.IsUnlocked() && CombinedFacilityFunds(store) == facilityFunds,
                "facility purchase did not unlock or deduct the original price: " + id);
            Record("PASS host bought facility", id + " cost=" + cost);
            stage++;
            return;
        }
        if (stage != 5 || signal != reloadQaRoom + ":6") return;
        var purchasedBottle = EmporiumEntry.Instance.GetAllOwnedItems().Single(item => GeneralHelper.GetCustomName(item) == FacilityBottle);
        Require(WaterHelper.IsFaucetOnGutterflow() && !WaterHelper.IsEmpty(purchasedBottle) &&
            WaterHelper.GetWaterPurity(purchasedBottle) == StoreStation.Instance.todayGutterflowPurity &&
            NetworkUpgrade.IsMarketplaceRequestsUnlocked() && CombinedFacilityFunds(store) == facilityFunds,
            "the guest's switch, water or rejoin diverged from the original host facilities");
        Record("PASS host shop facilities after rejoin", "one charge per purchase, original water source and fill, market still openable");
        done = true;
    }

    private static int CombinedFacilityFunds(PlayerStore store) => store.playerCash + store.wildFavor;

    private void TickShopFacilitiesGuest(RoomSelector room)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (link == null || world?.Ready != true || world.HasPendingWork || QaWaiting(link)) return;
        var entry = EmporiumEntry.Instance;
        var map = MapUIManager.Instance;
        var store = PlayerStore.Instance;
        var bottle = world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == FacilityBottle);
        if (bottle == null) return;
        if (facilitiesRejoined)
        {
            Require(store.saveSlotId < 0 && !map.IsOutside && !WaterHelper.IsEmpty(bottle), "rejoining the shop lost its facility test state");
            VerifyGuestTap(gutterflow: true);
            VerifyGuestMarket();
            Finish("PASS guest rejoined with shop facilities");
            return;
        }
        if (stage == 0)
        {
            AdvCalendarUIManager.Instance?.CloseUI();
            Require(!StoreUIManager.Instance.pcScreenObject.activeInHierarchy && !entry.faucetWindow.IsVisible(),
                "unbought shop facilities appeared on the guest");
            Record("PASS guest unbought facilities", "market screen and faucet hidden before purchase");
        }
        else if (stage == 1)
        {
            if (facilitiesGuestBuys && guestMarketStep == 0)
            {
                WildNetworkUI.Open();
                guestMarketStep++;
                return;
            }
            if (facilitiesGuestBuys && guestMarketStep == 1)
            {
                AccessTools.Method(typeof(WildNetworkUI), "OnSlotClicked").Invoke(null, new object[] { Marketplace });
                var frame = (WildNetworkFrame)AccessTools.Field(typeof(WildNetworkUI), "frame").GetValue(null);
                Require(WildNetworkUI.IsOpen && frame.useButton.interactable, "guest cannot select the available market upgrade");
                frame.useButton.onClick.Invoke();
                Require(QaWaiting(link), "guest purchase did not send an authoritative request");
                guestMarketStep++;
                return;
            }
            if (!NetworkUpgrade.IsMarketplaceRequestsUnlocked()) return;
            if (facilitiesGuestBuys) WildNetworkUI.Close();
            VerifyGuestMarket();
            Record("PASS guest market television", "original world button opened the actual marketplace orders");
        }
        else if (stage == 2)
        {
            if (!NetworkUpgrade.IsUnlocked(FirstTap)) return;
            Require(!WaterHelper.CanSwitchFaucetWater(), "a first-tier faucet unexpectedly switches sources");
            VerifyGuestTap(gutterflow: true);
            Record("PASS guest first tap tier", "original Gutterflow source and locally rendered description; locale=" + LocHelper.GetCurrentLocaleCode());
        }
        else if (stage == 3)
        {
            if (!NetworkUpgrade.IsUnlocked(SecondTap)) return;
            Require(WaterHelper.CanSwitchFaucetWater() && entry.faucet.CanToggleSlotItem(), "second-tier tap cannot switch sources through the native item");
            VerifyGuestTap(gutterflow: false);
            entry.faucet.ToggleSlotItem();
            Require(QaWaiting(link), "native faucet switch did not reach the shared shop");
            Record("PASS guest second tap tier", "original Rustwater source; activated the native switch; locale=" + LocHelper.GetCurrentLocaleCode());
        }
        else if (stage == 4)
        {
            Require(QaResult(link) == (ushort)ShopResult.Applied, "original faucet switch was rejected");
            VerifyGuestTap(gutterflow: true);
            bottle.Target(entry.faucet);
            Require(QaWaiting(link), "native faucet fill did not reach the host");
            Record("PASS guest switched faucet", "both tiers unlocked and guest received the selected Gutterflow source");
        }
        else if (stage == 5)
        {
            Require(!WaterHelper.IsEmpty(bottle) && world.IndependentTravel, "switched faucet did not fill the bottle or the travel fixture is invalid");
            map.Travel(AfterhourLocation.Get(AfterhourLocation.COMMISSARY));
        }
        else if (stage == 6)
        {
            if (map.Current?.Id != AfterhourLocation.COMMISSARY) return;
            Require(!StoreUIManager.Instance.pcScreenObject.activeInHierarchy && !entry.faucetWindow.IsVisible(),
                "the guest still sees shop-only facilities while away");
            map.Return();
        }
        else
        {
            if (map.IsOutside || map.IsInTransit) return;
            VerifyGuestTap(gutterflow: true);
            VerifyGuestMarket();
            Finish("PASS guest facilities after returning to shop");
            return;
        }
        stage++;
    }

    private static void VerifyGuestMarket()
    {
        var pc = PCUIManager.Instance.storePC;
        var button = pc.GetComponent<Interactable>();
        Require(StoreUIManager.Instance.pcScreenObject.activeInHierarchy && pc.isActiveAndEnabled &&
            button != null && button.isAvailable, "the original marketplace television is not visible or usable");
        button.OnClick();
        Require(PCUIManager.Instance.panel.activeSelf && PlayerStore.Instance.storeRequests.Count > 0,
            "the original marketplace panel did not open with its purchased orders");
        PCUIManager.Instance.HideUI();
    }

    private static void VerifyGuestTap(bool gutterflow)
    {
        var entry = EmporiumEntry.Instance;
        Require(entry.faucetWindow.IsVisible() && entry.faucet.spritePath == "faucet1", "bought faucet is not visible in the shop");
        Require(WaterHelper.IsFaucetOnGutterflow() == gutterflow, "guest does not have the original selected faucet water source");
        string caption = LocHelper.GetLocalizedMechanic(gutterflow ? "mech_gutterflow_tap" : "mech_rustwater_tap");
        string title = LocHelper.GetLocalizedItem("item_faucet_name");
        string tooltip = ((GameItemElement)entry.faucet).GetTooltip().nakedText;
        string rendered = TooltipCharacters(tooltip);
        Require(rendered.Contains(TooltipCharacters(title), StringComparison.Ordinal) &&
            rendered.Contains(TooltipCharacters(caption), StringComparison.Ordinal),
            $"guest faucet tooltip did not use {LocHelper.GetCurrentLocaleCode()}: expected={caption} actual={tooltip}");
    }

    private static string TooltipCharacters(string text) =>
        string.Concat(Regex.Replace(text, "<[^>]+>", "").Where(character => !char.IsWhiteSpace(character)));
}
#endif
