#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool SupplierVisitQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-supplier-visit");
    private readonly bool supplierOnly = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-supplier-only");
    private const string SupplierId = "supplier", InspectorId = "officerLunInspection", SupplierOffer = "bandage_item";
    private const string SupplierRejoinAck = "qa-supplier-rejoin.txt", SupplierDayAck = "qa-supplier-day.txt";
    private const int SupplierStartingCash = 1000;
    private readonly uint supplierRejoinedEntity = ReadSupplierEntity();
    private GameItem[] supplierStock;
    private GameItem supplierBoughtItem;
    private bool supplierGuestSawInspector;
    private int supplierTradeCash;

    private static string ActiveSupplierVisitor(PlayerStore store) => store.currentClientInstance?.GetClientBlueprint()?.identifier;

    private static uint ReadSupplierEntity()
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--probably-coop-qa-supplier-rejoin");
        if (index < 0) return 0;
        if (index + 1 >= args.Length || !uint.TryParse(args[index + 1], out uint entity) || entity == 0)
            throw new ArgumentException("Supplier rejoin QA needs the exact purchased entity");
        return entity;
    }

    private void TickSupplierVisitHost(RoomSelector room)
    {
        var store = PlayerStore.Instance;
        if (room.Session?.State != LinkState.Connected || NativeWorld.Host?.PartnerSetupRequiredForQa != false ||
            room.Session.Native.FullRevision == 0) return;
        switch (stage)
        {
            case 1:
                AdvCalendarUIManager.Instance?.CloseUI();
                EmporiumOption.Instance.autoNextDialog = false;
                Require(store.storeState == PlayerStore.StoreState.MORNING && store.CanStartDay() &&
                    EmporiumEntry.Instance.GetAllNonOwnedItem().Count == 0, "supplier needs a ready shop with no old offers");
                store.playerCash = SupplierStartingCash;
                StoreShutterButton.Instance.OnClick();
                break;
            case 2:
                if (store.storeState != PlayerStore.StoreState.OPEN || store.IsClientPresent() || store.lockNextBellFlag != 0) return;
                if (Rev5StockQa) StageRev5Stock(store);
                var queue = store.storeClientManager;
                queue.clientStack.Clear();
                queue.AddNextClient(StoreClientList.CreateSupplier());
                if (!supplierOnly) queue.AddNextClient(StoreClientUniqueList.CreateOfficerLunInspection());
                store.TryCallNextClient();
                break;
            case 3:
                if (!store.IsClientPresent() && store.lockNextBellFlag == 0) store.TryCallNextClient();
                if (!store.isClientArrived || ActiveSupplierVisitor(store) != SupplierId) return;
                supplierStock = EmporiumEntry.Instance.GetAllNonOwnedItem().ToArray();
                if (supplierStock.All(item => item.identifier != SupplierOffer)) return;
                Require(store.playerCash == SupplierStartingCash && (supplierOnly ||
                    store.lastVisitedClient?.GetClientBlueprint()?.identifier == InspectorId),
                    "supplier did not follow the original inspection, or an earlier action charged the till");
                Record("PASS host supplier offers", $"count={supplierStock.Length} precedingInspection={!supplierOnly}");
                break;
            case 4:
                if (store.playerCash == SupplierStartingCash) return;
                supplierBoughtItem = supplierStock.SingleOrDefault(GeneralHelper.IsItemOwned);
                Require(supplierBoughtItem?.identifier == SupplierOffer && supplierBoughtItem.unitCount > 0 &&
                    store.playerCash < SupplierStartingCash, "authority did not buy exactly the offered bandages");
                supplierTradeCash = store.playerCash;
                Record("PASS host supplier purchase", $"entity={NativeWorld.Host.PointerIdentity(supplierBoughtItem)} cash={supplierTradeCash} units={supplierBoughtItem.unitCount}");
                break;
            case 5:
                if (ModHelper.ReadModDataFileText("probably_coop", SupplierRejoinAck) != reloadQaRoom || store.lockShutterButtonFlag != 0) return;
                Require(ActiveSupplierVisitor(store) == SupplierId && store.playerCash == supplierTradeCash &&
                    GeneralHelper.IsItemOwned(supplierBoughtItem) && store.CanEndDay(),
                    "rejoining changed the supplier or left mandatory business after the purchase");
                Record("PASS host supplier after rejoin", "original supplier and purchase retained; closing is available");
                StoreShutterButton.Instance.OnClick();
                break;
            case 6:
                if (room.Session.Shop.View.Phase != ShopDay.Ready || !store.CanEndDay()) return;
                Require(store.storeState == PlayerStore.StoreState.CLOSED, "the original shutter did not close after the supplier");
                ClickSettlementBedroll();
                break;
            case 7:
                int day = reloadQaCheckpoint.Day;
                if (room.Session.Shop.View.Phase != ShopDay.Saved || StoreStation.Instance.dayCounter != day + 1) return;
                CheckActorNightQa(day);
                Require(CoopRun.VerifyCheckpoint(store, day + 1) && GeneralHelper.IsItemOwned(supplierBoughtItem),
                    "the supplier day did not verify its checkpoint or retain the paid stock");
                if (Rev5StockQa) VerifyRev5StockSave(store);
                Record("PASS host supplier settled", $"day={day + 1} writes=1 entity={NativeWorld.Host.PointerIdentity(supplierBoughtItem)}");
                break;
            case 8:
                if (ModHelper.ReadModDataFileText("probably_coop", SupplierDayAck) != reloadQaRoom) return;
                done = true;
                return;
        }
        stage++;
    }

    private void TickSupplierVisitGuest(RoomSelector room, double now)
    {
        var link = room.Session?.Native;
        var world = NativeWorld.Guest;
        var store = PlayerStore.Instance;
        if (link == null || world?.Ready != true || world.HasPendingWork || QaWaiting(link) || now < next) return;
        string visitor = ActiveSupplierVisitor(store);
        if (supplierRejoinedEntity != 0)
        {
            Require(store.saveSlotId < 0 && world.Objects.TryGetValue(supplierRejoinedEntity, out var item) &&
                item is GameItem product && product.identifier == SupplierOffer && GeneralHelper.IsItemOwned(product),
                "the rejoined guest lost the exact paid offer or opened a save slot");
            if (stage == 0)
            {
                Require(visitor == SupplierId && world.AuditProjection(out _), "rejoined guest did not restore the active supplier and inventory");
                if (Rev5StockQa && !WaitForRev5GuestForecast(world, store)) return;
                Record("PASS guest rejoined supplier", $"entity={supplierRejoinedEntity} cash={store.playerCash}");
                stage = 1;
            }
            if (stage == 1 && room.Session.Shop.View.Phase == ShopDay.Saved &&
                world.MorningReportDay == StoreStation.Instance.dayCounter)
            {
                Require(world.AuditProjection(out _), "guest did not confirm the next day's stock");
                Record("PASS guest supplier settled", $"day={world.MorningReportDay} entity={supplierRejoinedEntity} no guest save");
                stage = 2;
            }
            return;
        }
        if (visitor == InspectorId && store.isClientArrived && !supplierGuestSawInspector)
        {
            supplierGuestSawInspector = true;
            Record("PASS guest saw inspection", "original security officer reached the counter in the same room");
        }
        if (world.HasDialogue && store.isClientArrived)
        {
            DialogUIManager.Instance.OnAdvancePressed();
            next = now + 0.35;
            return;
        }
        if (visitor != SupplierId || !store.isClientArrived || world.PendingMainDialogue ||
            EmporiumEntry.Instance.GetAllNonOwnedItem().All(item => item.identifier != SupplierOffer) && destinationStep == 0) return;
        Require(supplierOnly != supplierGuestSawInspector, "guest did not observe the expected inspection-to-supplier sequence");
        if (!RunCounterPurchase(room.Session, now, "guest supplier purchase", SupplierOffer)) return;
        Finish("PASS guest entered and traded with supplier");
    }
}
#endif
