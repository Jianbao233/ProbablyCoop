#if PROBABLY_COOP_GRID_QA
using System;
using System.Linq;
using HarmonyLib;
using ProbablyCoop.Core;
using UnityEngine;

namespace ProbablyCoop;

internal sealed partial class NativeBackgroundQa
{
    private static readonly bool CassettePlaybackQa = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-cassette-playback");
    private readonly bool cassetteGuestRejoined = Environment.GetCommandLineArgs().Contains("--probably-coop-qa-cassette-rejoined");
    private const string CassetteRejoinAck = "qa-cassette-rejoin.txt";
    private static readonly string[] CassetteFixtureIds = { "cassette1", "cassette2", "cassette3" };
    private static readonly string[] CassetteFixtureTracks = { "track1", "track2", "track3" };
    private static int cassettePlays, cassettePauses, cassetteResumes, cassetteStops;
    private GameItem cassetteMovedTape;
    private int cassetteHostPlayBaseline, cassetteGuestPlayCount;

    private static int CassetteState(GameItem deck) => deck.GetTagReadonly(MachineCassettePlayer.CASETTE_PLAYER_STATE_INT).GetInt();

    private static GameGridInventory CassetteStorage(GameItem deck) =>
        (GameGridInventory)MachineHelper.GetBodyStorage(deck, 0);

    private static void SelectCassetteControl(GameItem deck, string row, int index)
    {
        var stack = (MachineryStack)((MachineryPanelRow)deck.contentWindow.childElement).GetPanel(row).content;
        var button = (MachineryButton)stack.elements[index];
        Require(!button.isDisabled && !button.isHidden, "original cassette control unavailable");
        button.Select();
    }

    private static void RequireCassetteState(GameItem deck, int expectedState, string track, float volume)
    {
        var music = AudioManager.Instance;
        Require(EmporiumOption.Instance.masterVolume == 0 && AudioListener.volume == 0,
            "cassette tests require zero global output");
        Require(CassetteState(deck) == expectedState && Mathf.Approximately(EmporiumOption.Instance.musicVolume, volume) &&
            Mathf.Approximately(music.audioSourceMusic.volume, volume),
            $"unexpected local cassette state or volume: state={CassetteState(deck)} option={EmporiumOption.Instance.musicVolume} source={music.audioSourceMusic.volume}");
        if (track == null) return;
        Require(deck.GetTagReadonly(MachineCassettePlayer.CURRENT_PLAYING_TRACK_ID_TAG).GetString() == track &&
            music.audioSourceMusic.clip != null && music.audioSourceMusic.clip == music.audioDirectory.GetAudioClip(track),
            "the native music source did not receive the selected cassette clip: " + track);
    }

