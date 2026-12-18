using System;
using System.IO;
using System.Text;
using System.Threading;
using PGST;

internal static class CampaignStoreTests
{
    const string Rules = "pgst-27263398-normal-v1";
    const string Host = "76561197960265729";
    const string Guest = "76561197960265730";
    const string Other = "76561197960265731";

    static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static CampaignStorageException Reject(Action action, CampaignStorageError reason)
    {
        try { action(); }
        catch (CampaignStorageException error)
        {
            Require(error.Reason == reason, "expected " + reason + ", got " + error.Reason);
            return error;
        }
        throw new Exception("expected " + reason);
    }

    static void Main(string[] args)
    {
        if (args.Length != 1 || Directory.Exists(args[0]))
            throw new ArgumentException("Pass an unused directory under local for the tests.");
        string root = Path.GetFullPath(args[0]);
        TestRoundtrip(Path.Combine(root, "roundtrip"));
        TestFailure(Path.Combine(root, "failure"));
        TestRecovery(Path.Combine(root, "recovery"));
        TestConcurrency(Path.Combine(root, "concurrent"));
        Console.WriteLine("PASS campaign store");
    }

    static void TestRoundtrip(string root)
    {
        var writer = new CampaignStore(root, Host, Rules);
        var empty = writer.LoadOrCreate(Guest);
        var id = Guid.NewGuid();
        var first = writer.Commit(empty.Revision, id, Guest, Host, 20, 13);
        var restarted = new CampaignStore(root, Host, Rules);
        var second = restarted.LoadOrCreate(Guest);
        Require(first.WorldId == second.WorldId && first.Revision == empty.Revision + 1 &&
            second.Revision == first.Revision && second.Players.Count == 2 &&
            second.Players[Host].Xp == 20 && second.Players[Guest].Xp == 13 &&
            second.Players[Host].Wins == 1 && second.Players[Guest].Losses == 1, "asymmetric progress restored");
        var extra = restarted.LoadOrCreate(Other);
        Require(extra.Revision == second.Revision + 1 && extra.Players[Other].Xp == 0 &&
            extra.Players[Guest].Xp == 13, "new guest did not change previous guest");
        var repeat = restarted.Commit(empty.Revision, id, Guest, Host, 20, 13);
        Require(repeat.Revision == extra.Revision && repeat.Players[Guest].Xp == 13, "repeat counted once");
        Reject(() => restarted.Commit(empty.Revision, id, Other, Host, 20, 13), CampaignStorageError.Replay);
        Reject(() => restarted.Commit(empty.Revision, id, Guest, Host, 20, 14), CampaignStorageError.Replay);
        var draw = restarted.Commit(extra.Revision, Guid.NewGuid(), Other, null, 3, 8);
        Require(draw.Players[Host].Draws == 1 && draw.Players[Guest].Draws == 0 &&
            draw.Players[Other].Draws == 1 && draw.LastCommit.Winner == null, "draw counted individually");
        Reject(() => restarted.Commit(empty.Revision, id, Guest, Host, 20, 13), CampaignStorageError.Revision);
        var guestWorld = new CampaignStore(root, Guest, Rules).LoadOrCreate(Host);
        Require(guestWorld.WorldId != first.WorldId && guestWorld.Players[Host].Xp == 0 &&
            guestWorld.Players[Guest].Xp == 0, "different host loads different world");
        Reject(() => new CampaignStore(root, Host, "different").Load(), CampaignStorageError.Incompatible);
        Console.WriteLine("PASS restart, new guest, other host, duplicate and stale result");
    }

    static void TestFailure(string root)
    {
        var writer = new CampaignStore(root, Host, Rules);
        var before = writer.LoadOrCreate(Guest);
        var id = Guid.NewGuid();
        writer.OnWrite = replaced =>
        {
            if (!replaced) throw new IOException("simulated write interruption");
        };
        Reject(() => writer.Commit(before.Revision, id, Guest, Host, 20, 13), CampaignStorageError.Unavailable);
        var old = writer.Load();
        Require(old.Revision == before.Revision && old.Players[Host].Xp == 0 &&
            old.Players[Guest].Xp == 0, "interruption left both old records");
        writer.OnWrite = replaced =>
        {
            if (replaced) throw new IOException("uncertain replacement result");
        };
        var commit = writer.Commit(before.Revision, id, Guest, Host, 20, 13);
        var next = writer.Commit(before.Revision, id, Guest, Host, 20, 13);
        Require(commit.Revision == before.Revision + 1 && next.Revision == commit.Revision &&
            next.Players[Host].Xp == 20 && next.Players[Guest].Xp == 13, "resolved ambiguous write and replay");
        Console.WriteLine("PASS interruption before and after replacement");
    }

