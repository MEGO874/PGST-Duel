using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PGST
{
    // This process owns Steam and the clipboard. Only numeric state crosses
    // the network. The game's Lua code validates the meaning of each field.
    internal sealed class Bridge : IDisposable
    {
        const int Idle = 0, Waiting = 1, Joining = 2, Connected = 3, Disconnected = 4;
        const int BadCode = 5, LinkError = 6, ClipboardError = 7, WrongBuild = 8;
        const int FriendRequired = 9, SameAccount = 10;
        const string HostHeader = "N6H|", GuestHeader = "N6B|";
        readonly string fromGame, toGame, session, dll;
        readonly string invitePrefix;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly byte[] buffer = new byte[512], progressBuffer = new byte[8192];
        readonly string progressFromGame, progressToGame, campaignRoot;
        CampaignCoordinator campaign;
        ulong campaignConnection;
        string progressSent, progressPublished;
        long nextProgressWrite, progressSequence;
        string progressEpoch = "0";
        Link link;
        int role, status, sequence;
        long beat, nextWrite, nextSend, handshake;
        string action = "idle", ours = "0", peer = "0", sent, published, initialLinkStatus;
        bool invalid;

        public Bridge(string directory, string token, string steamDll, string savesRoot = null, string buildId = "27430232")
        {
            Guid id;
            if (!Guid.TryParseExact(token, "N", out id) || token != id.ToString("N"))
                throw new ArgumentException("Invalid local session.");
            session = token;
            dll = steamDll;
            fromGame = Path.Combine(directory, "out.txt");
            toGame = Path.Combine(directory, "in.txt");
            progressFromGame = Path.Combine(directory, "progress.out");
            progressToGame = Path.Combine(directory, "progress.in");
            campaignRoot = savesRoot;
            invitePrefix = "N6-" + buildId + "-";
        }

        internal static bool Valid(string snapshot)
        {
            if (String.IsNullOrEmpty(snapshot) || snapshot.Length > 420) return false;
            int digits = 0, fields = 1;
            foreach (char c in snapshot)
            {
                if (c == ',')
                {
                    if (digits == 0 || ++fields > 40) return false;
                    digits = 0;
                }
                else if (c < '0' || c > '9' || ++digits > 9) return false;
            }
            return digits != 0;
        }

        // New invite prefix prevents accidental pairing with the old companion.
        // Link itself retains its authenticated PGST1 / PGSTL1 transport.
        void CopyInvite(string original)
        {
            string code = invitePrefix + original;
#if TEST
            File.WriteAllText(Environment.GetEnvironmentVariable("PGST_TEST_CODE_FILE"), code, Encoding.ASCII);
#else
            Clipboard.SetText(code);
#endif
        }

        string ReadInvite(out bool wrongBuild)
        {
            wrongBuild = false;
#if TEST
            string code = File.ReadAllText(Environment.GetEnvironmentVariable("PGST_TEST_CODE_FILE"), Encoding.ASCII);
#else
            string code = Clipboard.GetText();
#endif
            if (code.Length > 256) return null;
            code = code.Trim();
            if (!code.StartsWith(invitePrefix + "PGST1.", StringComparison.Ordinal) &&
                !code.StartsWith(invitePrefix + "PGSTL1.", StringComparison.Ordinal))
            {
                wrongBuild = code.StartsWith("N6-", StringComparison.Ordinal) || code.StartsWith("N5-", StringComparison.Ordinal);
                return null;
            }
            return code.Substring(invitePrefix.Length);
        }

        void Close(int reason)
        {
            var old = link;
            link = null;
            status = reason;
            role = 0;
            peer = "0";
            sent = null;
            invalid = false;
            ResetCampaign();
            campaign = null;
            if (old != null) old.Dispose();
        }

        void Open(string command)
        {
            Close(Idle);
            if (command == "leave") return;
            if (command == "join")
            {
                string code;
                bool wrongBuild;
                try { code = ReadInvite(out wrongBuild); }
                catch (Exception) { status = ClipboardError; return; }
                if (code == null) { status = wrongBuild ? WrongBuild : BadCode; return; }
                try { link = Link.Join(dll, code); }
                catch (ArgumentException) { status = BadCode; return; }
                catch (SteamInviteException error)
                {
                    status = error.SameAccount ? SameAccount : FriendRequired;
                    return;
                }
                role = 2;
                status = Joining;
            }
            else
            {
                link = Link.Host(dll, command == "local");
                try { CopyInvite(link.Code); }
                catch (Exception) { Close(ClipboardError); return; }
                role = 1;
                status = Waiting;
            }
            initialLinkStatus = link.Status;
            link.Received += Receive;
        }

        void ResetCampaign()
        {
            if (campaign != null) campaign.Close();
            campaignConnection = 0;
            progressSent = progressPublished = null;
            progressEpoch = "0";
            progressSequence = 0;
        }

        void BindCampaign()
        {
            if (campaignRoot == null || campaignConnection == link.ConnectionId) return;
            ResetCampaign();
            if (!link.Connected) return;
            ulong me = link.LocalSteamId, other = link.RemoteSteamId;
#if TEST
            if (me == 0)
            {
                // Loopback identities are independent of the two ephemeral ports.
                me = role == 1 ? 101UL : 102UL;
                other = role == 1 ? 102UL : 101UL;
            }
#endif
            if (me == 0 || other == 0 || me == other) { invalid = true; return; }
            if (campaign == null) campaign = new CampaignCoordinator(role,
                id => new CampaignStore(campaignRoot, id.ToString(CultureInfo.InvariantCulture), CampaignCoordinator.Ruleset));
            campaignConnection = link.ConnectionId;
            progressEpoch = Guid.NewGuid().ToString("N");
            campaign.Open(role == 1 ? me : other, role == 1 ? other : me);
        }

        void Receive(string message)
        {
            if (message.StartsWith("N6P|", StringComparison.Ordinal))
            {
                BindCampaign();
                if (campaign == null || message.Length > 1028) { invalid = true; return; }
                campaign.Receive(message.Substring(4));
                return;
            }
            string expected = role == 1 ? GuestHeader : HostHeader;
            if (!message.StartsWith(expected, StringComparison.Ordinal) ||
                !Valid(message.Substring(expected.Length))) { invalid = true; return; }
            peer = message.Substring(expected.Length);
            status = Connected;
        }

        void ExchangeProgress(long now)
        {
            BindCampaign();
            if (campaign == null || invalid) return;
            campaign.Tick();
            string input = ReadGame(progressFromGame, progressBuffer);
            if (input != null && input.EndsWith("\n", StringComparison.Ordinal))
            {
                string[] fields = input.TrimEnd('\n').Split('|');
                long sequence;
                if (fields.Length == 4 && fields[0] == session && fields[1] == progressEpoch &&
                    Int64.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out sequence) &&
                    sequence > progressSequence)
                {
                    progressSequence = sequence;
                    campaign.Local(fields[3]);
                }
            }
            string outgoing = campaign.Outbound;
            if (!String.IsNullOrEmpty(outgoing) && outgoing != progressSent)
            {
                link.Send("N6P|" + outgoing);
                progressSent = outgoing;
            }
        }

        void PublishProgress(long now)
        {
            if (campaignRoot == null) return;
            string value = campaign == null ? "5,0,0" : campaign.LocalState;
            if (value == progressPublished && now < nextProgressWrite) return;
            if (WriteAtomic(progressToGame, session + "|" + progressEpoch + "|" + value))
            {
                progressPublished = value;
                nextProgressWrite = now + 200;
            }
        }

        static string ReadGame(string path, byte[] buffer)
        {
            try
            {
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return null;
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = f.Length;
                    if (length < 40 || length > buffer.Length) return null;
                    int n = f.Read(buffer, 0, (int)length);
                    if (n != length || f.Length != n) return null;
                    return Encoding.ASCII.GetString(buffer, 0, n);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        void ReadCommand()
        {
            string line = ReadGame(fromGame, buffer);
            if (line == null) return;
            string[] fields = line.Split('|');
            int seq;
            if (fields.Length != 4 || fields[0] != session || !Valid(fields[3]) ||
                !Int32.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out seq) ||
                seq < sequence) return;
            string command = fields[2];
            if (command != "idle")
            {
                if (command != "host" && command != "local" && command != "join" && command != "leave") return;
                if (seq == sequence && command != action) return;
                if (seq > sequence)
                {
                    sequence = seq;
                    action = command;
                    Open(command);
                }
            }
            ours = fields[3];
        }

        void Exchange(long now)
        {
            if (link == null) return;
            link.Tick();
            if (invalid) { Close(LinkError); return; }
            if (link.Connected)
            {
                if (campaignRoot != null) ExchangeProgress(now);
                if (sent == null) handshake = now;
                if (status != Connected && now - handshake > 15000) { Close(LinkError); return; }
                if (ours != sent || now >= nextSend)
                {
                    link.Send((role == 1 ? HostHeader : GuestHeader) + ours);
                    sent = ours;
                    nextSend = now + 1000;
                }
            }
            if (!link.Connected && initialLinkStatus != link.Status)
            {
                if (campaignConnection != 0) ResetCampaign();
                // Link keeps a lost host's listener open for a fresh guest nonce.
                peer = "0";
                status = Disconnected;
                sent = null;
            }
        }

        void Publish(long now)
        {
            string value = role + "|" + status + "|" + peer;
            if (now < nextWrite && value == published) return;
            string line = session + "|" + (++beat).ToString(CultureInfo.InvariantCulture) + "|" + value;
            if (WriteAtomic(toGame, line))
            {
                published = value;
                nextWrite = now + 200;
            }
        }

        static bool WriteAtomic(string path, string line)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
            bool written = false;
            try
            {
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    written = true;
                    byte[] bytes = Encoding.ASCII.GetBytes(line);
                    f.Write(bytes, 0, bytes.Length);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                written = false;
                return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { if (written) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return false;
        }

        public void Tick()
        {
            try
            {
                ReadCommand();
                Exchange(clock.ElapsedMilliseconds);
            }
            catch (Exception) { Close(LinkError); }
            Publish(clock.ElapsedMilliseconds);
            PublishProgress(clock.ElapsedMilliseconds);
        }

        public void Dispose() { Close(Idle); }
    }
}
