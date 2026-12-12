#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using HarmonyLib;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool NightEatingQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-night-eating");
    private readonly bool nightEatingReload = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-night-eating-reload");
    private const string NightEatingPerk = "night_eating", NightEatingPill = "QA night eating pill";
    private const string HostSnack = "QA host snack", PartnerSnack = "QA partner snack";
    private const int NightEatingDay = 9, HostEatingBalance = 350, HungryPartnerBalance = -800;
    private GameItem nightEatingPill;
    private int nightEatingRestoredBalance;
    private static int nativeNightMeals;

    private static GameInventory SnackPocket(NativeActorCarry carry, NativeActorRun.Slot role) =>
        carry.Get(role, NativeActorInventory.CarrySlot.LeftPocket);

    private static GameItem FindSnack(GameInventory inventory, string name) =>
        inventory.childItems.SingleOrDefault(item => GeneralHelper.GetCustomName(item) == name);

    private static GameItem SeedSnack(NativeActorCarry carry, NativeActorRun.Slot role, string name)
    {
        var food = DirectoryMaster.Item("processed_meat");
        GeneralHelper.SetItemOwned(food, true);
        GeneralHelper.SetCustomName(food, name);
        Require(StartingPerkContent.GetNightEatingKcal(food) > 0, "original food has no night eating calories");
        ActorGameplayPlace(SnackPocket(carry, role), food);
        return food;
    }

    private void TickNightEatingHost(RoomSelector room)
    {
        var actors = NativeActorSession.Current;
        if (actors is not { Hydrating: false }) return;
        var store = actors.Store;
        if (nightEatingReload)
        {
            if (stage == 1)
            {
                Require(CoopRun.VerifyCheckpoint(store, NightEatingDay + 1) && store.nightEatingBalance == HostEatingBalance &&
                    FindSnack(SnackPocket(actors.Carry, NativeActorRun.Slot.Host), HostSnack)?.unitCount == 1 &&
                    FindSnack(SnackPocket(actors.Carry, NativeActorRun.Slot.Partner), PartnerSnack) == null &&
                    actors.Run.Partner.startingPerks.Any(perk => perk.id == NightEatingPerk),
                    "fresh host loaded the wrong personal carry, perk or native checkpoint");
                nightEatingRestoredBalance = actors.PartnerNightEatingBalance;
                Record("PASS host restored separate eating balances",
                    $"host={store.nightEatingBalance} partner={nightEatingRestoredBalance}");
                nightEatingPill = DirectoryMaster.Item("zerochew");
                PlaceReloadFixture(nightEatingPill, NightEatingPill);
                Require(!StartingPerk.IsNightEating() && !StartingPerkContent.CanTakeZeroChew(nightEatingPill),
                    "native host unexpectedly has access to the partner's perk medication");
                stage = 2;
            }
            if (nightEatingPill.parentInventory != null) return;
            Require(store.nightEatingBalance == HostEatingBalance && actors.PartnerNightEatingBalance == nightEatingRestoredBalance + 600 &&
                nativeNightMeals == 0, "the original pill changed the wrong balance, or the night ran again");
            Record("PASS host confirmed partner pill", $"host={store.nightEatingBalance} partner={actors.PartnerNightEatingBalance}");
            done = true;
            return;
        }
        if (stage == 1)
        {
            if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
                NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
            PrepareSettlementEvening();
            Require(StoreStation.Instance.dayCounter == NightEatingDay && !StartingPerk.IsNightEating(),
                "the isolated checkpoint must start on day nine with no host night eating perk");
            if (!actors.Run.Partner.startingPerks.Any(perk => perk.id == NightEatingPerk))
                actors.Run.Partner.startingPerks.Add(new StartingPerk { id = NightEatingPerk });
            store.nightEatingBalance = HostEatingBalance;
            actors.PartnerNightEatingBalance = HungryPartnerBalance;
            var entry = EmporiumEntry.Instance;
            foreach (var item in entry.GetAllOwnedItems().Concat(actors.Carry.GetAllCarriedItems())
                .Concat(HiddenStashHelper.GetParkedItems()).Distinct())
                if (StartingPerkContent.GetNightEatingKcal(item) > 0) item.EnableTag("IMPORTANT_TAG");
            var hostFood = SeedSnack(actors.Carry, NativeActorRun.Slot.Host, HostSnack);
            var partnerFood = SeedSnack(actors.Carry, NativeActorRun.Slot.Partner, PartnerSnack);
            nightEatingRestoredBalance = -1000 + StartingPerkContent.GetNightEatingKcal(partnerFood);
            using (actors.Enter(NativeActorRun.Slot.Partner))
            {
                var foods = entry.GetAllOwnedItems().Where(item => StartingPerkContent.GetNightEatingKcal(item) > 0).ToArray();
                Require(StartingPerk.IsNightEating() && foods.Length == 1 && ReferenceEquals(foods[0], partnerFood) &&
                    !foods.Contains(hostFood) && StartingPerkContent.GetNightEatingChance(HungryPartnerBalance - 200) == 100,
                    "native night eating must have exactly one eligible item without forcing an RNG result");
            }
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (NativeWorld.Host.QaBedrollBells == 0 || room.Session?.Shop.View.Phase != ShopDay.Ready) return;
            Require(NativeWorld.Host.QaBedrollBells == 1 && !EndOfDayUIManager.Instance.IsOpen,
                "guest should ring once, leaving day confirmation to the host");
            stage = 3;
            ClickSettlementBedroll();
            return;
        }
        if (room.Session?.Shop.View.Phase != ShopDay.Saved || StoreStation.Instance.dayCounter != NightEatingDay + 1) return;
        CheckActorNightQa(NightEatingDay);
        Require(CoopRun.VerifyCheckpoint(store, NightEatingDay + 1) && nativeNightMeals == 1 &&
            store.nightEatingBalance == HostEatingBalance && actors.PartnerNightEatingBalance == nightEatingRestoredBalance &&
            FindSnack(SnackPocket(actors.Carry, NativeActorRun.Slot.Host), HostSnack)?.unitCount == 1 &&
            FindSnack(SnackPocket(actors.Carry, NativeActorRun.Slot.Partner), PartnerSnack) == null,
            "night eating consumed the wrong item, changed the other actor or failed to persist");
        Record("PASS host confirmed separate eating balances",
            $"host={store.nightEatingBalance} partner={actors.PartnerNightEatingBalance}");
        done = true;
    }

    private void TickNightEatingGuest(RoomSelector room)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (link == null || world?.Ready != true || world.ActorCarry == null || world.HasPendingWork || QaWaiting(link)) return;
        var pocket = SnackPocket(world.ActorCarry, NativeActorRun.Slot.Partner);
        if (nightEatingReload)
        {
            if (stage == 0)
            {
                var pill = world.Objects.Values.OfType<GameItem>().SingleOrDefault(item => GeneralHelper.GetCustomName(item) == NightEatingPill);
                if (pill == null) return;
                Require(StoreStation.Instance.dayCounter == NightEatingDay + 1 && PlayerStore.Instance.saveSlotId < 0 &&
                    StartingPerk.IsNightEating() && FindSnack(pocket, PartnerSnack) == null &&
                    pill.MayActivateSlotItem() && pill.CanActivateSlotItem(), "guest did not restore the perk, consumed snack or original pill interaction");
                nightEatingPill = pill;
                pill.ActivateSlotItem();
                Require(QaWaiting(link), "original pill action did not submit an authenticated request");
                stage = 1;
                return;
            }
            Require(QaResult(link) == (ushort)ShopResult.Applied && nightEatingPill.parentInventory == null &&
                PlayerStore.Instance.saveSlotId < 0, "the original pill was not consumed once by the guest");
            Finish("PASS guest original pill after reload");
            return;
        }
        if (stage == 0)
        {
            if (FindSnack(pocket, PartnerSnack) == null || room.Session.Shop.View.Phase != ShopDay.Ready) return;
            Require(StartingPerk.IsNightEating(), "the guest did not see its own night eating perk");
            UnityEngine.Object.FindObjectOfType<StoreBedroll>().GetComponent<Interactable>().OnClick();
            Require(!EndOfDayUIManager.Instance.IsOpen, "guest opened the original day confirmation");
            stage = 1;
            return;
        }
        if (StoreStation.Instance.dayCounter != NightEatingDay + 1 || room.Session.Shop.View.Phase != ShopDay.Saved) return;
        Require(FindSnack(pocket, PartnerSnack) == null && StartingPerk.IsNightEating() && PlayerStore.Instance.saveSlotId < 0,
            "the guest did not project personal night eating or wrote a save");
        Finish("PASS guest original personal night meal");
    }

    [HarmonyPatch(typeof(NightLog), nameof(NightLog.NightEating))]
    private static class NightEatingOriginal
    {
        private static bool Prepare() => NightEatingQa;
        private static void Postfix(bool __runOriginal)
        {
            if (!__runOriginal) return;
            Require(NativeActorSession.Current?.Run.CurrentActor == NativeActorRun.Slot.Partner,
                "night eating reported a meal for the wrong actor");
            nativeNightMeals++;
        }
    }
}
#endif
