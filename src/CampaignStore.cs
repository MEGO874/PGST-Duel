using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;

namespace PGST
{
    [DataContract]
    internal sealed class CampaignDocument
    {
        [DataMember(Name = "schemaVersion", IsRequired = true)] public int SchemaVersion;
        [DataMember(Name = "worldId", IsRequired = true)] public Guid WorldId;
        [DataMember(Name = "hostSteamId", IsRequired = true)] public string HostSteamId;
        [DataMember(Name = "ruleset", IsRequired = true)] public string Ruleset;
        [DataMember(Name = "revision", IsRequired = true)] public long Revision;
        [DataMember(Name = "players", IsRequired = true)] public Dictionary<string, CampaignPlayer> Players;
        [DataMember(Name = "lastCommit", EmitDefaultValue = false)] public CampaignCommit LastCommit;
    }

    [DataContract]
    internal sealed class CampaignPlayer
    {
        [DataMember(Name = "xp", IsRequired = true)] public int Xp;
        [DataMember(Name = "wins", IsRequired = true)] public long Wins;
        [DataMember(Name = "losses", IsRequired = true)] public long Losses;
        [DataMember(Name = "draws", IsRequired = true)] public long Draws;
    }

    [DataContract]
    internal sealed class CampaignCommit
    {
        [DataMember(Name = "matchId", IsRequired = true)] public Guid MatchId;
        [DataMember(Name = "baseRevision", IsRequired = true)] public long BaseRevision;
        [DataMember(Name = "participants", IsRequired = true)] public string[] Participants;
        [DataMember(Name = "winner", IsRequired = true)] public string Winner;
        [DataMember(Name = "xpAwarded", IsRequired = true)] public int[] XpAwarded;
    }

    internal enum CampaignStorageError
    {
        Unavailable, Invalid, Incompatible, Revision, Replay
    }

    internal sealed class CampaignStorageException : IOException
    {
        internal readonly CampaignStorageError Reason;
        internal readonly long? BackupRevision;

        internal CampaignStorageException(CampaignStorageError reason, long? backupRevision = null)
            : base("Campaign save: " + reason)
        {
            Reason = reason;
            BackupRevision = backupRevision;
        }
    }

    internal sealed class CampaignStore
    {
        const int Version = 1;
        const int MaxBytes = 1024 * 1024;
        const int MaxPlayers = 2048;
        const long MaxRevision = long.MaxValue / 2;
        readonly string host;
        readonly string ruleset;
        readonly string directory;
        readonly string primary;
        readonly string backup;
        readonly string lockName;
#if TEST
        internal Action<bool> OnWrite { get; set; }
#endif

        internal CampaignStore(string savesRoot, string hostSteamId, string ruleset)
        {
            if (!ValidId(hostSteamId)) throw new ArgumentException("Invalid host ID.");
            if (String.IsNullOrEmpty(ruleset) || ruleset.Length > 80)
                throw new ArgumentException("Invalid ruleset.");
            host = hostSteamId;
            this.ruleset = ruleset;
            directory = Path.Combine(Path.GetFullPath(savesRoot), host);
            primary = Path.Combine(directory, "campaign.json");
            backup = primary + ".bak";
            using (var sha = SHA256.Create())
            {
                byte[] key = Encoding.UTF8.GetBytes(directory.ToUpperInvariant());
                lockName = @"Local\PGST-Campaign-" + BitConverter.ToString(sha.ComputeHash(key)).Replace("-", "");
            }
        }

        internal CampaignDocument Load()
        {
            return Locked(delegate { return RequirePrimary(false); });
        }

        internal CampaignDocument LoadOrCreate(string guestId)
        {
            CheckGuest(guestId);
            return Locked(delegate
            {
                var document = RequirePrimary(true);
                bool exists = document != null;
                if (!exists)
                {
                    document = new CampaignDocument
                    {
                        SchemaVersion = Version, WorldId = Guid.NewGuid(), HostSteamId = host,
                        Ruleset = ruleset, Players = new Dictionary<string, CampaignPlayer>(StringComparer.Ordinal)
                    };
                    document.Players.Add(host, new CampaignPlayer());
                }
                if (!document.Players.ContainsKey(guestId))
                {
                    document.Players.Add(guestId, new CampaignPlayer());
                    document.Revision++;
                    Write(document, exists, backup);
                }
                return document;
            });
        }

