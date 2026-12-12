using System;
using System.Globalization;
using ProbablyCoop.Core;
using Steamworks;
using UnityEngine;

namespace ProbablyCoop;

internal sealed class SteamRoom : ICoopRoom
{
    // Old Steam lobbies use the Messages transport and cannot exchange packets
    // with this one. The room code and the gameplay packet format stay the same.
    private const string LobbyKey = "probably_coop_p2p_host";
    private const string LegacyLobbyKey = "probably_coop_v2_host";
    private const int ControlChannel = 27101;
    private const int CursorChannel = 27102;
    private const int MaxCursorPacket = 1200;
    private const int ReceiveBudget = 24;
    private readonly byte[] fingerprint;
    private readonly byte[] receiveBuffer = new byte[Wire.MaxSize];
    private readonly Callback<P2PSessionRequest_t> sessionRequest;
    private readonly Callback<P2PSessionConnectFail_t> sessionFailed;
    private readonly Callback<LobbyChatUpdate_t> lobbyMemberChanged;
    private CallResult<LobbyCreated_t> creating;
    private CallResult<LobbyEnter_t> joining;
    private CSteamID lobby;
    private CSteamID self;
    private CSteamID originalHost;
    private CSteamID candidate;
    private CSteamID peer;
    private bool disposed;
    private bool abandonOperation;
    private double lobbyDeadline;
    private double nextRosterCheck;
    private double nextSendError;
    private bool linkFailed;
    private bool publishedJoin;

    public CoopSession Session { get; private set; }
    public bool HasLobby => lobby != CSteamID.Nil;
    public bool Busy => creating != null || joining != null;
    public bool IsHost => HasLobby && originalHost == self;
    public bool IsGuest => joining != null || HasLobby && originalHost != self;
    public bool CanApprove => IsHost && peer==candidate && candidate!=CSteamID.Nil && Session?.JoinPending==true;
    public bool AcceptingJoins => IsHost && Session?.AcceptingJoins==true;
    internal bool FriendsCanJoin => publishedJoin;
    public string Code => HasLobby ? RoomCode.Encode(lobby.m_SteamID) : "";
    public string Status { get; private set; } = "idle";
    public string Detail { get; private set; } = "";
    public string PartnerName { get; private set; } = "";
    public int Sent { get; private set; }
    public int Received { get; private set; }
    public event Action<Packet> RemoteCursor;

    private static double Now => Time.realtimeSinceStartupAsDouble;

    internal SteamRoom(byte[] fingerprint)
    {
        this.fingerprint = fingerprint;
        sessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
        sessionFailed = Callback<P2PSessionConnectFail_t>.Create(OnSessionFailed);
        lobbyMemberChanged = Callback<LobbyChatUpdate_t>.Create(OnLobbyMemberChanged);
    }

