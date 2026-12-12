using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using PGST;

class LinkTests
{
    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("FAIL " + what);
    }

    static void Pump(Func<bool> complete, int maxMs, params Link[] links)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            foreach (var link in links) link.Tick();
            if (complete()) return;
            Thread.Sleep(10);
        } while (timer.ElapsedMilliseconds < maxMs);
        foreach (var link in links) Console.Error.WriteLine(link.Status);
        throw new Exception("FAIL timeout");
    }

    static void Local()
    {
        using (var host = Link.Host(null, true))
        {
            Check(!host.Connected && host.Code.StartsWith("PGSTL1."), "host initial state");
            string code = host.Code;
            foreach (string bad in new [] { "", null, "OTHER.1.XXX", code + "x", "PGSTL1.0." + code.Split('.')[2] })
            {
                try { using (Link.Join(null, bad)) Check(false, "malformed invite"); }
                catch (ArgumentException) {}
            }
            string wrong = code.Substring(0, code.Length - 2) + (code.EndsWith("AA") ? "BA" : "AA");
            using (var outsider = Link.Join(null, wrong))
            {
                for (int i = 0; i < 8; ++i) { outsider.Tick(); host.Tick(); Thread.Sleep(10); }
                Check(!host.Connected && !outsider.Connected, "wrong key admitted");
            }
            List<string> received = new List<string>();
            host.Received += received.Add;
            using (var guest = Link.Join(null, " " + code + "\n"))
            using (var spectator = Link.Join(null, code))
            {
                Pump(() => host.Connected && guest.Connected, 2000, host, guest);
                Check(guest.Code == code, "invite mismatch");
                guest.Send("one");
                guest.Send(new string('a', 8192));
                guest.Send("");
                try { guest.Send(new string('x', 8193)); Check(false, "size bound"); }
                catch (ArgumentException) {}
                guest.Send("\u0414\u0443\u044d\u043b\u044c \u2665 \0\r\n");
                Pump(() => received.Count == 4, 2000, spectator, guest, host);
                spectator.Tick();
                Check(!spectator.Connected && received[0] == "one" && received[1].Length == 8192 &&
                      received[2] == "" && received[3] == "\u0414\u0443\u044d\u043b\u044c \u2665 \0\r\n", "seat lock, order or text");
            }
            Pump(() => !host.Connected, 2000, host);
            using (var guest = Link.Join(null, code))
            {
                Pump(() => host.Connected && guest.Connected, 2000, guest, host);
                guest.Send("new session");
                Pump(() => received.Count == 5, 2000, guest, host);
                Check(received[4] == "new session", "rejoin sequence reset");
                host.Dispose();
                Pump(() => !guest.Connected, 2000, guest);
            }
        }
    }

    static void Relay()
    {
        using (var host = Link.Host(null, true))
        {
            string[] parts = host.Code.Split('.');
            Console.WriteLine(parts[1]);
            parts[1] = Console.ReadLine();
            using (var guest = Link.Join(null, string.Join(".", parts)))
            {
                int count = 0, echo = 0;
                host.Received += s => { Check(s == "play " + count++, "guest order"); host.Send("ack " + s); };
                guest.Received += s => Check(s == "ack play " + echo++, "host order");
                Pump(() => host.Connected && guest.Connected, 12000, guest, host);
                for (int i = 0; i < 80; ++i) guest.Send("play " + i);
                Pump(() => count == 80 && echo == 80, 20000, guest, host);
                var watch = Stopwatch.StartNew();
                Pump(() => watch.ElapsedMilliseconds >= 800, 2000, host, guest);
                Check(count == 80 && echo == 80 && host.Connected && guest.Connected, "duplicate or timeout");
            }
        }
    }

    static void Mock(string dll, bool host)
    {
        string original = Environment.GetEnvironmentVariable("SteamAppId");
        string game = Environment.GetEnvironmentVariable("SteamGameId");
        if (host)
        {
            try
            {
                using (Link.Join(dll, "PGST1.76561197960265729.AAAAAAAAAAAAAAAAAAAAAA"))
                    Check(false, "non-friend allowed");
            }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains("friend"), "wrong Steam error"); }
        }
        using (var side = host ? Link.Host(dll, false) : Link.Join(dll, Console.ReadLine()))
        {
            Check(original == Environment.GetEnvironmentVariable("SteamAppId") &&
                  game == Environment.GetEnvironmentVariable("SteamGameId"), "leaked AppID");
            if (host) Console.WriteLine(side.Code);
            var messages = new List<string>();
            side.Received += messages.Add;
            Pump(() => side.Connected, 6500, side);
            if (host)
            {
                Pump(() => messages.Count == 1, 3000, side);
                Check(messages[0] == "select 3", "host command");
                side.Send("locked 3");
                Pump(() => messages.Count == 2, 3000, side);
                Check(messages[1] == "agreed", "guest ack");
            }
            else
            {
                side.Send("select 3");
                Pump(() => messages.Count == 1, 3000, side);
                Check(messages[0] == "locked 3", "guest response");
                side.Send("agreed");
                Pump(() => !side.Connected, 3000, side);
            }
        }
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) Local();
            else if (args[0] == "--mock") Mock(args[1], args[2] == "host");
            else Relay();
            Console.WriteLine("RESULT: PASS");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("RESULT: FAIL " + error);
            return 1;
        }
    }
}
