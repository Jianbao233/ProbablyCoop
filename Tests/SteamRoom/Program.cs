using ProbablyCoop;
using ProbablyCoop.Core;
using Steamworks;

var hostId = new CSteamID(1);
var guestId = new CSteamID(2);
var outsiderId = new CSteamID(3);
var lobby = SteamMatchmaking.Lobby;
var build = new byte[Wire.FingerprintSize];

SteamUser.Current = hostId;
using var host = new SteamRoom(build);
host.Create();
CallResult<LobbyCreated_t>.Complete(new(EResult.k_EResultOK, lobby.m_SteamID));
Check(host.IsHost && host.FriendsCanJoin && RoomCode.TryDecode(host.Code, out ulong code) && code == lobby.m_SteamID,
    "host publishes a valid room and friend-join string");

SteamUser.Current = guestId;
using var guest = new SteamRoom(build);
using var inbox = new SteamJoinInbox();
inbox.Listen(Array.Empty<string>());
Callback<GameRichPresenceJoinRequested_t>.Deliver(new(SteamFriends.JoinString));
Check(inbox.TryTake(out var friendLobby) && friendLobby == lobby, "friend-join passes the expected lobby to the guest");
Join();
SteamUser.Current = hostId;
Callback<P2PSessionRequest_t>.Deliver(new(outsiderId));
Check(SteamNetworking.Accepts == 0, "a P2P request from outside the lobby is ignored");
Callback<P2PSessionRequest_t>.Deliver(new(guestId));
Check(SteamNetworking.Accepts == 1, "the lobby guest can open the Steam channels before the next roster poll");
Pump(10);
Approve();

SteamUser.Current = guestId;
guest.Session.ChangeTile(4, UnityEngine.Time.realtimeSinceStartupAsDouble);
int commandChannel = SteamNetworking.LastSent.Channel;
Check(SteamNetworking.LastSent.Mode == EP2PSend.k_EP2PSendReliable, "game commands use reliable Steam packets");
Pump(4);
Check(host.Session.Tiles == (1 << 4) && guest.Session.Tiles == host.Session.Tiles && host.Session.Revision == 1,
    "the guest's operation reaches the host and the authoritative result returns to the guest");

var cursors = new List<ushort>();
host.RemoteCursor += packet => cursors.Add(packet.X);
SteamUser.Current = guestId;
guest.Session.MoveCursor(1, 2, true, false);
var oldCursor = SteamNetworking.LastSent;
Check(oldCursor.Mode == EP2PSend.k_EP2PSendUnreliableNoDelay && oldCursor.Channel != commandChannel,
    "pointer updates use a separate unreliable channel");
SteamNetworking.Enqueue(oldCursor with { Sender = outsiderId });
Pump(2);
Check(cursors.SequenceEqual(new ushort[] { 1 }), "cursor arrives once and packets from other senders are ignored");

SteamUser.Current = hostId;
Callback<LobbyChatUpdate_t>.Deliver(new(lobby.m_SteamID, guestId.m_SteamID,
    (uint)EChatMemberStateChange.k_EChatMemberStateChangeEntered));
Callback<LobbyChatUpdate_t>.Deliver(new(lobby.m_SteamID, outsiderId.m_SteamID,
    (uint)EChatMemberStateChange.k_EChatMemberStateChangeLeft));
Callback<LobbyChatUpdate_t>.Deliver(new(lobby.m_SteamID + 1, guestId.m_SteamID,
    (uint)EChatMemberStateChange.k_EChatMemberStateChangeLeft));
Check(host.Session.State == LinkState.Connected, "irrelevant lobby updates preserve the live connection");

// Steam delivers a departure notification even if the next roster query already sees the same player back.
SteamUser.Current = guestId;
guest.Leave();
Join();
SteamUser.Current = hostId;
Callback<LobbyChatUpdate_t>.Deliver(new(lobby.m_SteamID, guestId.m_SteamID,
    (uint)EChatMemberStateChange.k_EChatMemberStateChangeDisconnected));
Pump(10);
Check(host.CanApprove && guest.Session.JoinPending && guest.Session.State == LinkState.Handshake,
    "same-account rejoin between roster polls enters a fresh approval");
Approve();
SteamNetworking.Enqueue(oldCursor);
SteamUser.Current = guestId;
guest.Session.MoveCursor(3, 4, true, false);
Pump(3);
Check(cursors.SequenceEqual(new ushort[] { 1, 3 }), "old-connection packets cannot advance the new cursor sequence");

SteamUser.Current = guestId;
guest.Leave();
Pump(10);
SteamUser.Current = hostId;
host.SetAcceptingJoins(false);
Check(!host.FriendsCanJoin, "closing admission clears the friend's join action");
SteamUser.Current = guestId;
Join();
Pump(12);
Check(!guest.HasLobby && guest.Status == "join_closed" && host.IsHost, "closed admission rejects the guest and retains the room");

SteamUser.Current = hostId;
SteamMatchmaking.SetLobbyData(lobby, "probably_coop_p2p_host", "");
SteamMatchmaking.SetLobbyData(lobby, "probably_coop_v2_host", hostId.m_SteamID.ToString());
SteamUser.Current = guestId;
Join();
Check(!guest.HasLobby && guest.Status == "incompatible", "previous Steam transport is rejected before gameplay handshake");

SteamUser.Current = hostId;
host.Leave();

void Join()
{
    guest.Join(lobby);
    CallResult<LobbyEnter_t>.Complete(new((uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess, lobby.m_SteamID));
}

void Approve()
{
    Check(host.CanApprove && guest.Session.JoinPending, "both seats see pending approval");
    SteamUser.Current = hostId;
    host.Approve();
    Pump(12);
    Check(host.Session.State == LinkState.Connected && guest.Session.State == LinkState.Connected,
        "both seats finish the real gameplay handshake");
}

void Pump(int rounds)
{
    for (int i = 0; i < rounds; i++)
    {
        UnityEngine.Time.realtimeSinceStartupAsDouble += 0.05;
        SteamUser.Current = hostId;
        host.Tick();
        SteamUser.Current = guestId;
        guest.Tick();
    }
}

static void Check(bool value, string scenario)
{
    if (!value) throw new InvalidOperationException(scenario);
    Console.WriteLine($"PASS {scenario}");
}