    public void Create()
    {
        if (!CanStart()) return;
        originalHost = self;
        creating = CallResult<LobbyCreated_t>.Create(OnCreated);
        var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeInvisible, 2);
        if (call == SteamAPICall_t.Invalid)
        {
            creating.Dispose();
            creating = null;
            SetStatus("create_failed", "InvalidCall");
            return;
        }
        creating.Set(call);
        StartOperation("creating");
    }

    internal void Join(CSteamID id)
    {
        if (HasLobby || Busy || disposed) return;
        if (!id.IsLobby() || !id.IsValid())
        {
            SetStatus("bad_code");
            return;
        }
        if (!CanStart()) return;
        joining = CallResult<LobbyEnter_t>.Create(OnJoined);
        var call = SteamMatchmaking.JoinLobby(id);
        if (call == SteamAPICall_t.Invalid)
        {
            joining.Dispose();
            joining = null;
            SetStatus("join_failed", "InvalidCall");
            return;
        }
        joining.Set(call);
        StartOperation("joining");
    }

    public void Approve()
    {
        if (!CanApprove || !ContainsMember(candidate)) return;
        Session.ApproveJoin();
        SetStatus("handshake");
    }

    public void Decline()
    {
        if(CanApprove) Session.DeclineJoin(Now);
    }

    public void SetAcceptingJoins(bool enabled)
    {
        if(!IsHost) return;
        Session.SetAcceptingJoins(enabled,Now);
        PublishFriendJoin(enabled && candidate==CSteamID.Nil);
    }

    public void Leave(string status = "idle")
    {
        abandonOperation = Busy;
        PublishFriendJoin(false);
        ClearPeer();
        candidate = CSteamID.Nil;
        Session = null;
        if (HasLobby)
        {
            var previousLobby = lobby;
            lobby = CSteamID.Nil;
            SteamMatchmaking.LeaveLobby(previousLobby);
        }
        SetStatus(status);
    }

    public void Tick(Action beforeSessionTick = null)
    {
        if (disposed) return;
        double now = Now;
        if (Busy && !abandonOperation && now >= lobbyDeadline)
            Leave("lobby_timeout");
        if (!HasLobby) return;

        Session?.ObserveNetworkPump(now);
        if (now >= nextRosterCheck)
        {
            nextRosterCheck = now + 0.25;
            UpdateRoster();
        }
        if (!HasLobby) return;
        if (peer == CSteamID.Nil)
        {
            beforeSessionTick?.Invoke();
            Session?.Tick(now);
            return;
        }

        Drain(ControlChannel, now);
        Drain(CursorChannel, now);
        if (Session == null) return;
        Session.ObserveNetworkPump(now);
        beforeSessionTick?.Invoke();
        Session.Tick(now);

        if (Session.State == LinkState.Connected && Status != "connected")
            SetStatus("connected");
        if(Session.JoinPending)
            SetStatus(IsHost ? "approve" : "await_approval");
        if(!IsHost && Session.State is LinkState.JoinDeclined or LinkState.JoinClosed)
        {
            Leave(Session.State==LinkState.JoinClosed ? "join_closed" : "join_declined");
            return;
        }
        if (Session.State == LinkState.Incompatible)
        {
            // Give the reliable rejection a chance to arrive before closing channels.
            if (!IsHost) Leave("incompatible");
            else if (Status != "incompatible") SetStatus("incompatible");
        }
        else if (linkFailed || Session.State == LinkState.TimedOut)
        {
            if (IsHost)
            {
                ClearPeer();
                SetStatus("peer_timeout");
            }
            else Leave("peer_timeout");
        }
    }

    private bool CanStart()
    {
        if (HasLobby || Busy || disposed) return false;
        if (!SteamManager.Initialized || !SteamUser.BLoggedOn())
        {
            SetStatus("steam_offline");
            return false;
        }
        self = SteamUser.GetSteamID();
        if (self == CSteamID.Nil)
        {
            SetStatus("steam_offline");
            return false;
        }
        return true;
    }

    private void StartOperation(string status)
    {
        Sent = Received = 0;
        abandonOperation = false;
        lobbyDeadline = Now + 25;
        SetStatus(status);
    }

    private void OnCreated(LobbyCreated_t result, bool ioFailure)
    {
        creating.Dispose();
        creating = null;
        if (result.m_eResult != EResult.k_EResultOK || ioFailure || result.m_ulSteamIDLobby == 0)
        {
            if (!abandonOperation && !disposed) SetStatus("create_failed", ioFailure ? "Steam I/O" : result.m_eResult.ToString());
            return;
        }
        var id = new CSteamID(result.m_ulSteamIDLobby);
        if (abandonOperation || disposed)
        {
            SteamMatchmaking.LeaveLobby(id);
            return;
        }
        lobby = id;
        if (!SteamMatchmaking.SetLobbyData(lobby, LobbyKey, self.m_SteamID.ToString(CultureInfo.InvariantCulture)))
        {
            Leave("metadata_failed");
            return;
        }
        Session = MakeSession(true);
        nextRosterCheck = 0;
        PublishFriendJoin(true);
        SetStatus("waiting");
    }

    private void OnJoined(LobbyEnter_t result, bool ioFailure)
    {
        joining.Dispose();
        joining = null;
        var response = (EChatRoomEnterResponse)result.m_EChatRoomEnterResponse;
        if (response != EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess || ioFailure || result.m_ulSteamIDLobby == 0)
        {
            if (!abandonOperation && !disposed) SetStatus("join_failed", ioFailure ? "Steam I/O" : response.ToString());
            return;
        }
        var id = new CSteamID(result.m_ulSteamIDLobby);
        if (abandonOperation || disposed)
        {
            SteamMatchmaking.LeaveLobby(id);
            return;
        }
        lobby = id;
        originalHost = SteamMatchmaking.GetLobbyOwner(lobby);
        if (originalHost == CSteamID.Nil || originalHost == self)
        {
            Leave("wrong_lobby");
            return;
        }
        string owner = originalHost.m_SteamID.ToString(CultureInfo.InvariantCulture);
        if (SteamMatchmaking.GetLobbyData(lobby, LobbyKey) != owner)
        {
            string legacyOwner = SteamMatchmaking.GetLobbyData(lobby, LegacyLobbyKey);
            Leave(legacyOwner == owner ? "incompatible" : "wrong_lobby");
            return;
        }
        Session = MakeSession(false);
        nextRosterCheck = 0;
        AttachPeer(originalHost);
        SetStatus("await_approval");
    }

    private CoopSession MakeSession(bool host)
    {
        var result = new CoopSession(host, fingerprint, Send,requireApproval:host,measurementClock:()=>Now);
        result.RemoteCursor += packet => RemoteCursor?.Invoke(packet);
        result.Received += kind =>
        {
            Received++;
            if (kind is Kind.Hello or Kind.Welcome or Kind.Ready or Kind.State or Kind.ChangeTile)
                Debug.Log($"[probably_coop] rx {kind} state={result.State} rev={result.Revision}");
        };
        return result;
    }

    private void UpdateRoster()
    {
        if (SteamMatchmaking.GetLobbyOwner(lobby) != originalHost || !ContainsMember(self))
        {
            Leave("host_left");
            return;
        }
        if (!IsHost) return;

        var next = CSteamID.Nil;
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < count; i++)
        {
            var member = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i);
            if (member == self) continue;
            next = member;
            break;
        }
        if (candidate != next)
        {
            if (peer != CSteamID.Nil && peer != next) ClearPeer();
            candidate = next;
            PartnerName = NameOf(candidate);
            PublishFriendJoin(AcceptingJoins && candidate==CSteamID.Nil);
            SetStatus(candidate == CSteamID.Nil ? "waiting" : "handshake");
        }
        if (candidate != CSteamID.Nil && peer == CSteamID.Nil)
            AttachPeer(candidate);
    }

    private void PublishFriendJoin(bool available)
    {
#if PROBABLY_COOP_GRID_QA
        if (SteamLobbyQa.Enabled) return;
#endif
        if (publishedJoin == available) return;
        if (!available)
        {
            publishedJoin = false;
            if (SteamManager.Initialized) SteamFriends.SetRichPresence("connect", "");
            return;
        }
        publishedJoin = SteamFriends.SetRichPresence("connect", SteamJoinInbox.ConnectString(lobby));
        Debug.Log(publishedJoin
            ? "[probably_coop] Steam friend join advertised"
            : "[probably_coop] Steam friend join unavailable; room code remains available");
    }

    private bool ContainsMember(CSteamID id)
    {
        if (!HasLobby || id == CSteamID.Nil) return false;
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < count; i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i) == id) return true;
        return false;
    }

    private void AttachPeer(CSteamID id)
    {
        peer = id;
        PartnerName = NameOf(id);
        Session.Connect(Now);
        linkFailed = false;
    }

    private void ClearPeer()
    {
        var previous = peer;
        peer = CSteamID.Nil;
        Session?.DropPeer();
        if (previous == CSteamID.Nil) return;
        if (SteamManager.Initialized)
        {
            SteamNetworking.CloseP2PChannelWithUser(previous, ControlChannel);
            SteamNetworking.CloseP2PChannelWithUser(previous, CursorChannel);
        }
        Debug.Log($"[probably_coop] link closed, tx={Sent}, rx={Received}");
    }

    private static string NameOf(CSteamID id)
    {
        if (id == CSteamID.Nil) return "";
        var name = SteamFriends.GetFriendPersonaName(id) ?? "";
        return name.Length > 48 ? name.Substring(0, 48) : name;
    }

    private void OnLobbyMemberChanged(LobbyChatUpdate_t change)
    {
        if (!IsHost || lobby.m_SteamID != change.m_ulSteamIDLobby ||
            candidate == CSteamID.Nil || candidate.m_SteamID != change.m_ulSteamIDUserChanged) return;

        const EChatMemberStateChange departures = EChatMemberStateChange.k_EChatMemberStateChangeLeft |
            EChatMemberStateChange.k_EChatMemberStateChangeDisconnected | EChatMemberStateChange.k_EChatMemberStateChangeKicked |
            EChatMemberStateChange.k_EChatMemberStateChangeBanned;
        if (((EChatMemberStateChange)change.m_rgfChatMemberStateChange & departures) == 0) return;

        // The same Steam account may already be back by the next roster poll.
        // Retire the old handshake so the returning guest can start a new one.
        ClearPeer();
        nextRosterCheck = 0;
        SetStatus("waiting");
    }

    private void OnSessionRequest(P2PSessionRequest_t request)
    {
        if (disposed || !HasLobby || !ContainsMember(request.m_steamIDRemote)) return;
        // The request can arrive before the next lobby poll. Establish only
        // the Steam channel here; CoopSession still requires host approval.
        if (IsHost && peer == CSteamID.Nil) UpdateRoster();
        if (peer != CSteamID.Nil && request.m_steamIDRemote == peer)
            SteamNetworking.AcceptP2PSessionWithUser(peer);
    }

    private void OnSessionFailed(P2PSessionConnectFail_t failure)
    {
        if (peer == CSteamID.Nil || failure.m_steamIDRemote != peer) return;
        if (Session?.State == LinkState.Connected) linkFailed = true;
        Debug.Log($"[probably_coop] Steam session failure, reason={(EP2PSessionError)failure.m_eP2PSessionError}");
    }

    private bool Send(byte[] bytes, bool cursor)
    {
        int maximum = cursor ? MaxCursorPacket : Wire.MaxSize;
        if (peer == CSteamID.Nil || !ContainsMember(peer) || bytes.Length < Wire.HeaderSize || bytes.Length > maximum)
            return false;
        // Reliable packets support frames larger than the unreliable packet
        // limit. Steam handles the fragmentation below the gameplay protocol.
        var mode = cursor ? EP2PSend.k_EP2PSendUnreliableNoDelay : EP2PSend.k_EP2PSendReliable;
        if (SteamNetworking.SendP2PPacket(peer, bytes, (uint)bytes.Length, mode,
                cursor ? CursorChannel : ControlChannel))
        {
            Sent++;
            return true;
        }
        if (!cursor && Now >= nextSendError)
        {
            nextSendError = Now + 2;
            Debug.Log("[probably_coop] Steam control send failed");
        }
        return false;
    }

    private void Drain(int channel, double now)
    {
        bool cursor = channel == CursorChannel;
        int maximum = cursor ? MaxCursorPacket : Wire.MaxSize;
        for (int i = 0; i < ReceiveBudget && HasLobby && peer != CSteamID.Nil &&
             SteamNetworking.IsP2PPacketAvailable(out uint size, channel); i++)
        {
            // Consume oversize packets without allocating from their size.
            // Steam truncates them to the supplied buffer; never decode those.
            if (!SteamNetworking.ReadP2PPacket(receiveBuffer, (uint)maximum,
                    out uint read, out CSteamID sender, channel)) break;
            if (size < Wire.HeaderSize || size > maximum || read != size ||
                sender != peer || !ContainsMember(sender)) continue;
            if (Session?.Receive(receiveBuffer.AsSpan(0, (int)read), cursor, now) == true && cursor)
                Received++;
        }
    }

    private void SetStatus(string status, string detail = "")
    {
        if (status != Status || detail != Detail) Debug.Log($"[probably_coop] {status} {detail}");
        Status = status;
        Detail = detail;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        sessionRequest.Dispose();
        sessionFailed.Dispose();
        lobbyMemberChanged.Dispose();
        // Steam cannot cancel lobby creation/entry. Pending one-shot callbacks only leave a late lobby.
        Leave();
    }
}