        internal CampaignDocument Commit(long baseRevision, Guid matchId, string guestId, string winner,
            int hostXpAward, int guestXpAward)
        {
            CheckGuest(guestId);
            if (matchId == Guid.Empty || baseRevision < 1 || hostXpAward < 0 || guestXpAward < 0 ||
                (winner != null && winner != host && winner != guestId))
                throw new ArgumentException("Invalid match result.");
            return Locked(delegate
            {
                var document = RequirePrimary(false);
                var previous = document.LastCommit;
                if (previous != null && previous.MatchId == matchId)
                {
                    if (previous.BaseRevision != baseRevision || previous.Participants[1] != guestId ||
                        previous.Winner != winner || previous.XpAwarded[0] != hostXpAward ||
                        previous.XpAwarded[1] != guestXpAward)
                        throw new CampaignStorageException(CampaignStorageError.Replay);
                    return document;
                }
                if (document.Revision != baseRevision || !document.Players.ContainsKey(guestId))
                    throw new CampaignStorageException(CampaignStorageError.Revision);
                var hostPlayer = document.Players[host];
                var guestPlayer = document.Players[guestId];
                ApplyAward(hostPlayer, host, winner, hostXpAward);
                ApplyAward(guestPlayer, guestId, winner, guestXpAward);
                document.Revision++;
                document.LastCommit = new CampaignCommit
                {
                    MatchId = matchId, BaseRevision = baseRevision, Participants = new[] { host, guestId },
                    Winner = winner, XpAwarded = new[] { hostXpAward, guestXpAward }
                };
                return Write(document, true, backup);
            });
        }

        internal CampaignDocument RecoverBackup()
        {
            return Locked(delegate
            {
                bool invalidPrimary = false;
                CampaignDocument current = null;
                try { current = Read(primary); }
                catch (CampaignStorageException error)
                {
                    if (error.Reason != CampaignStorageError.Invalid) throw;
                    invalidPrimary = true;
                }
                if (current != null) return current;
                var recovery = Read(backup);
                if (recovery == null) throw new CampaignStorageException(CampaignStorageError.Invalid);
                // Normal replacement leaves the preceding revision in the backup.
                recovery.Revision += 2;
                string archive = Path.Combine(directory, "campaign.damaged-" + Guid.NewGuid().ToString("N") + ".json");
                return Write(recovery, invalidPrimary, archive);
            });
        }

        static bool ValidId(string id)
        {
            ulong value;
            return !String.IsNullOrEmpty(id) && id.Length <= 20 &&
                UInt64.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value != 0 && value.ToString(CultureInfo.InvariantCulture) == id;
        }

        void CheckGuest(string guestId)
        {
            if (!ValidId(guestId) || guestId == host) throw new ArgumentException("Invalid guest ID.");
        }

        static void ApplyAward(CampaignPlayer player, string id, string winner, int award)
        {
            if (award > Int32.MaxValue - player.Xp)
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            player.Xp += award;
            if (winner == null) player.Draws++;
            else if (winner == id) player.Wins++;
            else player.Losses++;
        }

        CampaignDocument RequirePrimary(bool allowCreate)
        {
            CampaignDocument document;
            try { document = Read(primary); }
            catch (CampaignStorageException error)
            {
                if (error.Reason != CampaignStorageError.Invalid) throw;
                throw new CampaignStorageException(CampaignStorageError.Invalid, CheckedBackupRevision());
            }
            if (document != null) return document;
            // File.Exists hides permission errors. Probe the backup before creating a new world.
            var previous = Read(backup);
            if (previous != null || !allowCreate)
                throw new CampaignStorageException(CampaignStorageError.Invalid,
                    previous == null ? (long?)null : previous.Revision);
            return null;
        }

        long? CheckedBackupRevision()
        {
            try
            {
                var previous = Read(backup);
                return previous == null ? (long?)null : previous.Revision;
            }
            catch (CampaignStorageException) { return null; }
        }

