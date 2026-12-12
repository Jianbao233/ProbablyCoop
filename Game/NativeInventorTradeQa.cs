#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using HarmonyLib;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool InventorTradeQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-inventor-trade");
    private readonly bool inventorRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-inventor-rejoined");
    private readonly bool inventorKeepTabletOpen = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-inventor-keep-tablet-open");
    private const string InventorVisitor = "inventor", InventorMaterial = "QA Jackson scrap";
    private const string InventorReceipt = "qa-inventor-receipt.txt";
    private GameItem inventorStock, inventorScrap;
    private int inventorPurchase, inventorSale, inventorFunds;
    private int inventorSaleFrame;
    private GameItem[] inventorOffers;
    private bool inventorScrapQuoteChecked;

    private static bool InventorAtCounter(PlayerStore store) => store.isClientArrived &&
        store.currentClientInstance?.GetClientBlueprint()?.identifier == InventorVisitor;

    private void TickInventorTradeHost(RoomSelector room)
    {
        if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
            NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
        var store = PlayerStore.Instance;
        var entry = EmporiumEntry.Instance;
        if (stage == 1)
        {
            AdvCalendarUIManager.Instance?.CloseUI();
            EmporiumOption.Instance.autoNextDialog = false;
            Require(store.storeState == PlayerStore.StoreState.MORNING && store.CanStartDay(), "inventor needs a ready morning");
            foreach (var item in entry.backInvinvElement.childItems.ToArray())
                Require(TryStoreInventorFixture(entry, item), "failed to clear the copied checkpoint counter: " + item.identifier);
            inventorScrap = DirectoryMaster.Item("scrap_metal");
            GeneralHelper.SetItemOwned(inventorScrap, true);
            GeneralHelper.SetCustomName(inventorScrap, InventorMaterial);
            Require(TryStoreInventorFixture(entry, inventorScrap), "could not place the scrap outside the counter");
            inventorFunds = store.playerCash = 5000;
            StoreShutterButton.Instance.OnClick();
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (store.storeState != PlayerStore.StoreState.OPEN || store.IsClientPresent() || store.lockNextBellFlag != 0) return;
            store.storeClientManager.clientStack.Clear();
            store.storeClientManager.AddNextClient(StoreClientList.CreateInventor());
            store.TryCallNextClient();
            stage = 3;
            return;
        }
        if (stage == 3)
        {
            if (!InventorAtCounter(store)) return;
            inventorOffers = entry.GetAllNonOwnedItem().ToArray();
            if (inventorOffers.Length == 0) return;
            Require(store.playerCash == inventorFunds, "the inventor's introduction charged the shop");
            Record("PASS host inventor offers", $"original introduction created {inventorOffers.Length} offer(s)");
            stage = 4;
            return;
        }
        if (stage == 4)
        {
            if (store.playerCash == inventorFunds) return;
            inventorStock = inventorOffers.SingleOrDefault(GeneralHelper.IsItemOwned);
            Require(inventorStock != null && inventorStock.unitCount == 1 && store.playerCash < inventorFunds,
                "the native purchase did not acquire exactly one original offer");
            inventorPurchase = inventorFunds - store.playerCash;
            Record("PASS host inventor purchase", $"entity={NativeWorld.Host.PointerIdentity(inventorStock)} item={inventorStock.identifier} debit={inventorPurchase}");
            stage = 5;
            return;
        }
        if (stage == 5)
        {
            if (GeneralHelper.IsItemOwned(inventorScrap))
            {
                if (!inventorScrapQuoteChecked && ReferenceEquals(inventorScrap.parentInventory, entry.backInvinvElement))
                {
                    inventorScrapQuoteChecked = true;
                    var buyer = store.currentClientInstance.GetClientBlueprint();
                    Record("TRACE host inventor scrap quote", $"accepts={buyer.IsClientBuyingThisItem(inventorScrap)} sellable={store.CanSellThisItem(inventorScrap)} pinned={ItemPinHelper.IsPinned(inventorScrap)} budget={buyer.GetBudget()}");
                }
                return;
            }
            inventorSale = store.playerCash - inventorFunds + inventorPurchase;
            Require(inventorSale > 0 && ReferenceEquals(inventorScrap.parentInventory, entry.soldElement) &&
                inventorOffers.Count(GeneralHelper.IsItemOwned) == 1, "the authority did not record one material sale");
            Record("PASS host inventor sale", $"scrap credited={inventorSale} balance={store.playerCash}");
            stage = 6;
            return;
        }
        if (ModHelper.ReadModDataFileText("probably_coop", InventorReceipt) != reloadQaRoom) return;
        Require(InventorAtCounter(store) && GeneralHelper.IsItemOwned(inventorStock) &&
            ReferenceEquals(inventorScrap.parentInventory, entry.soldElement) &&
            store.playerCash == inventorFunds - inventorPurchase + inventorSale,
            "rejoining the inventor replayed the introduction or transaction");
        Record("PASS host inventor after rejoin", "same active customer and balance; both transfers retained");
        done = true;
    }

    private static bool TryStoreInventorFixture(EmporiumEntry entry, GameItem item)
    {
        foreach (var grid in new GameInventory[] { entry.invElement, entry.showcaseElement, entry.frontInvinvElement })
        {
            var slot = grid.TryFindOneValidInventorySlot(item);
            if (slot?.IsValid() == true && slot.targetItem == null && slot.numTransfer >= item.unitCount)
                return slot.TryAcceptOnce() == item.unitCount;
        }
        return false;
    }

    private void TickInventorTradeGuest(RoomSelector room, double now)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        var store = PlayerStore.Instance;
        if (world?.Ready != true || link == null || now < next || world.HasPendingWork || QaWaiting(link) || !InventorAtCounter(store)) return;
        var entry = EmporiumEntry.Instance;
        inventorScrap ??= world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == InventorMaterial);
        if (inventorScrap == null) return;
        if (inventorRejoined)
        {
            if (stage == 2) return;
            Require(store.saveSlotId < 0 && !GeneralHelper.IsItemOwned(inventorScrap) &&
                ReferenceEquals(inventorScrap.parentInventory, entry.soldElement) && world.AuditProjection(out _),
                "rejoining the original room lost the sold material or inventory parity");
            Record("PASS guest rejoined inventor", $"cash={store.playerCash}; trade and original customer survived");
            stage = 2;
            return;
        }
        if (world.HasDialogue)
        {
            DialogUIManager.Instance.OnAdvancePressed();
            next = now + 0.35;
            return;
        }
        if (world.PendingMainDialogue || NegociationUIManager.IsTradeLocked()) return;
        switch (stage)
        {
            case 0:
                if (entry.frontInvinvElement.childItems.All(GeneralHelper.IsItemOwned)) return;
                inventorFunds = store.playerCash;
                inventorStock = entry.frontInvinvElement.childItems.FirstOrDefault(item => !GeneralHelper.IsItemOwned(item) &&
                    item.unitCount == 1 && item.GetNegociatedValue() > 0 && item.GetNegociatedValue() <= inventorFunds &&
                    entry.backInvinvElement.TryFindOneValidInventorySlot(item)?.IsValid() == true);
                Require(inventorStock != null, "none of the original inventor offers fit the counter");
                MoveInventorItem(inventorStock, entry.backInvinvElement, link);
                break;
            case 1:
                Require(ReferenceEquals(inventorStock.parentInventory, entry.backInvinvElement) &&
                    QaResult(link) == (ushort)ShopResult.Applied, "original inventor offer did not reach the scale");
                ClickInventorTrade(inventorStock, buying: true, link);
                break;
            case 2:
                Require(QaResult(link) == (ushort)ShopResult.Applied && GeneralHelper.IsItemOwned(inventorStock) &&
                    store.playerCash == inventorFunds - inventorPurchase, "inventor purchase diverged from the guest quote");
                Record("PASS guest inventor purchase", $"entity={world.PointerIdentity(inventorStock)} item={inventorStock.identifier} debit={inventorPurchase}");
                if (!inventorKeepTabletOpen) NegociationUIManager.Instance.CloseUI();
                MoveInventorItem(inventorStock, entry.invElement, link, entry.showcaseElement);
                break;
            case 3:
                Require(QaResult(link) == (ushort)ShopResult.Applied &&
                    !ReferenceEquals(inventorStock.parentInventory, entry.backInvinvElement), "paid stock did not move off the scale");
                MoveInventorItem(inventorScrap, entry.backInvinvElement, link);
                break;
            case 4:
                Require(QaResult(link) == (ushort)ShopResult.Applied &&
                    ReferenceEquals(inventorScrap.parentInventory, entry.backInvinvElement), "original material did not reach the scale");
                if (inventorKeepTabletOpen && inventorSaleFrame == 0)
                {
                    var tablet = NegociationUIManager.Instance;
                    Require(tablet.uiObject.activeSelf, "the native trade panel unexpectedly closed between trades");
                    tablet.UpdateUI(inventorScrap);
                    // An open tablet rebuilds its controls in LateUpdate.
                    inventorSaleFrame = Time.frameCount + 2;
                    return;
                }
                if (Time.frameCount < inventorSaleFrame) return;
                ClickInventorTrade(inventorScrap, buying: false, link);
                break;
            case 5:
                Require(QaResult(link) == (ushort)ShopResult.Applied && !GeneralHelper.IsItemOwned(inventorScrap) &&
                    ReferenceEquals(inventorScrap.parentInventory, entry.soldElement) &&
                    store.playerCash == inventorFunds - inventorPurchase + inventorSale,
                    "inventor sale diverged from the guest quote or transferred a different item");
                Record("PASS guest inventor sale", $"scrap credited={inventorSale} balance={store.playerCash}");
                Finish("PASS guest completed inventor trades");
                return;
        }
        stage++;
    }

    private static void MoveInventorItem(GameItem item, GameInventory target, ReplicaLink link, GameInventory fallback = null)
    {
        var slot = target.TryFindOneValidInventorySlot(item);
        if (slot?.IsValid() != true && fallback != null) slot = fallback.TryFindOneValidInventorySlot(item);
        Require(slot?.IsValid() == true && slot.targetItem == null, "inventor trade target is not an empty original slot");
        slot.TryAcceptOnce();
        Require(QaWaiting(link), "inventor item move did not reach the authoritative counter");
    }

    private void ClickInventorTrade(GameItem item, bool buying, ReplicaLink link)
    {
        var ui = NegociationUIManager.Instance;
        if (buying || !inventorKeepTabletOpen)
        {
            ui.UpdateUI(item);
            ui.OpenUI();
            ui.RefreshUI();
        }
        var button = (TabletButton)AccessTools.Field(typeof(NegociationUIManager), "primaryButton").GetValue(ui);
        string mode = AccessTools.Field(typeof(NegociationUIManager), "mode").GetValue(ui).ToString();
        if (!buying)
        {
            var buyer = PlayerStore.Instance.currentClientInstance.GetClientBlueprint();
            Record("TRACE guest inventor scrap quote", $"accepts={buyer.IsClientBuyingThisItem(item)} pinned={ItemPinHelper.IsPinned(item)} budget={buyer.GetBudget()} sellable={ui.GetSellableItem().Count} reason={ui.GetNotBuyingReason(item)}");
        }
        Require(button?.Interactable == true && mode == (buying ? "Selling" : "Buying"),
            $"original inventor trade button did not open in the expected mode: {mode}");
        if (buying) inventorPurchase = (int)item.GetNegociatedValue();
        else
        {
            Require(ui.GetSellableItem().SingleOrDefault() == item && ui.IsClientHaveEnoughToBuy(), "inventor does not have the expected material quote");
            inventorSale = ui.GetMultiSellValue();
        }
        button.button.onClick.Invoke();
        Require(QaWaiting(link), "original inventor transaction did not send a network operation");
    }
}
#endif
