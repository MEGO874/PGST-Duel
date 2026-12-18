using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PGST
{
    internal sealed class SteamInviteException : InvalidOperationException
    {
        internal readonly bool SameAccount;

        internal SteamInviteException(bool sameAccount)
            : base(sameAccount ? "Your friend needs a different Steam account." : "Add the host as a Steam friend first.")
        {
            SameAccount = sameAccount;
        }
    }

    /// <summary>One private duel. Call all methods, including Dispose, on the UI thread.</summary>
    public sealed class Link : IDisposable
    {
        public string Code { get; private set; }
        public string Status { get; private set; }
        public bool Connected { get; private set; }
        internal ulong ConnectionId { get { return Connected ? session : 0; } }
        internal ulong LocalSteamId { get { return Connected && !local ? wire.Id : 0; } }
        internal ulong RemoteSteamId { get { return Connected && !local ? peer : 0; } }
        public event Action<string> Received;

        public static Link Host(string dllPath, bool local)
        {
            return new Link(dllPath, local, true, 0, RandomBytes(16));
        }

        public static Link Join(string dllPath, string code)
        {
            string[] parts = (code ?? "").Trim().Split('.');
            bool local = parts[0] == "PGSTL1";
            ulong target;
            if (parts.Length != 3 || (!local && parts[0] != "PGST1") ||
                !ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out target) ||
                (local ? target < 1024 || target > 65535 : target >> 32 != 0x01100001) ||
                parts[2].Length != 22)
                throw InvalidCode();
            byte[] key;
            try { key = Convert.FromBase64String(parts[2].Replace('-', '+').Replace('_', '/') + "=="); }
            catch (FormatException) { throw InvalidCode(); }
            if (key.Length != 16 || Encode(key) != parts[2]) throw InvalidCode();
            return new Link(dllPath, local, false, target, key);
        }

        static Exception InvalidCode() { return new ArgumentException("Paste the complete duel code from your friend."); }
        static string Encode(byte[] key) { return Convert.ToBase64String(key).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static byte[] RandomBytes(int count)
        {
            byte[] bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        const int MaxText = 8192, Header = 13, Tag = 32, MaxPacket = MaxText + Header + Tag;
        const int MaxWindow = 128, SilenceMs = 15000;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly bool host, local;
        readonly Wire wire;
        readonly HMACSHA256 mac;
        readonly Queue<ulong> retired = new Queue<ulong>();
        readonly Dictionary<uint, byte[]> pending = new Dictionary<uint, byte[]>();
        readonly Dictionary<uint, string> buffered = new Dictionary<uint, string>();
        bool stopped, disposed;
        ulong peer, session;
        uint outgoing, incoming;
        long heard, lastPulse = -2000, retry;

        Link(string path, bool local, bool host, ulong target, byte[] key)
        {
            this.local = local;
            this.host = host;
            peer = target;
            if (!host) session = BitConverter.ToUInt64(RandomBytes(8), 0) | 1UL;
            wire = local ? (Wire)new Loopback() : new Steam(path, target);
            mac = new HMACSHA256(key);
            Code = (local ? "PGSTL1." : "PGST1.") +
                (host ? wire.Id : target).ToString(CultureInfo.InvariantCulture) + "." + Encode(key);
            Status = host ? (local ? "Waiting on this PC" : "Waiting for a Steam friend") : "Joining the duel...";
        }

        // Role-specific opcodes prevent reflection. A fresh nonce on every join
        // separates a reconnect from old packets. The invite key never goes on the wire.
        byte[] Frame(char kind, uint seq, string body)
        {
            int len = Utf8.GetByteCount(body);
            if (len > MaxText) throw new ArgumentException("Maximum message size is 8192 UTF-8 bytes.");
            byte[] p = new byte[Header + len + Tag];
            p[0] = (byte)(host ? char.ToLowerInvariant(kind) : kind);
            BitConverter.GetBytes(session).CopyTo(p, 1);
            BitConverter.GetBytes(seq).CopyTo(p, 9);
            Utf8.GetBytes(body, 0, body.Length, p, Header);
            mac.ComputeHash(p, 0, p.Length - Tag).CopyTo(p, p.Length - Tag);
            return p;
        }

        public void Send(string message)
        {
            if (!Connected || stopped) return;
            if (pending.Count >= MaxWindow || outgoing == uint.MaxValue)
            {
                End("Link stalled");
                return;
            }
            byte[] packet = Frame('D', outgoing + 1, message);
            ++outgoing;
            // Steam already implements ordered reliable messages. Loopback implements
            // its own acknowledgements so we can run UDP loss tests with tools/chaos.
            if (local) pending.Add(outgoing, packet);
            Transmit(packet);
        }

        void Transmit(byte[] packet)
        {
            if (!wire.Write(peer, packet)) End("Network send failed");
        }

        public void Tick()
        {
            if (stopped) return;
            long now = clock.ElapsedMilliseconds;
            wire.Pump(peer);
            for (int budget = 32; budget > 0 && !stopped; --budget)
            {
                ulong from;
                byte[] p;
                if (!wire.Read(out from, out p)) break;
                if (p != null && from != 0 && (peer == 0 || from == peer)) Process(from, p, now);
            }
            if (stopped || peer == 0) return;
            if (now - heard >= (Connected ? SilenceMs : 30000))
            {
                End(Connected ? "Connection lost" : "No response. Check the code and Steam friendship");
                return;
            }
            if (now - lastPulse >= (Connected ? 2000 : 1000))
            {
                lastPulse = now;
                Transmit(Frame(Connected ? 'K' : 'H', 0, ""));
            }
            if (Connected && pending.Count > 0 && now >= retry)
            {
                retry = now + 400;
                foreach (byte[] packet in pending.Values)
                    if (!wire.Write(peer, packet)) { End("Network send failed"); break; }
            }
        }

        void Process(ulong from, byte[] p, long now)
        {
            if (p.Length < Header + Tag || p.Length > MaxPacket) return;
            int end = p.Length - Tag;
            byte[] signature = mac.ComputeHash(p, 0, end);
            int mismatch = 0;
            for (int i = 0; i < Tag; ++i) mismatch |= signature[i] ^ p[end + i];
            if (mismatch != 0) return;

            char kind = (char)p[0];
            if (host != char.IsUpper(kind)) return;
            kind = char.ToUpperInvariant(kind);
            ulong nonce = BitConverter.ToUInt64(p, 1);
            uint seq = BitConverter.ToUInt32(p, 9);
            if (nonce == 0 || (session != 0 && nonce != session)) return;
            if (host && kind == 'H' && !retired.Contains(nonce))
            {
                peer = from;
                session = nonce;
                Online(now);
                Transmit(Frame('W', 0, ""));
                return;
            }
            if (!host && kind == 'W') { Online(now); return; }
            if (!Connected) return;
            heard = now;
            if (kind == 'X') { End("Opponent left"); return; }
            if (kind == 'A' && local) { pending.Remove(seq); return; }
            if (kind != 'D' || seq == 0) return;
            if (seq > incoming)
            {
                if (seq - incoming > MaxWindow) return;
                try { buffered[seq] = Utf8.GetString(p, Header, end - Header); }
                catch (DecoderFallbackException) { return; }
            }
            if (local) Transmit(Frame('A', seq, ""));
            string message;
            while (Connected && buffered.TryGetValue(incoming + 1, out message))
            {
                buffered.Remove(++incoming);
                if (Received != null) Received(message);
            }
        }

        void Online(long now)
        {
            heard = now;
            Connected = true;
            Status = local ? "Connected on this PC" : "Connected via Steam";
        }

        void End(string reason)
        {
            if (peer != 0) wire.Close(peer);
            if (session != 0) retired.Enqueue(session);
            if (retired.Count > 32) retired.Dequeue();
            peer = session = 0;
            outgoing = incoming = 0;
            pending.Clear();
            buffered.Clear();
            Connected = false;
            stopped = !host;
            Status = reason + (host ? ". Waiting for rejoin." : ". Join again.");
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            stopped = true;
            try
            {
                if (Connected) wire.Write(peer, Frame('X', 0, ""));
                if (peer != 0) wire.Close(peer);
            }
            finally
            {
                Connected = false;
                Status = "Closed";
                mac.Dispose();
                wire.Dispose();
            }
        }

        abstract class Wire : IDisposable
        {
            public ulong Id;
            public virtual void Pump(ulong peer) {}
            public abstract bool Write(ulong to, byte[] frame);
            public abstract bool Read(out ulong from, out byte[] frame);
            public virtual void Close(ulong peer) {}
            public abstract void Dispose();
        }

        sealed class Loopback : Wire
        {
            readonly Socket udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            readonly byte[] buffer = new byte[MaxPacket + 1];
            public Loopback()
            {
                udp.ExclusiveAddressUse = true;
                udp.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                udp.Blocking = false;
                Id = (ulong)((IPEndPoint)udp.LocalEndPoint).Port;
            }
            public override bool Write(ulong to, byte[] p)
            {
                try { return udp.SendTo(p, new IPEndPoint(IPAddress.Loopback, (int)to)) == p.Length; }
                catch (SocketException e) { return e.SocketErrorCode == SocketError.WouldBlock; }
            }
            public override bool Read(out ulong from, out byte[] frame)
            {
                from = 0;
                frame = null;
                if (!udp.Poll(0, SelectMode.SelectRead)) return false;
                EndPoint address = new IPEndPoint(IPAddress.Any, 0);
                int count;
                try { count = udp.ReceiveFrom(buffer, ref address); }
                catch (SocketException) { return false; }
                IPEndPoint endpoint = (IPEndPoint)address;
                if (count <= MaxPacket && IPAddress.IsLoopback(endpoint.Address))
                {
                    frame = new byte[count];
                    Buffer.BlockCopy(buffer, 0, frame, 0, count);
                    from = (ulong)endpoint.Port;
                }
                return true;
            }
            public override void Dispose() { udp.Close(); }
        }

        // Steamworks v164 flat API, x64 only. This runs in the companion process, never
        // in the game. Resolve only the exact game DLL, without changing DLL search paths.
        sealed class Steam : Wire
        {
            const string DllSha256 = "711B03B7A971C5DDEC556C503CBF43DA29BFD0F4D89ABCA1B54953019D96B6CD";
            const int Channel = 0x50475354, Immediate = 4;
            static bool active;
            IntPtr library, messages, friends;
            int pipe;
            bool initialized;
            readonly byte[] identity = new byte[136];

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            static extern IntPtr LoadLibraryEx(string name, IntPtr file, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
            static extern IntPtr GetProcAddress(IntPtr module, string name);
            [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr module);

            // On Windows x64 all of these functions use the same calling convention.
            [StructLayout(LayoutKind.Sequential)]
            struct Callback { public int User, Type; public IntPtr Param; public int Size; }
            delegate int Init([Out] byte[] reason);
            delegate void Void();
            delegate IntPtr Interface();
            delegate int Pipe();
            delegate void OnPipe(int h);
            delegate byte Next(int h, out Callback callback);
            delegate ulong ReadId(IntPtr p);
            delegate void SetId([Out] byte[] identity, ulong value);
            delegate uint AppId(IntPtr utils);
            delegate byte LoggedOn(IntPtr user);
            delegate void OnPtr(IntPtr p);
            delegate byte HasFriend(IntPtr friends, ulong id, int flags);
            delegate int FriendCount(IntPtr friends, int flags);
            delegate ulong FriendAt(IntPtr friends, int i, int flags);
            delegate byte Session(IntPtr messages, byte[] remote);
            delegate int SendMessage(IntPtr messages, byte[] remote, byte[] p, uint length, int flags, int channel);
            delegate int ReadMessage(IntPtr messages, int channel, out IntPtr message, int maxMessages);
            Void shutdown;
            OnPipe dispatch, freeCallback;
            Next next;
            ReadId getId;
            SetId setId;
            HasFriend isFriend;
            FriendCount count;
            FriendAt friendAt;
            Session accept, close;
            SendMessage send;
            ReadMessage receive;
            OnPtr release;

            T Bind<T>(string name) where T : class
            {
                IntPtr fn = GetProcAddress(library, "SteamAPI_" + name);
                if (fn == IntPtr.Zero) throw new InvalidOperationException("Steam API unavailable: " + name);
                return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
            }
            IntPtr Get(string name)
            {
                IntPtr ptr = Bind<Interface>(name)();
                if (ptr == IntPtr.Zero) throw new InvalidOperationException("Steam interface unavailable: " + name);
                return ptr;
            }

            public Steam(string path, ulong target)
            {
                if (active) throw new InvalidOperationException("Close the previous duel before starting another.");
                if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Run the 64-bit companion.");
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    throw new FileNotFoundException("Could not find the game's Steamv164 DLL.");
                path = Path.GetFullPath(path);
                string app = Environment.GetEnvironmentVariable("SteamAppId");
                string game = Environment.GetEnvironmentVariable("SteamGameId");
                try
                {
                    // The native runtime can snapshot its environment at DLL load.
                    // Do not let a later game launch inherit Spacewar's application ID.
                    Environment.SetEnvironmentVariable("SteamAppId", "480");
                    Environment.SetEnvironmentVariable("SteamGameId", "480");
                    using (var sha = SHA256.Create())
                    using (var stream = File.OpenRead(path))
                    {
                        if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != DllSha256)
                            throw new InvalidOperationException("Steam DLL changed. Verify the game or update the companion.");
                        library = LoadLibraryEx(path, IntPtr.Zero, 0x100 | 0x800);
                    }
                    if (library == IntPtr.Zero) throw new InvalidOperationException("Could not load the game's Steam DLL.");
                    active = true;
                    try { Start(target); }
                    catch { Dispose(); throw; }
                }
                finally
                {
                    Environment.SetEnvironmentVariable("SteamAppId", app);
                    Environment.SetEnvironmentVariable("SteamGameId", game);
                }
            }
            void Start(ulong target)
            {
                shutdown = Bind<Void>("Shutdown");
                int result = Bind<Init>("InitFlat")(new byte[1024]);
                if (result != 0) throw new InvalidOperationException(
                    "Steam could not start (" + result + "). Sign in to desktop Steam, then retry.");
                initialized = true;
                if (Bind<AppId>("ISteamUtils_GetAppID")(Get("SteamUtils_v010")) != 480)
                    throw new InvalidOperationException("Run this companion separately from the game (Steam AppID 480).");
                IntPtr user = Get("SteamUser_v023");
                Id = Bind<ReadId>("ISteamUser_GetSteamID")(user);
                if (Id == 0 || Bind<LoggedOn>("ISteamUser_BLoggedOn")(user) == 0)
                    throw new InvalidOperationException("Sign in to desktop Steam and go online first.");
                if (Id == target) throw new SteamInviteException(true);

                friends = Get("SteamFriends_v018");
                isFriend = Bind<HasFriend>("ISteamFriends_HasFriend");
                if (target != 0 && isFriend(friends, target, Immediate) == 0)
                    throw new SteamInviteException(false);
                count = Bind<FriendCount>("ISteamFriends_GetFriendCount");
                friendAt = Bind<FriendAt>("ISteamFriends_GetFriendByIndex");
                messages = Get("SteamNetworkingMessages_SteamAPI_v002");
                getId = Bind<ReadId>("SteamNetworkingIdentity_GetSteamID64");
                setId = Bind<SetId>("SteamNetworkingIdentity_SetSteamID64");
                accept = Bind<Session>("ISteamNetworkingMessages_AcceptSessionWithUser");
                close = Bind<Session>("ISteamNetworkingMessages_CloseSessionWithUser");
                send = Bind<SendMessage>("ISteamNetworkingMessages_SendMessageToUser");
                receive = Bind<ReadMessage>("ISteamNetworkingMessages_ReceiveMessagesOnChannel");
                release = Bind<OnPtr>("SteamNetworkingMessage_t_Release");
                dispatch = Bind<OnPipe>("ManualDispatch_RunFrame");
                next = Bind<Next>("ManualDispatch_GetNextCallback");
                freeCallback = Bind<OnPipe>("ManualDispatch_FreeLastCallback");
                Bind<Void>("ManualDispatch_Init")();
                pipe = Bind<Pipe>("GetHSteamPipe")();
                Bind<OnPtr>("ISteamNetworkingUtils_InitRelayNetworkAccess")(Get("SteamNetworkingUtils_SteamAPI_v004"));
            }

            byte[] Identity(ulong who) { setId(identity, who); return identity; }
            readonly Stopwatch watch = Stopwatch.StartNew();
            long nextPoll;
            int friendIndex;
            public override void Pump(ulong peer)
            {
                dispatch(pipe);
                Callback cb;
                for (int n = 0; n < 64 && next(pipe, out cb) != 0; ++n)
                {
                    try
                    {
                        if (cb.Type != 1251 || cb.Size < 136 || cb.Param == IntPtr.Zero) continue;
                        ulong source = getId(cb.Param);
                        if (source != 0 && (peer == 0 || peer == source) && isFriend(friends, source, Immediate) != 0)
                            accept(messages, Identity(source));
                    }
                    finally { freeCallback(pipe); }
                }
                // Some clients miss the request callback. Accept only pending Steam
                // friend sessions in bounded batches. No outbound invite or game data
                // is sent until the sender proves knowledge of this room's key.
                if (peer != 0 || watch.ElapsedMilliseconds < nextPoll) return;
                int total = count(friends, Immediate);
                for (int n = 0; n < 24 && friendIndex < total; ++n)
                {
                    ulong candidate = friendAt(friends, friendIndex++, Immediate);
                    if (candidate != 0) accept(messages, Identity(candidate));
                }
                if (friendIndex >= total) { friendIndex = 0; nextPoll = watch.ElapsedMilliseconds + 1500; }
            }
            public override bool Write(ulong to, byte[] p)
            {
                return send(messages, Identity(to), p, (uint)p.Length, 9, Channel) == 1;
            }
            public override bool Read(out ulong from, out byte[] frame)
            {
                from = 0;
                frame = null;
                IntPtr m;
                if (receive(messages, Channel, out m, 1) <= 0 || m == IntPtr.Zero) return false;
                try
                {
                    // SteamNetworkingMessage_t x64: data*, int size, uint connection, identity.
                    int length = Marshal.ReadInt32(m, 8);
                    IntPtr data = Marshal.ReadIntPtr(m);
                    if (data == IntPtr.Zero || length < Header + Tag || length > MaxPacket) return true;
                    from = getId(IntPtr.Add(m, 16));
                    if (from == 0 || isFriend(friends, from, Immediate) == 0) return true;
                    frame = new byte[length];
                    Marshal.Copy(data, frame, 0, length);
                    return true;
                }
                finally { release(m); }
            }
            public override void Close(ulong peer) { close(messages, Identity(peer)); }
            public override void Dispose()
            {
                if (initialized) shutdown();
                FreeLibrary(library);
                active = false;
            }
        }
    }
}
