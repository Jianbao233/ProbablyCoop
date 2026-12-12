#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private readonly bool keycardAudioQa =
        Array.IndexOf(Environment.GetCommandLineArgs(), "--probably-coop-qa-keycard-audio") >= 0;
    private readonly bool keycardGuestRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-keycard-rejoined");
    private const string KeycardBoxName = "QA card box";
    private const string WrongKeycardName = "QA wrong card";
    private const string CorrectKeycardName = "QA correct card";
    private const string KeycardPouchName = "QA locked pouch";
    private const string KeycardContentName = "QA locked water";
    private const string KeycardRejoinAck = "qa-keycard-rejoin.txt";
    private GameItem keycardBox, wrongKeycard, correctKeycard, keycardPouch, keycardContent;
    private int keycardStage;
    private bool keycardSelected;

    private void TickKeycardAudioHost(RoomSelector room, double now)
    {
        if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
            NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
        if (stage == 1)
        {
            AdvCalendarUIManager.Instance?.CloseUI();
            keycardBox = DirectoryMaster.Item("med_box");
            keycardContent = DirectoryMaster.Item("small_bottled_water");
            keycardPouch = DirectoryMaster.Item("fanny_pack");
            GeneralHelper.SetItemOwned(keycardContent, true);
            GeneralHelper.SetItemOwned(keycardPouch, true);
            GeneralHelper.SetCustomName(keycardPouch, KeycardPouchName);
            GeneralHelper.SetCustomName(keycardContent, KeycardContentName);
            ActorGameplayPlace((GameInventory)keycardPouch.contentWindow.child, keycardContent);
            ActorGameplayPlace((GameInventory)keycardBox.contentWindow.child, keycardPouch);
            LockHelper.LockUpContainer(keycardBox);
            wrongKeycard = DirectoryMaster.Item("sec_keycard");
            correctKeycard = DirectoryMaster.Item("med_keycard");
            PlaceReloadFixture(keycardBox, KeycardBoxName + " preparing");
            PlaceReloadFixture(wrongKeycard, WrongKeycardName);
            PlaceReloadFixture(correctKeycard, CorrectKeycardName);
            next = now + 5;
            stage = 2;
        }
        if (stage == 2 && now >= next)
        {
            Require(wrongKeycard.CanTarget(keycardBox), "native wrong card cannot reach the crate");
            wrongKeycard.Target(keycardBox);
            Require(LockHelper.IsCurrentlyLocked(keycardBox) && wrongKeycard.parentInventory != null,
                "host wrong card altered the locked crate");
            GeneralHelper.SetCustomName(keycardBox, KeycardBoxName);
            stage = 3;
        }
        if (stage == 3 && !LockHelper.IsCurrentlyLocked(keycardBox))
        {
            Require(wrongKeycard.parentInventory != null && correctKeycard.parentInventory == null,
                "card usage was incorrect on the authority");
            Record("PASS host native keycard", "wrong card retained; correct card consumed and real crate opened");
            stage = 4;
        }
        if (stage != 4 || ModHelper.ReadModDataFileText("probably_coop", KeycardRejoinAck) != reloadQaRoom) return;
        Require(!LockHelper.IsCurrentlyLocked(keycardBox) && correctKeycard.parentInventory == null &&
            ReferenceEquals(keycardPouch.parentInventory, keycardBox.contentWindow.child) &&
            ReferenceEquals(keycardContent.parentInventory, EmporiumEntry.Instance.backInvinvElement) && keycardContent.unitCount == 1,
            "authority lost the unlocked crate or moved item");
        Record("PASS host unlocked state after rejoin", $"entity={NativeWorld.Host.PointerIdentity(keycardContent)}");
        done = true;
    }

    private void TickKeycardAudioGuest(RoomSelector room, double now)
    {
        Require(now - started < 115, "guest keycard audio did not complete");
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        if (world?.Ready != true || link == null || world.HasPendingWork || QaWaiting(link) || keycardStage == 4) return;
        Require(EmporiumOption.Instance.masterVolume == 0 && AudioListener.volume == 0,
            "keycard tests require zero global output");
        var stock = world.Objects.Values.OfType<GameItem>().ToArray();
        var box = stock.FirstOrDefault(item => GeneralHelper.GetCustomName(item) == KeycardBoxName);
        if (box == null) return;
        var wrong = stock.FirstOrDefault(item => GeneralHelper.GetCustomName(item) == WrongKeycardName);
        var correct = stock.FirstOrDefault(item => GeneralHelper.GetCustomName(item) == CorrectKeycardName);
        var pouch = stock.SingleOrDefault(item => GeneralHelper.GetCustomName(item) == KeycardPouchName);
        var content = stock.SingleOrDefault(item => GeneralHelper.GetCustomName(item) == KeycardContentName);
        Require(pouch != null && content != null, "guest lost the nested keycard fixtures");
        if (keycardGuestRejoined)
        {
            Require(!NativeContainerAccess.IsSealed(box) && wrong != null && correct == null &&
                ReferenceEquals(pouch.parentInventory, box.contentWindow.child) &&
                ReferenceEquals(content.parentInventory, EmporiumEntry.Instance.backInvinvElement) && content.unitCount == 1 &&
                world.QaKeycardAccepted == 0 && world.QaKeycardRejected == 0 && PlayerStore.Instance.saveSlotId < 0,
                "rejoin lost the unlock or replayed an obsolete keycard sound");
            Record("PASS guest rejoined unlocked crate", $"entity={world.PointerIdentity(content)}");
            keycardStage = 4;
            return;
        }
        if (keycardStage == 3)
        {
            Require(QaResult(link) == (ushort)ShopResult.Applied && content.unitCount == 1 &&
                ReferenceEquals(content.parentInventory, EmporiumEntry.Instance.backInvinvElement),
                "guest did not retrieve the same nested item after unlocking");
            Record("PASS guest retrieved unlocked item", $"entity={world.PointerIdentity(content)}");
            keycardStage = 4;
            return;
        }
        if (keycardStage == 2)
        {
            if (correct != null || NativeContainerAccess.IsSealed(box) || world.QaKeycardAccepted == 0) return;
            box.contentWindow.Show();
            pouch.contentWindow.Show();
            Require(wrong != null && world.QaKeycardAccepted == 1 && world.QaKeycardRejected == 1 &&
                box.contentWindow.IsVisible() && pouch.contentWindow.IsVisible() && content.MayRemove() && content.MaxNumRemove() > 0 &&
                ReferenceEquals(content.parentInventory, pouch.contentWindow.child),
                "guest did not get one open sound, one rejection and the unlocked contents");
            var slot = EmporiumEntry.Instance.backInvinvElement.TryFindOneValidInventorySlot(content);
            Require(slot?.IsValid() == true && slot.targetItem == null, "no free counter slot for the unlocked item");
            slot.TryAcceptOnce();
            Require(QaWaiting(link), "taking the unlocked item did not send a guest transfer");
            Record("PASS guest native keycard audio", "one rejection, one unlock and the original nested windows opened");
            keycardStage = 3;
            return;
        }
        if (keycardStage == 0)
            Require(world.QaKeycardRejected == 0, "the guest heard the host player's rejected card");
        else if (world.QaKeycardRejected == 0) return;
        Require(NativeContainerAccess.IsSealed(box) && wrong != null && correct != null,
            "a wrong card or projection unsealed the crate or consumed a card");
        var card = keycardStage == 0 ? wrong : correct;
        if (!keycardSelected)
        {
            box.contentWindow.Show();
            pouch.contentWindow.Show();
            Require(!box.contentWindow.IsVisible() && !pouch.contentWindow.IsVisible() &&
                !content.MayRemove() && content.MaxNumRemove() == 0 &&
                ReferenceEquals(content.parentInventory, pouch.contentWindow.child),
                "guest could open or take an item inside the sealed crate");
            if (keycardStage == 0) Record("PASS guest sealed nested crate", "both native windows refused to open and the original item allowed no removal");
            ItemSelectHandler.current.TrySelectItem(card);
            keycardSelected = true;
            return;
        }
        if (!card.MayTarget(box) || !card.CanTarget(box)) return;
        card.Target(box);
        ItemSelectHandler.current.EndSelect();
        keycardSelected = false;
        keycardStage++;
    }
}
#endif