    private void TickCassettePlaybackHost(RoomSelector room)
    {
        var deck = EmporiumEntry.Instance.cassettePlayer;
        var playing = MachineCassettePlayer.GetCassetteInventory();
        if (room.Session?.State != LinkState.Connected || room.Session.Native.FullRevision == 0 ||
            NativeWorld.Host?.PartnerSetupRequiredForQa != false || deck == null || playing == null) return;
        if (stage == 1)
        {
            if (CassetteState(deck) != 0) SelectCassetteControl(deck, "controls", 2);
            var storage = CassetteStorage(deck);
            foreach (var previous in playing.childItems.ToArray()) ActorGameplayPlace(storage, previous);
            foreach (string id in CassetteFixtureIds)
            {
                var tape = DirectoryMaster.Item(id);
                GeneralHelper.SetItemOwned(tape, true);
                ActorGameplayPlace(playing, tape);
            }
            cassetteMovedTape = playing.childItems.Single(tape => tape.identifier == CassetteFixtureIds[0]);
            Require(MachineCassettePlayer.GetTrackListFromCassette(playing).SequenceEqual(CassetteFixtureTracks),
                "native deck did not receive the three original tapes in order");
            cassetteHostPlayBaseline = cassettePlays;
            SelectCassetteControl(deck, "controls", 1);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[0], 0);
            Record("PASS host started local cassette", "first original track on the native audio source with global output at zero");
            stage = 2;
            return;
        }
        if (stage == 2)
        {
            if (!ReferenceEquals(cassetteMovedTape.parentInventory, CassetteStorage(deck))) return;
            RequireCassetteState(deck, 1, CassetteFixtureTracks[1], 0);
            Require(cassettePlays == cassetteHostPlayBaseline + 2 &&
                MachineCassettePlayer.GetTrackListFromCassette(playing).SequenceEqual(CassetteFixtureTracks.Skip(1)),
                "host played extra tracks or failed to update the shared playlist after the guest removed a tape");
            Record("PASS host cassette followed shared tape move", $"moved={NativeWorld.Host.PointerIdentity(cassetteMovedTape)} nativePlays=2 volume=0");
            stage = 3;
            return;
        }
        if (ModHelper.ReadModDataFileText("probably_coop", CassetteRejoinAck) != reloadQaRoom) return;
        RequireCassetteState(deck, 1, CassetteFixtureTracks[1], 0);
        Require(cassettePlays == cassetteHostPlayBaseline + 2 && ReferenceEquals(cassetteMovedTape.parentInventory, CassetteStorage(deck)),
            "guest reconnection repeated the host playback or restored the moved tape");
        Record("PASS host cassette unchanged by guest controls and reconnect", "host retained the second original clip and zero music gain");
        done = true;
    }

    private void TickCassettePlaybackGuest(RoomSelector room)
    {
        var world = NativeWorld.Guest;
        var link = room.Session?.Native;
        var deck = EmporiumEntry.Instance?.cassettePlayer;
        if (link == null || world?.Ready != true || !NativeLocalCassette.IsDeck(deck) || world.HasPendingWork || QaWaiting(link)) return;
        var playing = MachineCassettePlayer.GetCassetteInventory();
        Require(playing != null && MachineCassettePlayer.GetDeckOwner(playing) == deck, "guest native cassette inventory has no deck owner");
        var tracks = MachineCassettePlayer.GetTrackListFromCassette(playing);
        var storage = CassetteStorage(deck);
        if (stage == 2) return;
        if (cassetteGuestRejoined)
        {
            if (!tracks.SequenceEqual(CassetteFixtureTracks.Skip(1))) return;
            Require(storage.childItems.Any(tape => tape.identifier == CassetteFixtureIds[0]) && PlayerStore.Instance.saveSlotId < 0 &&
                CassetteState(deck) == 0, "guest rejoin lost the shared tape move or inherited host playback");
            SelectCassetteControl(deck, "controls", 1);
            SelectCassetteControl(deck, "controls", 3);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[2], 0);
            Require(!QaWaiting(link), "starting a different clip after rejoin sent a shared operation");
            Record("PASS guest rejoined cassette", "updated playlist and moved tape restored; third track played independently");
            stage = 2;
            return;
        }
        if (stage == 0)
        {
            if (!tracks.SequenceEqual(CassetteFixtureTracks)) return;
            RequireCassetteState(deck, 0, null, 0);
            int played = cassettePlays, paused = cassettePauses, resumed = cassetteResumes;
            SelectCassetteControl(deck, "controls", 1);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[0], 0);
            SelectCassetteControl(deck, "controls", 3);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[1], 0);
            SelectCassetteControl(deck, "controls", 0);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[0], 0);
            SelectCassetteControl(deck, "controls", 3);
            SelectCassetteControl(deck, "controls", 1);
            RequireCassetteState(deck, 2, CassetteFixtureTracks[1], 0);
            SelectCassetteControl(deck, "controls", 1);
            SelectCassetteControl(deck, "volume", 2);
            RequireCassetteState(deck, 1, CassetteFixtureTracks[1], 0.05f);
            Require(cassettePlays == played + 4 && cassettePauses == paused + 1 && cassetteResumes == resumed + 1 && !QaWaiting(link),
                "guest cassette controls did not execute the original local audio methods");
            cassetteGuestPlayCount = cassettePlays;
            Record("PASS guest local cassette controls", "played a separate clip, changed tracks, paused, resumed and adjusted local gain at zero output");
            cassetteMovedTape = playing.childItems.Single(tape => tape.identifier == CassetteFixtureIds[0]);
            var destination = storage.TryFindOneValidInventorySlot(cassetteMovedTape);
            Require(destination?.IsValid() == true && destination.targetItem == null, "original cassette storage has no empty slot");
            destination.TryAcceptOnce();
            Require(QaWaiting(link), "physical tape move did not go through the shared shop");
            stage = 1;
            return;
        }
        Require(QaResult(link) == (ushort)ShopResult.Applied && ReferenceEquals(cassetteMovedTape.parentInventory, storage) &&
            tracks.SequenceEqual(CassetteFixtureTracks.Skip(1)) && cassettePlays == cassetteGuestPlayCount,
            "the guest lost the confirmed playlist or restarted its unaffected track");
        RequireCassetteState(deck, 1, CassetteFixtureTracks[1], 0.05f);
        int stopped = cassetteStops;
        SelectCassetteControl(deck, "controls", 2);
        SelectCassetteControl(deck, "volume", 0);
        RequireCassetteState(deck, 0, null, 0);
        Require(cassetteStops == stopped + 1 && !QaWaiting(link), "stopping local audio sent a shared operation");
        Record("PASS guest moved shared cassette", $"moved={world.PointerIdentity(cassetteMovedTape)} playlist updated and guest stopped locally");
        stage = 2;
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.PlayMusic))]
    private static class CassetteOriginalPlay
    {
        private static bool Prepare() => CassettePlaybackQa;
        private static void Postfix(bool __runOriginal) { if (__runOriginal) cassettePlays++; }
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.PauseMusic))]
    private static class CassetteOriginalPause
    {
        private static bool Prepare() => CassettePlaybackQa;
        private static void Postfix(bool __runOriginal) { if (__runOriginal) cassettePauses++; }
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.UnpauseMusic))]
    private static class CassetteOriginalResume
    {
        private static bool Prepare() => CassettePlaybackQa;
        private static void Postfix(bool __runOriginal) { if (__runOriginal) cassetteResumes++; }
    }

    [HarmonyPatch(typeof(AudioManager), nameof(AudioManager.StopMusic))]
    private static class CassetteOriginalStop
    {
        private static bool Prepare() => CassettePlaybackQa;
        private static void Postfix(bool __runOriginal) { if (__runOriginal) cassetteStops++; }
    }
}
#endif