        T Locked<T>(Func<T> action)
        {
            try
            {
                using (var mutex = new Mutex(false, lockName))
                {
                    bool owned = false;
                    try
                    {
                        try { owned = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                        catch (AbandonedMutexException) { owned = true; }
                        if (!owned) throw new CampaignStorageException(CampaignStorageError.Unavailable);
                        CheckPath(directory);
                        return action();
                    }
                    finally { if (owned) mutex.ReleaseMutex(); }
                }
            }
            catch (CampaignStorageException) { throw; }
            catch (IOException) { throw new CampaignStorageException(CampaignStorageError.Unavailable); }
            catch (UnauthorizedAccessException) { throw new CampaignStorageException(CampaignStorageError.Unavailable); }
        }

        static void CheckPath(string path)
        {
            for (string part = path; part != null; part = Path.GetDirectoryName(part))
            {
                try
                {
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                        throw new CampaignStorageException(CampaignStorageError.Unavailable);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(CampaignDocument),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        }

        CampaignDocument Read(string path)
        {
            CheckPath(path);
            byte[] bytes;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length < 2 || stream.Length > MaxBytes)
                        throw new CampaignStorageException(CampaignStorageError.Invalid);
                    bytes = new byte[(int)stream.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int count = stream.Read(bytes, read, bytes.Length - read);
                        if (count == 0) throw new CampaignStorageException(CampaignStorageError.Invalid);
                        read += count;
                    }
                    if (stream.ReadByte() != -1) throw new CampaignStorageException(CampaignStorageError.Invalid);
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }

            try
            {
                CheckJson(bytes);
                using (var stream = new MemoryStream(bytes))
                {
                    var document = (CampaignDocument)Serializer().ReadObject(stream);
                    Validate(document);
                    return document;
                }
            }
            catch (SerializationException) { throw new CampaignStorageException(CampaignStorageError.Invalid); }
            catch (XmlException) { throw new CampaignStorageException(CampaignStorageError.Invalid); }
            catch (FormatException) { throw new CampaignStorageException(CampaignStorageError.Invalid); }
            catch (OverflowException) { throw new CampaignStorageException(CampaignStorageError.Invalid); }
        }

        static void CheckJson(byte[] bytes)
        {
            var xml = new XmlDocument { XmlResolver = null };
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas()))
                xml.Load(reader);
            XmlElement root = xml.DocumentElement;
            if (root == null || root.GetAttribute("type") != "object")
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            CheckUniqueNames(root);
            var schema = root["schemaVersion"];
            int version;
            if (schema == null || schema.GetAttribute("type") != "number" ||
                !Int32.TryParse(schema.InnerText, NumberStyles.None, CultureInfo.InvariantCulture, out version))
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            if (Version != version) throw new CampaignStorageException(CampaignStorageError.Incompatible);
            CheckMembers(root, "schemaVersion", "worldId", "hostSteamId", "ruleset", "revision", "players", "lastCommit");
            var players = root["players"];
            CheckType(players, "object");
            CheckType(root["revision"], "number");
            CheckType(root["hostSteamId"], "string");
            CheckType(root["ruleset"], "string");
            CheckType(root["worldId"], "string");
            foreach (XmlElement player in players.ChildNodes)
            {
                CheckType(player, "object");
                CheckMembers(player, "xp", "wins", "losses", "draws");
                foreach (XmlElement n in player.ChildNodes) CheckType(n, "number");
            }
            var commit = root["lastCommit"];
            if (commit == null) return;
            CheckType(commit, "object");
            CheckMembers(commit, "matchId", "baseRevision", "participants", "winner", "xpAwarded");
            CheckType(commit["matchId"], "string");
            CheckType(commit["baseRevision"], "number");
            CheckType(commit["participants"], "array");
            CheckType(commit["xpAwarded"], "array");
            if (commit["winner"] == null) throw new CampaignStorageException(CampaignStorageError.Invalid);
            CheckType(commit["winner"], commit["winner"].GetAttribute("type") == "null" ? "null" : "string");
            foreach (XmlElement p in commit["participants"].ChildNodes) CheckType(p, "string");
            foreach (XmlElement n in commit["xpAwarded"].ChildNodes) CheckType(n, "number");
        }

        static void CheckType(XmlElement node, string type)
        {
            if (node == null || node.GetAttribute("type") != type)
                throw new CampaignStorageException(CampaignStorageError.Invalid);
        }

        static void CheckMembers(XmlElement node, params string[] members)
        {
            foreach (XmlElement child in node.ChildNodes)
                if (Array.IndexOf(members, Name(child)) < 0)
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
        }

        static string Name(XmlElement node)
        {
            return node.HasAttribute("item") ? node.GetAttribute("item") : node.LocalName;
        }

        static void CheckUniqueNames(XmlElement node)
        {
            string type = node.GetAttribute("type");
            if (type != "object" && type != "array") return;
            var keys = type == "object" ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (XmlElement child in node.ChildNodes)
            {
                if (keys != null && !keys.Add(Name(child)))
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
                CheckUniqueNames(child);
            }
        }

