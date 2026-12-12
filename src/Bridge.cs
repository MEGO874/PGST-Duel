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
        const int BadCode = 5, LinkError = 6, ClipboardError = 7;
        const string HostHeader = "N4H|", GuestHeader = "N4B|";
        readonly string fromGame, toGame, session, dll;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly byte[] buffer = new byte[512];
        Link link;
        int role, status, sequence;
        long beat, nextWrite, nextSend, handshake;
        string action = "idle", ours = "0", peer = "0", sent, published, initialLinkStatus;
        bool invalid;

        public Bridge(string directory, string token, string steamDll)
        {
            Guid id;
            if (!Guid.TryParseExact(token, "N", out id) || token != id.ToString("N"))
                throw new ArgumentException("Invalid local session.");
            session = token;
            dll = steamDll;
            fromGame = Path.Combine(directory, "out.txt");
            toGame = Path.Combine(directory, "in.txt");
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
        static void CopyInvite(string original)
        {
            string code = "N4-" + original;
#if TEST
            File.WriteAllText(Environment.GetEnvironmentVariable("PGST_TEST_CODE_FILE"), code, Encoding.ASCII);
#else
            Clipboard.SetText(code);
#endif
        }

        static string ReadInvite()
        {
#if TEST
            string code = File.ReadAllText(Environment.GetEnvironmentVariable("PGST_TEST_CODE_FILE"), Encoding.ASCII);
#else
            string code = Clipboard.GetText();
#endif
            if (code.Length > 256) return null;
            code = code.Trim();
            if (!code.StartsWith("N4-PGST1.", StringComparison.Ordinal) &&
                !code.StartsWith("N4-PGSTL1.", StringComparison.Ordinal)) return null;
            return code.Substring(3);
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
            if (old != null) old.Dispose();
        }

        void Open(string command)
        {
            Close(Idle);
            if (command == "leave") return;
            if (command == "join")
            {
                string code;
                try { code = ReadInvite(); }
                catch (Exception) { status = ClipboardError; return; }
                if (code == null) { status = BadCode; return; }
                try { link = Link.Join(dll, code); }
                catch (ArgumentException) { status = BadCode; return; }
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

        void Receive(string message)
        {
            string expected = role == 1 ? GuestHeader : HostHeader;
            if (!message.StartsWith(expected, StringComparison.Ordinal) ||
                !Valid(message.Substring(expected.Length))) { invalid = true; return; }
            peer = message.Substring(expected.Length);
            status = Connected;
        }

        string ReadGame()
        {
            try
            {
                if (!File.Exists(fromGame) || (File.GetAttributes(fromGame) & FileAttributes.ReparsePoint) != 0)
                    return null;
                using (var f = new FileStream(fromGame, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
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
            string line = ReadGame();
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
            string temp = toGame + "." + Guid.NewGuid().ToString("N") + ".part";
            bool written = false;
            try
            {
                if (File.Exists(toGame) && (File.GetAttributes(toGame) & FileAttributes.ReparsePoint) != 0) return;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    written = true;
                    byte[] bytes = Encoding.ASCII.GetBytes(line);
                    f.Write(bytes, 0, bytes.Length);
                }
                if (File.Exists(toGame)) File.Replace(temp, toGame, null);
                else File.Move(temp, toGame);
                written = false;
                published = value;
                nextWrite = now + 200;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { if (written) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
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
        }

        public void Dispose() { Close(Idle); }
    }
}
