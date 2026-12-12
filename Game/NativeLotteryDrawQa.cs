#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool LotteryDrawQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-lottery-draw");
    private readonly bool lotteryDrawReload = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-lottery-draw-reload");
    private const int LotteryDrawDay = 19;
    private const string DrawTicketTag = "probably_coop.qa_lottery_draw", DrawHost = "host", DrawPartner = "partner", DrawCounter = "counter";
    private GameItem drawPartnerTicket;
    private int drawEdition;

    private void TickLotteryDrawHost(RoomSelector room)
    {
        var store = PlayerStore.Instance;
        var actors = NativeActorSession.Current;
        if (lotteryDrawReload)
        {
            if (stage != 1 || actors is not { Hydrating: false }) return;
            Require(StoreStation.Instance.dayCounter == LotteryDrawDay + 1 && CoopRun.VerifyCheckpoint(store, LotteryDrawDay + 1),
                "fresh host did not load the confirmed lottery checkpoint");
            RecordDrawHost(actors, "PASS host restored draw");
            done = true;
            return;
        }
        if (stage == 1)
        {
            if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
                NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
            // Prepare an isolated closed shop on the scheduled draw night. The
            // real bedroll and native settlement run all of the following effects.
            PrepareSettlementEvening();
            StoreStation.Instance.dayCounter = LotteryDrawDay;
            drawEdition = LotteryHelper.GetCurrentEdition();
            Require(LotteryHelper.IsLotteryUnlocked(), "draw-night fixture has no lottery access");
            var counter = EmporiumEntry.Instance.backInvinvElement;
            SeedDrawTicket(DrawCounter, counter);
            SeedDrawTicket(DrawPartner, counter);
            SeedDrawTicket(DrawHost, actors.Carry.Get(NativeActorRun.Slot.Host, NativeActorInventory.CarrySlot.LeftPocket));
            stage = 2;
            Record("PASS host draw fixture", $"day={LotteryDrawDay} edition={drawEdition}; three separate original tickets");
            return;
        }
        if (stage == 2)
        {
            if (NativeWorld.Host.QaBedrollBells == 0 || room.Session?.Shop.View.Phase != ShopDay.Ready) return;
            Require(NativeWorld.Host.QaBedrollBells == 1 && !EndOfDayUIManager.Instance.IsOpen,
                "guest bedroll should ring without opening the host panel");
            var partner = DrawPocketTicket(actors.Carry, NativeActorRun.Slot.Partner, DrawPartner);
            Require(!partner.IsTag(LotteryHelper.LOTTERY_WINNING_NUMBER_TAG) &&
                partner.GetTagReadonly(LotteryHelper.LOTTERY_EDITION_TAG).GetInt() == drawEdition,
                "guest must move the original unprocessed ticket into the private pocket before settling");
            stage = 3;
            ClickSettlementBedroll();
            return;
        }
        if (room.Session?.Shop.View.Phase != ShopDay.Saved || StoreStation.Instance.dayCounter != LotteryDrawDay + 1) return;
        CheckActorNightQa(LotteryDrawDay);
        Require(LotteryHelper.GetCurrentEdition() == drawEdition + 1 && CoopRun.VerifyCheckpoint(store, LotteryDrawDay + 1),
            "the drawing was not followed by one verified checkpoint and one edition advance");
        RecordDrawHost(actors, "PASS host confirmed draw");
        done = true;
    }

    private static void SeedDrawTicket(string role, GameInventory inventory)
    {
        var item = DirectoryMaster.Item(LotteryTicket);
        Require(item.IsTag(LotteryHelper.LOTTERY_NUMBER_TAG) && item.GetTagReadonly(LotteryHelper.LOTTERY_EDITION_TAG).GetInt() == LotteryHelper.GetCurrentEdition(),
            "native lottery ticket did not initialize for the current edition");
        item.ModifyTag(DrawTicketTag, state => state.Enable().SetString(role));
        GeneralHelper.SetItemOwned(item, true);
        ActorGameplayPlace(inventory, item);
    }

    private static bool HasDrawRole(GameItem item, string role) => item.IsTag(DrawTicketTag) && item.GetTagReadonly(DrawTicketTag).GetString() == role;

    private static GameItem DrawPocketTicket(NativeActorCarry carry, NativeActorRun.Slot actor, string role) =>
        carry.Get(actor, NativeActorInventory.CarrySlot.LeftPocket).childItems.Single(item => HasDrawRole(item, role));

    private static string ReadDrawWinningNumber(GameItem item, string role)
    {
        Require(item.IsTag(LotteryHelper.LOTTERY_WINNING_NUMBER_TAG) && item.IsTag(LotteryHelper.LOTTERY_MATCH_COUNT_TAG),
            $"{role} ticket did not receive the original winning-number and match-count tags");
        string number = item.GetTagReadonly(LotteryHelper.LOTTERY_WINNING_NUMBER_TAG).GetString();
        Require(!string.IsNullOrEmpty(number) && item.GetTagReadonly(LotteryHelper.LOTTERY_MATCH_COUNT_TAG).GetInt() ==
            LotteryHelper.CountMatches(item, number), $"{role} ticket did not retain the original matching result");
        return number;
    }

    private void RecordDrawHost(NativeActorSession actors, string message)
    {
        var host = DrawPocketTicket(actors.Carry, NativeActorRun.Slot.Host, DrawHost);
        var partner = DrawPocketTicket(actors.Carry, NativeActorRun.Slot.Partner, DrawPartner);
        var shared = EmporiumEntry.Instance.GetAllOwnedItems().Single(item => HasDrawRole(item, DrawCounter));
        string number = ReadDrawWinningNumber(host, DrawHost);
        Require(ReadDrawWinningNumber(shared, DrawCounter) == number && ReadDrawWinningNumber(partner, DrawPartner) == number &&
            actors.Store.currentWinningLotteryNumber == number, "tickets did not all receive the same world draw");
        Record(message, $"edition={LotteryHelper.GetCurrentEdition()} winning={number}; original tickets shared, host pocket and partner pocket");
    }

    private void TickLotteryDrawGuest(RoomSelector room)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (link == null || world?.Ready != true || world.ActorCarry == null || QaWaiting(link)) return;
        var pocket = world.ActorCarry.Get(NativeActorRun.Slot.Partner, NativeActorInventory.CarrySlot.LeftPocket);
        if (!lotteryDrawReload && stage == 0)
        {
            drawPartnerTicket = EmporiumEntry.Instance.backInvinvElement.childItems.SingleOrDefault(item => HasDrawRole(item, DrawPartner));
            if (drawPartnerTicket == null || room.Session.Shop.View.Phase != ShopDay.Ready) return;
            var slot = pocket.TryFindOneValidInventorySlot(drawPartnerTicket);
            Require(slot?.IsValid() == true, "partner ticket cannot reach the actual private pocket");
            slot.TryAcceptOnce();
            Require(QaWaiting(link), "private pocket move did not submit an original request");
            stage = 1;
            return;
        }
        if (!lotteryDrawReload && stage == 1)
        {
            Require(QaResult(link) == (ushort)ShopResult.Applied && ReferenceEquals(drawPartnerTicket.parentInventory, pocket),
                "native partner transfer did not put the ticket into the local pocket");
            UnityEngine.Object.FindObjectOfType<StoreBedroll>().GetComponent<Interactable>().OnClick();
            Require(!EndOfDayUIManager.Instance.IsOpen, "guest opened a settlement dialog");
            stage = 2;
            return;
        }
        if (StoreStation.Instance.dayCounter != LotteryDrawDay + 1 || world.HasPendingWork ||
            (!lotteryDrawReload && room.Session.Shop.View.Phase != ShopDay.Saved)) return;
        var ticket = DrawPocketTicket(world.ActorCarry, NativeActorRun.Slot.Partner, DrawPartner);
        string number = ReadDrawWinningNumber(ticket, DrawPartner);
        Require(PlayerStore.Instance.saveSlotId < 0 && world.AuditProjection(out _), "guest created a save or diverged from the lottery projection");
        Record(lotteryDrawReload ? "PASS guest restored draw" : "PASS guest confirmed draw",
            $"winning={number}; original processed ticket retained in the partner's pocket");
        Finish("PASS guest lottery night");
    }
}
#endif
