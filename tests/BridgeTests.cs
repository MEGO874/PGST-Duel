#if !TEST
#error Compile BridgeTests with /define:TEST to isolate the clipboard.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using PGST;

static class BridgeTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL " + label);
    }

    static void Until(Func<bool> done, params Bridge[] bridges)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            foreach (var bridge in bridges) bridge.Tick();
            if (done()) return;
            Thread.Sleep(5);
        } while (timer.ElapsedMilliseconds < 2500);
        throw new Exception("FAIL exchange timeout");
    }

    static void Write(string folder, string session, string state)
    {
        File.WriteAllText(Path.Combine(folder, "out.txt"), session + "|" + state, Encoding.ASCII);
    }

    static string Read(string folder)
    {
        return File.ReadAllText(Path.Combine(folder, "in.txt"), Encoding.ASCII);
    }

    static bool Is(string folder, string token, string state)
    {
        string line = Read(folder);
        string[] fields = line.Split('|');
        long beat;
        return fields.Length == 5 && fields[0] == token && Int64.TryParse(fields[1], out beat) &&
               beat > 0 && line.EndsWith("|" + state, StringComparison.Ordinal);
    }

    static void Validate()
    {
        string max = String.Join(",", new string('9', 40).ToCharArray()).Replace("9","999999999");
        Check(Bridge.Valid("0") && Bridge.Valid("0,1,999999999") && Bridge.Valid(max), "valid fields");
        foreach (string value in new[] {null,"","0,",",0","0,,0","1|2","-1","1.1"," 1","1\n","1\0",
            "１","1000000000",max + ",0",new string('0',421)})
            Check(!Bridge.Valid(value), "bad field accepted");

        var rng = new Random(4150720);
        var bad = new[] {'|','\n','\0','-',' ','.','+','/','a','１'};
        for (int seed = 0; seed < 5000; ++seed)
        {
            int count = rng.Next(1,41);
            var parts = new string[count];
            for (int i = 0; i < count; ++i) parts[i] = rng.Next(1000000000).ToString();
            string valid = String.Join(",", parts);
            Check(Bridge.Valid(valid), "valid fuzz " + seed);
            string broken = valid.Insert(rng.Next(valid.Length + 1), bad[rng.Next(bad.Length)].ToString());
            Check(!Bridge.Valid(broken), "invalid fuzz " + seed);
        }
        Console.WriteLine("PASS payload boundaries and 5000 seeded valid/invalid pairs");
    }

    static void Main(string[] args)
    {
        Validate();
        string root = Path.Combine(args[0], "bridge-" + Guid.NewGuid().ToString("N"));
        string a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
        string ah = Guid.NewGuid().ToString("N"), bh = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        string clipboard = Path.Combine(root, "testclip.txt");
        Environment.SetEnvironmentVariable("PGST_TEST_CODE_FILE", clipboard);
        using (var h = new Bridge(a, ah, null))
        using (var g = new Bridge(b, bh, null))
        {
            File.WriteAllText(clipboard, "unrelated");
            Write(b, bh, "1|join|1");
            g.Tick();
            Check(Is(b,bh,"0|5|0"), "unrecognized code");
            Write(a, bh, "1|local|0");
            h.Tick();
            Check(Is(a,ah,"0|0|0") && File.ReadAllText(clipboard) == "unrelated", "old game session");
            File.WriteAllText(Path.Combine(a,"out.txt"), ah + "|1|local|1,");
            h.Tick();
            Check(Is(a,ah,"0|0|0"), "truncated message");
            Write(a, ah, "1|local|10");
            h.Tick();
            string code = File.ReadAllText(clipboard);
            Check(Is(a,ah,"1|1|0") && code.StartsWith("N6-27430232-PGSTL1."), "host ready");
            Write(b, bh, "2|join|20");
            Until(() => Is(a,ah,"1|3|20") && Is(b,bh,"2|3|10"), h, g);
            Console.WriteLine("PASS command sequence, startup and mutual first snapshots");

            for (int i = 0; i < 50; ++i)
            {
                string v = (i + 1).ToString();
                Write(a, ah, "1|local|10," + v);
                Write(b, bh, "2|idle|20," + v);
                Until(() => Is(a,ah,"1|3|20," + v) && Is(b,bh,"2|3|10," + v), h,g);
            }
            Check(File.ReadAllText(clipboard) == code, "repeated host command changed room");
            Write(a, ah, "1|leave|666");
            Write(b, bh, "1|leave|777");
            for (int i = 0; i < 8; ++i) { h.Tick(); g.Tick(); }
            Check(Is(a,ah,"1|3|20,50") && Is(b,bh,"2|3|10,50"), "old or duplicate command");
            Write(a, ah, "1|idle|1,2,3");
            using (File.Open(Path.Combine(b, "in.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                for (int i = 0; i < 5; ++i) { h.Tick(); g.Tick(); Thread.Sleep(5); }
            }
            Until(() => Is(b,bh,"2|3|1,2,3"), h,g);
            Check(Directory.GetFiles(b, "*.part").Length == 0, "partial output cleanup");
            string last = Read(b);
            Until(() => Read(b) != last, h,g);
            Console.WriteLine("PASS 50 state pairs, stale commands, output contention and heartbeat");

            Write(b,bh,"3|leave|0");
            Until(() => Is(a,ah,"1|4|0") && Is(b,bh,"0|0|0"), h,g);
            Write(b,bh,"4|join|88");
            Until(() => Is(a,ah,"1|3|88") && Is(b,bh,"2|3|1,2,3"), h,g);
            Write(a,ah,"2|leave|0");
            Until(() => Is(a,ah,"0|0|0") && Is(b,bh,"2|4|0"), h,g);
            Console.WriteLine("PASS leave, reconnect, first state replay and host departure");

            Write(a,ah,"3|local|0");
            h.Tick();
            using (var bad = Link.Join(null, File.ReadAllText(clipboard).Substring("N6-27430232-".Length)))
            {
                var timer = Stopwatch.StartNew();
                while (!bad.Connected && timer.ElapsedMilliseconds < 1000) { h.Tick(); bad.Tick(); }
                Check(bad.Connected, "test peer failed to connect");
                bad.Send("N6H|0");
                Until(() => Is(a,ah,"0|6|0"), h);
            }
            Write(a,ah,"4|local|1");
            h.Tick();
            using (var bad = Link.Join(null, File.ReadAllText(clipboard).Substring("N6-27430232-".Length)))
            {
                var timer = Stopwatch.StartNew();
                while (!bad.Connected && timer.ElapsedMilliseconds < 1000) { h.Tick(); bad.Tick(); }
                Check(bad.Connected, "test peer failed to connect");
                bad.Send("N6B|0|join|4");
                Until(() => Is(a,ah,"0|6|0"), h);
            }
            Check(File.Exists(clipboard), "missing fake clipboard");
            File.Delete(clipboard);
            Write(b,bh,"5|join|1");
            g.Tick();
            Check(Is(b,bh,"0|7|0"), "clipboard failure");
            Console.WriteLine("PASS wrong role, malformed peer message and clipboard failure");
            File.WriteAllText(clipboard, code.Replace("27430232","27263398"));
            Write(b,bh,"6|join|1");
            g.Tick();
            Check(Is(b,bh,"0|8|0"), "incompatible Steam build accepted");
            File.WriteAllText(clipboard, "N5-" + code.Substring("N6-27430232-".Length));
            Write(b,bh,"7|join|1");
            g.Tick();
            Check(Is(b,bh,"0|8|0"), "incompatible mod version accepted");
        }
        Console.WriteLine("RESULT: PASS native bridge (loopback only)");
    }
}