        void Validate(CampaignDocument document)
        {
            if (document == null) throw new CampaignStorageException(CampaignStorageError.Invalid);
            if (document.SchemaVersion != Version || document.HostSteamId != host || document.Ruleset != ruleset)
                throw new CampaignStorageException(CampaignStorageError.Incompatible);
            if (document.WorldId == Guid.Empty || document.Revision < 1 || document.Revision > MaxRevision ||
                document.Players == null || document.Players.Count < 2 || document.Players.Count > MaxPlayers ||
                !document.Players.ContainsKey(host))
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            long wins = 0, losses = 0, draws = 0;
            foreach (var pair in document.Players)
            {
                var p = pair.Value;
                if (!ValidId(pair.Key) || p == null || p.Xp < 0 || p.Wins < 0 || p.Losses < 0 || p.Draws < 0 ||
                    p.Wins > document.Revision || p.Losses > document.Revision - p.Wins ||
                    p.Draws > document.Revision - p.Wins - p.Losses)
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
                if (p.Wins > document.Revision - wins || p.Losses > document.Revision - losses ||
                    p.Draws > 2 * document.Revision - draws)
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
                wins += p.Wins;
                losses += p.Losses;
                draws += p.Draws;
            }
            if (wins != losses || draws % 2 != 0 || wins + draws / 2 > document.Revision)
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            var c = document.LastCommit;
            if (c == null)
            {
                if (wins != 0 || draws != 0) throw new CampaignStorageException(CampaignStorageError.Invalid);
                return;
            }
            if (c.MatchId == Guid.Empty || c.BaseRevision < 1 || c.BaseRevision >= document.Revision ||
                c.Participants == null || c.Participants.Length != 2 || c.Participants[0] != host ||
                !ValidId(c.Participants[1]) || c.Participants[1] == host || !document.Players.ContainsKey(c.Participants[1]) ||
                (c.Winner != null && c.Winner != host && c.Winner != c.Participants[1]) ||
                c.XpAwarded == null || c.XpAwarded.Length != 2)
                throw new CampaignStorageException(CampaignStorageError.Invalid);
            for (int i = 0; i < 2; i++)
            {
                string id = c.Participants[i];
                var player = document.Players[id];
                if (c.XpAwarded[i] < 0 || c.XpAwarded[i] > player.Xp ||
                    (c.Winner == null ? player.Draws : c.Winner == id ? player.Wins : player.Losses) < 1)
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
            }
        }

        CampaignDocument Write(CampaignDocument document, bool replace, string replacementBackup)
        {
            Validate(document);
            Directory.CreateDirectory(directory);
            CheckPath(replacementBackup);
            string temp = Path.Combine(directory, "campaign-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Serializer().WriteObject(stream, document);
                    stream.Flush(true);
                }
                var checkedDocument = Read(temp);
                if (checkedDocument == null || !SameWrite(document, checkedDocument))
                    throw new CampaignStorageException(CampaignStorageError.Invalid);
#if TEST
                if (OnWrite != null) OnWrite(false);
#endif
                try
                {
                    if (replace) File.Replace(temp, primary, replacementBackup);
                    else File.Move(temp, primary);
#if TEST
                    if (OnWrite != null) OnWrite(true);
#endif
                }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                    var persisted = Read(primary);
                    if (persisted == null || !SameWrite(document, persisted)) throw;
                }
                return checkedDocument;
            }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static bool SameWrite(CampaignDocument a, CampaignDocument b)
        {
            if (a.WorldId != b.WorldId || a.Revision != b.Revision || a.Players.Count != b.Players.Count)
                return false;
            var aCommit = a.LastCommit;
            var bCommit = b.LastCommit;
            if (aCommit == null ? bCommit != null :
                bCommit == null || aCommit.MatchId != bCommit.MatchId || aCommit.Winner != bCommit.Winner ||
                aCommit.BaseRevision != bCommit.BaseRevision || aCommit.Participants[1] != bCommit.Participants[1] ||
                aCommit.XpAwarded[0] != bCommit.XpAwarded[0] || aCommit.XpAwarded[1] != bCommit.XpAwarded[1]) return false;
            foreach (var pair in a.Players)
            {
                CampaignPlayer other;
                var p = pair.Value;
                if (!b.Players.TryGetValue(pair.Key, out other) || p.Xp != other.Xp || p.Wins != other.Wins ||
                    p.Losses != other.Losses || p.Draws != other.Draws)
                    return false;
            }
            return true;
        }
    }
}
