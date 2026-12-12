#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using HarmonyLib;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool LotteryVisitQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-lottery-visit");
    private readonly bool lotteryRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-lottery-rejoined");
    private const string LotteryVisitor = "lotteryRep", LotteryTicket = "lottery_ticket";
    private const string GamblingPerk = "gambling_addiction";
    private const int LotteryVisitDay = 18, OpeningTicketCount = 10;
    private GameItem lotteryGuestTicket;
    private int lotteryCash;
    private bool lotteryIntroductionObserved;

    private static bool LotteryVisitorArrived(PlayerStore store) => store.isClientArrived &&
        store.currentClientInstance?.GetClientBlueprint()?.identifier == LotteryVisitor;

    private static int UnownedLotteryTickets() => EmporiumEntry.Instance.frontInvinvElement.childItems.Count(item =>
        item.identifier == LotteryTicket && !GeneralHelper.IsItemOwned(item));

    private static int OwnedLotteryTickets() => EmporiumEntry.Instance.GetAllOwnedItems().Count(item => item.identifier == LotteryTicket);

    private void TickLotteryVisitHost(RoomSelector room)
    {
        if (stage == 1)
        {
            if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
                NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
            var session = NativeActorSession.Current;
            Require(session != null && session.Run.Partner != null, "the saved partner did not configure");
            Require(!StartingPerk.IsGamblingAddiction() && !LotteryHelper.IsLotteryUnlocked(),
                "host fixture already has the gambling perk or access to the lottery");
            if (!session.Run.Partner.startingPerks.Any(perk => perk.id == GamblingPerk))
                session.Run.Partner.startingPerks.Add(new StartingPerk { id = GamblingPerk });
            using (session.Enter(NativeActorRun.Slot.Partner))
                Require(StartingPerk.IsGamblingAddiction() && LotteryHelper.IsLotteryUnlocked(), "the partner perk was not active in the original game query");
            Require(!StartingPerk.IsGamblingAddiction() && !LotteryHelper.IsLotteryUnlocked(), "the partner perk leaked into the earlier shared shop");
            var store = session.Store;
            AdvCalendarUIManager.Instance?.CloseUI();
            EmporiumOption.Instance.autoNextDialog = false;
            Require(store.storeState == PlayerStore.StoreState.MORNING && store.CanStartDay() &&
                PlayerStore.GetStoreClientData().lotteryMetTime == 0 && OwnedLotteryTickets() == 0,
                "lottery visit needs a fresh native morning before the first representative");
            // Seed only the day. The original shutter generates the actual visitor and opening dialog.
            StoreStation.Instance.dayCounter = LotteryVisitDay;
            lotteryCash = store.playerCash;
            StoreShutterButton.Instance.OnClick();
            stage = 2;
            return;
        }

        var host = PlayerStore.Instance;
        if (stage == 2)
        {
            if (host.storeState != PlayerStore.StoreState.OPEN || host.lockNextBellFlag != 0) return;
            var queue = host.storeClientManager.clientStack;
            var scheduled = queue.Single(client => client.identifier == LotteryVisitor);
            // Serve the native scheduled representative first to make the test deterministic.
            queue.Remove(scheduled);
            queue.Insert(0, scheduled);
            host.TryCallNextClient();
            Record("PASS host scheduled lottery representative", "original day 18 shutter queued exactly one representative; only the partner has gambling addiction");
            stage = 3;
            return;
        }
        if (stage == 3)
        {
            if (!lotteryIntroductionObserved)
            {
                Require(OwnedLotteryTickets() == 0 && host.playerCash == lotteryCash,
                    $"guest dialogue changed the shared cash before any Buy request: cash={lotteryCash}->{host.playerCash}, owned tickets={OwnedLotteryTickets()}, offers={UnownedLotteryTickets()}");
                if (UnownedLotteryTickets() == OpeningTicketCount && PlayerStore.GetStoreClientData().lotteryMetTime == 1)
                {
                    Record("PASS host lottery introduction kept the till unchanged", "guest completed the original dialogue and all ten offers were still available for sale");
                    lotteryIntroductionObserved = true;
                }
                return;
            }
            if (OwnedLotteryTickets() == 0) return;
            Require(LotteryVisitorArrived(host) && host.playerCash == lotteryCash - LotteryHelper.LOTTERY_TICKET_PRICE &&
                PlayerStore.GetStoreClientData().lotteryMetTime == 1 && OwnedLotteryTickets() == 1 &&
                UnownedLotteryTickets() == OpeningTicketCount && !StartingPerk.IsGamblingAddiction(),
                "lottery transaction did not preserve native payment, visit count or replacement stock");
            Record("PASS host lottery ticket purchase", "one payment at native price, one owned ticket, one replacement offer and one completed introduction");
            stage = 4;
            return;
        }
        if (stage == 4)
        {
            if (ModHelper.ReadModDataFileText("probably_coop", "qa-lottery-rejoined.txt") != reloadQaRoom) return;
            Require(room.Session?.State == LinkState.Connected && LotteryVisitorArrived(host) &&
                PlayerStore.GetStoreClientData().lotteryMetTime == 1 && OwnedLotteryTickets() == 1 &&
                UnownedLotteryTickets() == OpeningTicketCount, "joining again replayed the visit or changed the active offer");
            Record("PASS host lottery representative survived rejoin", "same room, initial visit and purchased ticket retained without triggering another generation");
            VerifyHostOnlyAutomaticPurchase(host);
            done = true;
        }
    }

    private void VerifyHostOnlyAutomaticPurchase(PlayerStore store)
    {
        var session = NativeActorSession.Current;
        var perk = session.Run.Partner.startingPerks.Single(candidate => candidate.id == GamblingPerk);
        var scratcher = DirectoryMaster.Item("scratcher");
        int cash = store.playerCash;
        session.Run.Partner.startingPerks.Remove(perk);
        store.startingPerks.Add(perk);
        try
        {
            using (session.Enter(NativeActorRun.Slot.Partner))
            {
                Require(!StartingPerk.IsGamblingAddiction(), "host-only control still reads the partner addiction");
                Require(store.TryAddDirectSellingItemToTable(scratcher), "the original scratchcard stock placement failed");
                Require(!StartingPerk.IsGamblingAddiction(), "shared automatic purchase leaked the host's perk into the partner");
            }
            Require(GeneralHelper.IsItemOwned(scratcher) && store.playerCash == cash - 20,
                "shared automatic purchase did not retain the host's original 20-credit scratchcard effect");
        }
        finally
        {
            store.startingPerks.Remove(perk);
            session.Run.Partner.startingPerks.Add(perk);
        }
        Record("PASS host-only automatic scratchcard purchase", "a stocking call under the partner context spent 20 only when the host held the perk");
    }

    private void TickLotteryVisitGuest(RoomSelector room, double now)
    {
        var world = NativeWorld.Guest;
        var hostLink = room.Session?.Native;
        var store = PlayerStore.Instance;
        if (world?.Ready != true || hostLink == null || !LotteryVisitorArrived(store) || now < next || QaWaiting(hostLink)) return;
        if (world.HasDialogue)
        {
            if (!lotteryRejoined)
            {
                DialogUIManager.Instance.OnAdvancePressed();
                next = now + 0.35;
            }
            return;
        }
        if (world.PendingMainDialogue) return;
        Require(StartingPerk.IsGamblingAddiction() && StoreStation.Instance.dayCounter == LotteryVisitDay,
            "the guest did not receive the personal gambling perk or correct shop day");
        if (lotteryRejoined)
        {
            if (stage == 2 || UnownedLotteryTickets() != OpeningTicketCount) return;
            Require(OwnedLotteryTickets() == 1 && store.saveSlotId < 0 && world.AuditProjection(out _),
                "rejoining the active representative lost the bought ticket or inventory parity");
            Record("PASS guest rejoined live lottery representative", "personal perk, paid ticket and ten active offers survived in the original room");
            stage = 2;
            return;
        }
        if (stage == 0)
        {
            if (UnownedLotteryTickets() != OpeningTicketCount) return;
            Require(OwnedLotteryTickets() == 0, "fixture already has a purchased ticket");
            lotteryGuestTicket = EmporiumEntry.Instance.frontInvinvElement.childItems.First(item => item.identifier == LotteryTicket);
            var destination = EmporiumEntry.Instance.backInvinvElement.TryFindOneValidInventorySlot(lotteryGuestTicket);
            Require(destination?.IsValid() == true && destination.targetItem == null, "lottery ticket cannot reach the original counter");
            destination.TryAcceptOnce();
            Require(QaWaiting(hostLink), "lottery ticket counter move did not submit a native request");
            stage = 1;
            return;
        }
        if (stage == 1)
        {
            Require(QaResult(hostLink) == (ushort)ShopResult.Applied &&
                ReferenceEquals(lotteryGuestTicket.parentInventory, EmporiumEntry.Instance.backInvinvElement),
                "the original counter did not receive the selected lottery ticket");
            var ui = NegociationUIManager.Instance;
            ui.UpdateUI(lotteryGuestTicket);
            ui.OpenUI();
            ui.RefreshUI();
            var button = (TabletButton)AccessTools.Field(typeof(NegociationUIManager), "primaryButton").GetValue(ui);
            Require(button?.Interactable == true, "native guest lottery Buy button unavailable");
            lotteryCash = store.playerCash;
            button.button.onClick.Invoke();
            Require(QaWaiting(hostLink), "lottery Buy button did not submit a native request");
            stage = 2;
            return;
        }
        if (UnownedLotteryTickets() != OpeningTicketCount) return;
        Require(QaResult(hostLink) == (ushort)ShopResult.Applied && store.playerCash == lotteryCash - LotteryHelper.LOTTERY_TICKET_PRICE &&
            OwnedLotteryTickets() == 1 && GeneralHelper.IsItemOwned(lotteryGuestTicket), "guest did not see the same native lottery purchase");
        Finish("PASS guest bought lottery ticket");
    }
}
#endif