    static string SavePath(string root)
    {
        return Path.Combine(root, Host, "campaign.json");
    }

    static void TestRecovery(string root)
    {
        var writer = new CampaignStore(root, Host, Rules);
        var initial = writer.LoadOrCreate(Guest);
        var result = writer.Commit(initial.Revision, Guid.NewGuid(), Guest, null, 10, 6);
        string path = SavePath(root);
        string backup = path + ".bak";
        string originalBackup = File.ReadAllText(backup);
        string good = File.ReadAllText(path);
        string duplicate = good.Replace("\"xp\":10", "\"xp\":10,\"xp\":20");
        Require(duplicate != good, "duplicate fixture differs");
        File.WriteAllText(path, duplicate, new UTF8Encoding(false));
        var invalid = Reject(() => writer.LoadOrCreate(Other), CampaignStorageError.Invalid);
        Require(invalid.BackupRevision == initial.Revision && File.ReadAllText(path) == duplicate,
            "duplicate rejected and recovery offered");
        var recovered = writer.RecoverBackup();
        var damaged = Directory.GetFiles(Path.GetDirectoryName(path), "campaign.damaged-*.json");
        Require(recovered.Revision > result.Revision && recovered.Players[Host].Xp == 0 &&
            damaged.Length == 1 && File.ReadAllText(damaged[0]) == duplicate &&
            File.ReadAllText(backup) == originalBackup, "explicit recovery archives damaged file and preserves backup");
        Reject(() => writer.Commit(initial.Revision, result.LastCommit.MatchId, Guest, null, 10, 6),
            CampaignStorageError.Revision);
        File.Delete(path);
        var missing = Reject(() => writer.LoadOrCreate(Other), CampaignStorageError.Invalid);
        Require(missing.BackupRevision == initial.Revision && !File.Exists(path), "missing primary does not create a world");
        File.WriteAllText(backup, "broken");
        Reject(() => writer.LoadOrCreate(Other), CampaignStorageError.Invalid);
        Require(!File.Exists(path), "no reset with damaged backup");
        string future = good.Replace("\"schemaVersion\":1", "\"schemaVersion\":99");
        Require(future != good, "future version fixture differs");
        File.WriteAllText(path, future);
        Reject(() => writer.LoadOrCreate(Other), CampaignStorageError.Incompatible);
        Reject(() => writer.RecoverBackup(), CampaignStorageError.Incompatible);
        Require(File.ReadAllText(path) == future, "future save preserved");
        string wrongOwner = good.Replace("\"hostSteamId\":\"" + Host + "\"", "\"hostSteamId\":\"" + Other + "\"");
        Require(wrongOwner != good, "wrong owner fixture differs");
        File.WriteAllText(path, wrongOwner);
        Reject(() => writer.Load(), CampaignStorageError.Incompatible);
        Console.WriteLine("PASS duplicate fields, backup recovery and incompatible saves");
    }

    static void TestConcurrency(string root)
    {
        var writer = new CampaignStore(root, Host, Rules);
        var other = new CampaignStore(root, Host, Rules);
        var initial = writer.LoadOrCreate(Guest);
        Exception errorA = null, errorB = null;
        var ready = new ManualResetEvent(false);
        var continueWrite = new ManualResetEvent(false);
        writer.OnWrite = replaced =>
        {
            if (!replaced)
            {
                ready.Set();
                if (!continueWrite.WaitOne(3000)) throw new IOException("timed out in test");
            }
        };
        var a = new Thread(() =>
        {
            try { writer.Commit(initial.Revision, Guid.NewGuid(), Guest, Host, 5, 7); }
            catch (Exception error) { errorA = error; }
        });
        var b = new Thread(() =>
        {
            try { other.Commit(initial.Revision, Guid.NewGuid(), Guest, Guest, 3, 8); }
            catch (Exception error) { errorB = error; }
        });
        a.Start();
        Require(ready.WaitOne(3000), "first writer reached replacement");
        b.Start();
        continueWrite.Set();
        a.Join();
        b.Join();
        ready.Dispose();
        continueWrite.Dispose();
        var rejected = errorB as CampaignStorageException;
        var current = writer.Load();
        Require(errorA == null && rejected != null && rejected.Reason == CampaignStorageError.Revision &&
            current.Revision == initial.Revision + 1 && current.Players[Host].Xp == 5 &&
            current.Players[Guest].Xp == 7, "concurrent commit serialized");
        Console.WriteLine("PASS simultaneous writers");
    }
}
