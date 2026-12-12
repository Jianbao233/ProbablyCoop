#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using ProbablyCoop.Core;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool RoomClosureQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-room-closure");
    private readonly bool roomClosureRejoin = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-room-closure-rejoin");
    private readonly bool roomClosureRestart = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-room-closure-restart");
    private const int UnsavedCash = 17;
    private string roomClosureAddress;

    private void TickRoomClosureHost(RoomSelector room, CoopPanel panel)
    {
        var store = PlayerStore.Instance;
        if (roomClosureRestart)
        {
            Require(StoreStation.Instance.dayCounter == FixtureDay && store.playerCash == FixtureCash &&
                CoopRun.VerifyCheckpoint(store, FixtureDay), "a fresh host did not restore the last confirmed save");
            Record("PASS host checkpoint after disable", $"day={FixtureDay} cash={FixtureCash}; unsaved change absent");
            done = true;
            return;
        }
        if (stage == 1)
        {
            if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
                NativeWorld.Host?.PartnerSetupRequiredForQa != false) return;
            Require(StoreStation.Instance.dayCounter == FixtureDay && store.playerCash == FixtureCash,
                "unexpected close-room fixture");
            roomClosureAddress = room.Ipv4HostEndpoint?.Address.ToString();
            Require(!string.IsNullOrEmpty(roomClosureAddress), "close-room test needs a native IPv4 room");
            AdvCalendarUIManager.Instance?.CloseUI();
            store.ModCash(UnsavedCash, playSound: false);
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (ModHelper.ReadModDataFileText("probably_coop", "qa-close-confirm.txt") != reloadQaRoom) return;
            var session = room.Session;
            panel.QaConfirmRoomClosure(false);
            Require(ReferenceEquals(room.Session, session) && session.State == LinkState.Connected,
                "cancelling the native confirmation closed the room");
            Record("PASS host cancelled room closure", "original No button kept the same connection");
            panel.QaConfirmRoomClosure(true);
            Require(!room.HasLobby && room.Session == null && store.playerCash == FixtureCash + UnsavedCash,
                "closing the room replaced or changed the host shop");
            Record("PASS host closed original room", "original Yes button closed the room and left the unsaved shop playable");
            stage = 3;
            return;
        }
        if (stage == 3)
        {
            if (ModHelper.ReadModDataFileText("probably_coop", "qa-room-reopen.txt") != reloadQaRoom) return;
            var world = NativeWorld.Host;
            Require(NativeActorSession.Current is { Faulted: false, Terminal: false } &&
                world != null && !world.PartnerHasHand && !world.RemotePhoneOwned && world.TripReady == 0,
                "room closure retained partner interaction state");
            room.CreateLan(roomClosureAddress);
            Require(room.IsHost && room.Code.Length > 0 && room.Code != reloadQaRoom, "the live host shop could not create a new room");
            ModHelper.WriteModDataFileText("probably_coop", "qa-reopened-room.txt", room.Code);
            stage = 4;
            return;
        }
        if (ModHelper.ReadModDataFileText("probably_coop", "qa-disable-confirm.txt") != room.Code) return;
        Require(room.Session?.State == LinkState.Connected && room.Session.Native.FullRevision != 0 &&
            store.playerCash == FixtureCash + UnsavedCash && !QaStopping, "disable must run on the live, unsaved host");
        var mod = ModLoader.Mods.Single(entry => entry.Manifest.ID == "probably_coop" && entry.IsEnabled);
        Require(mod.Instance is ModEntry, "running native mod instance missing");
        Record("PASS invoking cooperative disable", "real OnDisable callback with a connected guest and no save request");
        done = true;
        mod.Instance.OnDisable();
    }

    private void TickRoomClosureGuest(RoomSelector room, double now)
    {
        if (NativeWorld.Guest?.Ready != true || room.Session?.State != LinkState.Connected ||
            PlayerStore.Instance.playerCash != FixtureCash + UnsavedCash) return;
        Require(StoreStation.Instance.dayCounter == FixtureDay && PlayerStore.Instance.saveSlotId < 0,
            "guest closure fixture entered the wrong shop");
        Require(NativeWorld.Guest.AuditProjection(out string detail), detail);
        Record(roomClosureRejoin ? "PASS guest entered reopened room" : "PASS guest ready for room closure",
            "original guest shop projected the unsaved host cash");
        // The existing verifier checks menu, pointer, and room teardown after
        // the host closes its room or exits through the native disable callback.
        leaveRoomDeadline = now + 60;
    }
}
#endif
