using System;
using System.Globalization;
using ProbablyCoop.Core;
using Steamworks;
using UnityEngine;

namespace ProbablyCoop;

// Exercises real matchmaking with one licensed Steam session. Peer transport
// and friend presence require a distinct player and are outside this test.
internal sealed class SteamLobbyQa
{
    internal static bool Enabled { get; private set; }
    private float deadline;
    private ulong previousLobby;
    private int acknowledged;
    private bool finished;

    internal static SteamLobbyQa Create()
    {
        var args = Environment.GetCommandLineArgs();
        if (!NativeQaDisplay.IsProduct("Host") || !Application.isBatchMode ||
            Array.IndexOf(args, "--probably-coop-qa-steam-lobby") < 0 ||
            Array.IndexOf(args, "--probably-coop-local") >= 0) return null;
        Enabled = true;
        AudioListener.volume = 0;
        AudioListener.pause = true;
        return new SteamLobbyQa();
    }

    internal void Tick(RoomSelector room)
    {
        if (finished) return;
        try
        {
            float now = Time.realtimeSinceStartup;
            if (deadline == 0)
            {
                deadline = now + 30;
                room.Create();
                return;
            }

            if (room.Busy && now < deadline) return;
            if (!room.HasLobby || !room.IsHost || !room.AcceptingJoins || room.FriendsCanJoin ||
                room.Transport != RoomSelector.TransportKind.Steam || room.Session.State != LinkState.Waiting ||
                !RoomCode.TryDecode(room.Code, out ulong id) || id == previousLobby)
                throw new InvalidOperationException("Expected a new Steam host lobby, got " + room.Status + " " + room.Detail);

            var lobby = new CSteamID(id);
            var owner = SteamUser.GetSteamID();
            if (SteamMatchmaking.GetLobbyOwner(lobby) != owner || SteamMatchmaking.GetNumLobbyMembers(lobby) != 1 ||
                SteamMatchmaking.GetLobbyMemberLimit(lobby) != 2 ||
                SteamMatchmaking.GetLobbyData(lobby, "probably_coop_p2p_host") != owner.m_SteamID.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Steam lobby owner, capacity or transport metadata differ");

            room.SetAcceptingJoins(false);
            if (room.AcceptingJoins) throw new InvalidOperationException("Steam host did not close admission");
            room.SetAcceptingJoins(true);
            if (!room.AcceptingJoins) throw new InvalidOperationException("Steam host did not reopen admission");
            room.Leave();
            if (room.HasLobby || room.Busy || room.Session != null || room.Code.Length != 0)
                throw new InvalidOperationException("Steam room left session state behind");
            previousLobby = id;
            deadline = 0;
            if (++acknowledged < 2) return;
            Debug.Log("[probably_coop QA] PASS Steam lobby created, checked and left twice without publishing friend presence");
            finished = true;
            Application.Quit(0);
        }
        catch (Exception error)
        {
            finished = true;
            room.Leave();
            Debug.LogError("[probably_coop QA] FAIL Steam lobby: " + error.Message);
            Application.Quit(1);
        }
    }
}
