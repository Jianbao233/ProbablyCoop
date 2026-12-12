#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool HiddenStashQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-hidden-stash");
    private readonly bool stashQaReload = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-hidden-stash-reload");
    private const string StashSite = AfterhourLocation.DUMPING_GROUND;
    private const string StashScrap = "QA hidden stash scrap";
    private static readonly string[] StashLoot = { "energy_credit", "module_programmer", "processed_meat", "water_ration_small" };
    private GameItem stashQaObject;
    private bool stashQaSelected;
    private int stashQaRepairs;
    private double stashQaOpenDeadline;

    private static bool HasStashLoot(GameItem stash) =>
        ((GameInventory)stash.contentWindow.child).childItems.Select(item => item.identifier)
            .OrderBy(id => id).SequenceEqual(StashLoot);

    private static bool HasRestoredStashLoot(GameItem stash) =>
        HiddenStashHelper.IsRepaired(stash) && stash.IsTag(HiddenStashHelper.LOOTED_TAG) && HasStashLoot(stash);

    private void TickHiddenStashHost(RoomSelector room)
    {
        var world = NativeWorld.Host;
        var store = PlayerStore.Instance;
        if (world?.IndependentTravel != true || room.Session?.State != LinkState.Connected ||
            room.Session.Native.FullRevision == 0 || world.PartnerSetupRequiredForQa) return;
        if (stage == 1)
        {
            PrepareSettlementEvening();
            store.isAfterhoursIntroduced = true;
            store.visitLeftTonight = 1;
            if (stashQaReload)
            {
                Require(store.dumpingGroundStashFound && CoopRun.VerifyCheckpoint(store, 10), "day-ten stash checkpoint not restored");
            }
            else Require(!store.dumpingGroundStashFound && HiddenStashHelper.Discover(), "fixture needs an undiscovered native stash");
            stashQaObject = HiddenStashHelper.GetParkedItems().Single(HiddenStashHelper.IsStash);
            if (stashQaReload)
            {
                Require(HasRestoredStashLoot(stashQaObject), "restored checkpoint omitted the stash repair or contents");
                Record("PASS host restored parked stash", "repair count, reward flag and four contents survived a native restart");
            }
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (world.QaOtherTravelLocation != StashSite) return;
            var ground = world.QaExpeditionGround(StashSite);
            if (stashQaReload)
            {
                Require(ReferenceEquals(stashQaObject.parentInventory, ground) && HasRestoredStashLoot(stashQaObject),
                    "returning to the landfill created a different stash");
                stage = 4;
                return;
            }
            for (int i = 0; i < HiddenStashHelper.REPAIR_SCRAP_NEEDED; i++)
            {
                var scrap = DirectoryMaster.Item("scrap_metal");
                GeneralHelper.SetItemOwned(scrap, true);
                GeneralHelper.SetCustomName(scrap, StashScrap);
                ActorGameplayPlace(ground, scrap);
            }
            stage = 3;
            return;
        }
        if (stage == 3)
        {
            if (world.QaOtherTravelLocation != StashSite || !HasStashLoot(stashQaObject)) return;
            Require(!MapUIManager.Instance.IsOutside && !stashQaObject.contentWindow.IsVisible() &&
                ReferenceEquals(stashQaObject.parentInventory, world.QaExpeditionGround(StashSite)),
                "guest's first open should add loot at its site without opening the host's panel");
            Record("PASS host original stash contents", "the first guest open placed all four native rewards on the authority");
            stage = 4;
            return;
        }
        if (stage == 4)
        {
            if (world.QaOtherTravelLocation.Length != 0) return;
            Require(ReferenceEquals(stashQaObject.parentInventory, EmporiumEntry.Instance.stashHolderElement) &&
                HiddenStashHelper.GetParkedItems().Count(HiddenStashHelper.IsStash) == 1 && HasStashLoot(stashQaObject),
                "last return lost the repaired stash or one of its rewards");
            if (stashQaReload)
            {
                Record("PASS host parked restored stash again", "the original repaired stash came back unchanged");
                done = true;
                return;
            }
            ClickSettlementBedroll();
            stage = 5;
            return;
        }
        if (room.Session.Shop.View.Phase != ShopDay.Saved || StoreStation.Instance.dayCounter != 10) return;
        CheckActorNightQa(9);
        Require(CoopRun.VerifyCheckpoint(store, 10) && HasStashLoot(stashQaObject), "day ten did not retain the real stash");
        Record("PASS host saved repaired stash", "one copy of the original stash and four rewards after the last visitor left");
        done = true;
    }

    private void TickHiddenStashGuest(RoomSelector room, double now)
    {
        Require(now - started < 100, "guest original hidden stash failed to finish");
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (world?.IndependentTravel != true || !world.Ready || world.HasPendingWork || link == null || QaWaiting(link)) return;
        var entry = EmporiumEntry.Instance;
        var map = MapUIManager.Instance;
        if (stage == 0)
        {
            if (PlayerStore.Instance.storeState != PlayerStore.StoreState.CLOSED ||
                !PlayerStore.Instance.isAfterhoursIntroduced || PlayerStore.Instance.visitLeftTonight != 1) return;
            map.Travel(AfterhourLocation.Get(StashSite));
            stage = 1;
            return;
        }
        if (stage == 4)
        {
            if (map.IsOutside || StoreStation.Instance.dayCounter != 10 ||
                !stashQaReload && room.Session.Shop.View.Phase != ShopDay.Saved) return;
            Require(PlayerStore.Instance.saveSlotId < 0, "guest created a native save while the host settled");
            Finish(stashQaReload ? "PASS guest returned after restored stash" : "PASS guest hidden stash return");
            return;
        }
        if (map.Current?.Id != StashSite) return;
        var stash = entry.afterhourInventory.childItems.SingleOrDefault(HiddenStashHelper.IsStash);
        if (stash == null) return;
        if (stage == 1)
        {
            if (stashQaReload)
            {
                Require(HasRestoredStashLoot(stash), "guest rejoin lost the repair, reward flag or one of the original items");
                stash.contentWindow.Show();
                Require(stash.contentWindow.IsVisible() && !QaWaiting(link) && HasRestoredStashLoot(stash),
                    "reopening an already looted stash submitted a second activation");
                map.Return();
                Require(!GenericConfirmationUIManager.Instance.panel.activeSelf, "restored stash triggered a loose item warning");
                stage = 4;
                return;
            }
            Require(HiddenStashHelper.GetRepairs(stash) == 0 && !stash.MayRemove(), "original unrepaired stash state missing");
            stash.contentWindow.Show();
            Require(!stash.contentWindow.IsVisible(), "guest could open the original unrepaired hidden stash");
            Record("PASS guest stash remains locked", "the original window refused to open before any repairs");
            stage = 2;
        }
        if (stage == 2)
        {
            if (HiddenStashHelper.GetRepairs(stash) != stashQaRepairs) return;
            if (stashQaRepairs == HiddenStashHelper.REPAIR_SCRAP_NEEDED)
            {
                Require(!stash.IsTag(HiddenStashHelper.LOOTED_TAG), "repairs dispensed loot before the first open");
                stash.contentWindow.Show();
                Require(stash.contentWindow.IsVisible(), "guest could not open the repaired original stash");
                stage = 3;
                stashQaOpenDeadline = now + 15;
                return;
            }
            var scrap = entry.afterhourInventory.childItems.FirstOrDefault(item => GeneralHelper.GetCustomName(item) == StashScrap);
            if (scrap == null) return;
            if (!stashQaSelected)
            {
                ItemSelectHandler.current.TrySelectItem(scrap);
                stashQaSelected = true;
                return;
            }
            if (!scrap.MayTarget(stash) || !scrap.CanTarget(stash)) return;
            scrap.Target(stash);
            ItemSelectHandler.current.EndSelect();
            Require(QaWaiting(link), "native repair did not issue a guest operation");
            stashQaSelected = false;
            stashQaRepairs++;
            return;
        }
        if (!HasStashLoot(stash))
        {
            if (now >= stashQaOpenDeadline)
                throw new InvalidOperationException("guest first-open result=" + QaResult(link) +
                    " looted=" + stash.IsTag(HiddenStashHelper.LOOTED_TAG) + " contents=" +
                    string.Join(",", ((GameInventory)stash.contentWindow.child).childItems.Select(item => item.identifier)));
            return;
        }
        Require(stash.IsTag(HiddenStashHelper.LOOTED_TAG), "the original reward flag was not synchronized");
        stash.contentWindow.Hide();
        stash.contentWindow.Show();
        Require(HasStashLoot(stash), "opening the stash twice duplicated or removed the original rewards");
        map.Return();
        Require(!GenericConfirmationUIManager.Instance.panel.activeSelf, "a stash with no loose items opened a leave warning");
        Record("PASS guest opened and left the original stash", "repaired with four scrap; original first-open contents appeared once");
        stage = 4;
    }
}
#endif
