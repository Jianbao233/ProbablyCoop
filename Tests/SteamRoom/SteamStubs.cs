// A deterministic lobby and packet queue for exercising the actual room and session classes.
namespace UnityEngine
{
    internal static class Time { internal static double realtimeSinceStartupAsDouble; }
    internal static class Debug { internal static void Log(string message) { } }
}

internal static class SteamManager { internal static bool Initialized => true; }

namespace Steamworks
{
    internal readonly record struct CSteamID(ulong m_SteamID)
    {
        internal static CSteamID Nil => default;
        internal bool IsLobby() => m_SteamID == 10;
        internal bool IsValid() => m_SteamID != 0;
    }
    internal readonly record struct SteamAPICall_t(int Value)
    {
        internal static SteamAPICall_t Invalid => default;
    }
    internal enum ELobbyType { k_ELobbyTypeInvisible }
    internal enum EResult { k_EResultOK = 1 }
    internal enum EChatRoomEnterResponse { k_EChatRoomEnterResponseSuccess = 1 }
    [Flags]
    internal enum EChatMemberStateChange
    {
        k_EChatMemberStateChangeEntered = 1, k_EChatMemberStateChangeLeft = 2,
        k_EChatMemberStateChangeDisconnected = 4, k_EChatMemberStateChangeKicked = 8,
        k_EChatMemberStateChangeBanned = 16
    }
    internal enum EP2PSend { k_EP2PSendUnreliableNoDelay, k_EP2PSendReliable }
    internal enum EP2PSessionError { }
    internal record struct LobbyCreated_t(EResult m_eResult, ulong m_ulSteamIDLobby);
    internal record struct LobbyEnter_t(uint m_EChatRoomEnterResponse, ulong m_ulSteamIDLobby);
    internal record struct LobbyChatUpdate_t(ulong m_ulSteamIDLobby, ulong m_ulSteamIDUserChanged, uint m_rgfChatMemberStateChange);
    internal record struct P2PSessionRequest_t(CSteamID m_steamIDRemote);
    internal record struct P2PSessionConnectFail_t(CSteamID m_steamIDRemote, byte m_eP2PSessionError);
    internal record struct GameLobbyJoinRequested_t(CSteamID m_steamIDLobby);
    internal record struct GameRichPresenceJoinRequested_t(string m_rgchConnect);

    internal sealed class Callback<T> : IDisposable
    {
        private static readonly List<Callback<T>> Subscribers = new();
        private readonly CSteamID user = SteamUser.GetSteamID();
        private readonly Action<T> handler;

        private Callback(Action<T> handler) => this.handler = handler;
        internal static Callback<T> Create(Action<T> handler)
        {
            var callback = new Callback<T>(handler);
            Subscribers.Add(callback);
            return callback;
        }
        internal static void Deliver(T data)
        {
            foreach (var callback in Subscribers.ToArray())
                if (callback.user == SteamUser.GetSteamID()) callback.handler(data);
        }
        public void Dispose() => Subscribers.Remove(this);
    }

    internal sealed class CallResult<T> : IDisposable
    {
        private static readonly Queue<Action<T, bool>> Pending = new();
        private readonly Action<T, bool> handler;
        private CallResult(Action<T, bool> handler) => this.handler = handler;
        internal static CallResult<T> Create(Action<T, bool> handler) => new(handler);
        internal void Set(SteamAPICall_t call) => Pending.Enqueue(handler);
        internal static void Complete(T result) => Pending.Dequeue()(result, false);
        public void Dispose() { }
    }

    internal static class SteamUser
    {
        internal static CSteamID Current;
        internal static bool BLoggedOn() => true;
        internal static CSteamID GetSteamID() => Current;
    }
    internal static class SteamFriends
    {
        internal static string JoinString { get; private set; }
        internal static string GetFriendPersonaName(CSteamID id) => id.m_SteamID.ToString();
        internal static bool SetRichPresence(string key, string value)
        {
            JoinString = value;
            return true;
        }
    }
    internal static class SteamApps
    {
        internal static int GetLaunchCommandLine(out string launch, int capacity)
        {
            launch = "";
            return 0;
        }
    }

    internal static class SteamMatchmaking
    {
        internal static readonly CSteamID Lobby = new(10);
        private static readonly List<CSteamID> Members = new();
        private static readonly Dictionary<string, string> Data = new();

        internal static SteamAPICall_t CreateLobby(ELobbyType type, int memberLimit)
        {
            Members.Clear();
            Data.Clear();
            Members.Add(SteamUser.Current);
            return new(1);
        }
        internal static SteamAPICall_t JoinLobby(CSteamID id)
        {
            if (!Members.Contains(SteamUser.Current)) Members.Add(SteamUser.Current);
            return new(2);
        }
        internal static void LeaveLobby(CSteamID id) => Members.Remove(SteamUser.Current);
        internal static CSteamID GetLobbyOwner(CSteamID id) => Members.Count == 0 ? default : Members[0];
        internal static int GetNumLobbyMembers(CSteamID id) => Members.Count;
        internal static CSteamID GetLobbyMemberByIndex(CSteamID id, int index) => Members[index];
        internal static string GetLobbyData(CSteamID id, string key) => Data.GetValueOrDefault(key, "");
        internal static bool SetLobbyData(CSteamID id, string key, string value)
        {
            Data[key] = value;
            return true;
        }
    }

    internal static class SteamNetworking
    {
        internal record Datagram(CSteamID Sender, CSteamID Recipient, byte[] Bytes, EP2PSend Mode, int Channel);
        private static readonly List<Datagram> Queue = new();
        internal static Datagram LastSent;
        internal static int Accepts;
        internal static void Enqueue(Datagram datagram) => Queue.Add(datagram);

        internal static bool SendP2PPacket(CSteamID peer, byte[] buffer, uint size, EP2PSend type, int channel)
        {
            LastSent = new(SteamUser.Current, peer, buffer.AsSpan(0, (int)size).ToArray(), type, channel);
            Enqueue(LastSent);
            return true;
        }
        internal static bool IsP2PPacketAvailable(out uint size, int channel)
        {
            var packet = Queue.Find(packet => packet.Recipient == SteamUser.Current && packet.Channel == channel);
            size = (uint)(packet?.Bytes.Length ?? 0);
            return packet != null;
        }
        internal static bool ReadP2PPacket(byte[] buffer, uint capacity, out uint read, out CSteamID sender, int channel)
        {
            int index = Queue.FindIndex(packet => packet.Recipient == SteamUser.Current && packet.Channel == channel);
            read = 0;
            sender = default;
            if (index < 0) return false;
            var packet = Queue[index];
            Queue.RemoveAt(index);
            sender = packet.Sender;
            read = Math.Min(capacity, (uint)packet.Bytes.Length);
            packet.Bytes.AsSpan(0, (int)read).CopyTo(buffer);
            return true;
        }
        internal static bool AcceptP2PSessionWithUser(CSteamID id)
        {
            Accepts++;
            return true;
        }
        internal static bool CloseP2PChannelWithUser(CSteamID id, int channel)
        {
            Queue.RemoveAll(packet => packet.Recipient == SteamUser.Current && packet.Sender == id && packet.Channel == channel);
            return true;
        }
    }
}
