using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace PGST
{
    internal sealed class CampaignCoordinator
    {
        public const string Ruleset = "pgst-27263398-normal-v1";
        public const int MaxMessage = 1024, MaxLocal = 8192;
        const int Waiting = 0, Scene = 1, Applying = 2, Playing = 3, Final = 4, Saving = 5;
        const int Saved = 6, DiskError = 7, Mismatch = 8, Recovery = 9, Next = 10;
        readonly int role;
        readonly Func<ulong,CampaignStore> openStore;
        string hostId, guestId;
        ulong hostNumber;
        CampaignStore store;
        CampaignDocument document;
        Task<CampaignDocument> commitTask;
        ProgressionRules rules;
        ProgressionStats own, opponent, previous;
        string remoteFingerprint;
        string[] remoteApplied, localApplied, remoteFinal, localFinal;
        Guid matchId;
        long revision, baseRevision, backupRevision;
        int phase, generation, ownXp, opponentXp, award, guestAward;
        bool connected, hello, localNext, guestNext;

        public CampaignCoordinator(int role, Func<ulong,CampaignStore> openStore)
        {
            if (role != 1 && role != 2) throw new ArgumentOutOfRangeException("role");
            if (role == 1 && openStore == null) throw new ArgumentNullException("openStore");
            this.role = role;
            this.openStore = openStore;
        }

        public void Open(ulong host, ulong guest)
        {
            if (host == 0 || guest == 0 || host == guest) throw new ArgumentException("Invalid campaign participants.");
            Close();
            connected = true;
            hostNumber = host;
            hostId = host.ToString(CultureInfo.InvariantCulture);
            guestId = guest.ToString(CultureInfo.InvariantCulture);
            if (role == 1) StartMatch(Guid.NewGuid());
        }

        public void Close()
        {
            if (commitTask != null) FinishCommit();
            connected = false;
            hello = false;
            store = null;
            document = null;
            StartMatch(Guid.Empty);
        }

        void StartMatch(Guid id)
        {
            ++generation;
            matchId = id;
            revision = baseRevision = backupRevision = 0;
            phase = Waiting;
            ownXp = opponentXp = award = guestAward = 0;
            own = opponent = previous = null;
            localApplied = remoteApplied = localFinal = remoteFinal = null;
            remoteFingerprint = null;
            localNext = guestNext = false;
            rules = null;
        }

        void Load(bool recover)
        {
            try
            {
                if (store == null) store = openStore(hostNumber);
                if (recover) store.RecoverBackup();
                document = store.LoadOrCreate(guestId);
                baseRevision = revision = document.Revision;
                ownXp = document.Players[hostId].Xp;
                opponentXp = document.Players[guestId].Xp;
                phase = Scene;
            }
            catch (CampaignStorageException error)
            {
                backupRevision = error.BackupRevision.GetValueOrDefault();
                phase = error.BackupRevision.HasValue ? Recovery : DiskError;
            }
            catch (IOException) { phase = DiskError; }
            catch (UnauthorizedAccessException) { phase = DiskError; }
        }

        public string LocalState
        {
            get
            {
                return string.Join(",", new[] {
                    "5", N(generation), N(phase), N(phase == Recovery ? backupRevision : revision),
                    N(ownXp), N(opponentXp), N(Level(own)), N(Limit(own)), N(Hand(own)),
                    N(Draws(own)), N(own == null ? 0 : own.NextXp), N(Level(opponent)),
                    N(Limit(opponent)), N(Hand(opponent)), N(Draws(opponent)),
                    N(opponent == null ? 0 : opponent.NextXp), N(award), N(Level(previous)),
                    N(Limit(previous)), N(Hand(previous)), N(Draws(previous))
                });
            }
        }

        public string Outbound
        {
            get
            {
                if (!connected) return null;
                if (role == 2 && matchId == Guid.Empty) return "hello";
                if (role == 1 && phase == Waiting) return null;
                return role == 1 ? HostState() : GuestState();
            }
        }

        string HostState()
        {
            ProgressionStats oldGuest = rules == null ? null :
                rules.Resolve(opponentXp - (phase == Saved ? guestAward : 0));
            return string.Join(",", new[] {
                "H", matchId.ToString("N"), N(baseRevision), N(phase),
                rules == null ? "-" : rules.Fingerprint, N(opponentXp), N(Level(own)), N(Limit(own)),
                N(Level(opponent)), N(Limit(opponent)), N(Hand(opponent)), N(Draws(opponent)),
                N(opponent == null ? 0 : opponent.NextXp), N(guestAward), N(Level(oldGuest)),
                N(Limit(oldGuest)), N(Hand(oldGuest)), N(Draws(oldGuest)), N(revision)
            });
        }

        string GuestState()
        {
            int sentPhase = phase == Mismatch ? Mismatch : localNext ? Next :
                phase == Saved ? Saved : localFinal != null ? Final :
                localApplied != null ? Applying : Scene;
            string header = string.Join(",", new[] { "G", matchId.ToString("N"), N(baseRevision),
                N(sentPhase), rules == null ? "-" : rules.Fingerprint });
            if (sentPhase == Applying) return header + "," + string.Join(",", localApplied);
            if (sentPhase == Final) return header + "," + string.Join(",", localFinal);
            return header;
        }

        public void Local(string payload)
        {
            if (!connected || matchId == Guid.Empty || payload == null || payload.Length > MaxLocal) return;
            string[] fields = payload.Split(',');
            if (fields.Length < 2 || fields[1] != N(generation)) return;
            string[] values;
            switch (fields[0])
            {
                case "rules":
                    if (phase != Scene && phase != Applying) return;
                    var nextRules = ProgressionRules.Parse(fields, 2);
                    if (nextRules == null || (rules != null && nextRules.Fingerprint != rules.Fingerprint))
                    {
                        phase = Mismatch;
                        return;
                    }
                    rules = nextRules;
                    if (role == 2 && remoteFingerprint != null && rules.Fingerprint != remoteFingerprint)
                        phase = Mismatch;
                    break;
                case "applied":
                    if (phase != Applying || fields.Length != 6) return;
                    values = Slice(fields, 2);
                    if (!AppliedMatches(values, role))
                    {
                        phase = Mismatch;
                        return;
                    }
                    localApplied = values;
                    break;
                case "final":
                    if ((phase != Playing && phase != Final) || !ValidFinal(fields, 2)) return;
                    values = Slice(fields, 2);
                    if (localFinal != null && !Same(localFinal, values))
                    {
                        phase = Mismatch;
                        return;
                    }
                    localFinal = values;
                    phase = Final;
                    break;
                case "retry":
                    if (role != 1 || phase != DiskError || fields.Length != 2) return;
                    if (document == null) Load(false);
                    else phase = Final;
                    break;
                case "recover":
                    if (role != 1 || phase != Recovery || fields.Length != 2) return;
                    Load(true);
                    break;
                case "next":
                    if (phase != Saved || fields.Length != 2) return;
                    localNext = true;
                    break;
                default:
                    return;
            }
            AdvanceHost();
        }

        public void Receive(string payload)
        {
            if (!connected || payload == null || payload.Length > MaxMessage) return;
            if (role == 1 && payload == "hello")
            {
                if (!hello)
                {
                    hello = true;
                    Load(false);
                }
                return;
            }
            string[] fields = payload.Split(',');
            Guid id;
            long rev;
            int state;
            string direction = role == 1 ? "G" : "H";
            if (fields.Length < 5 || fields[0] != direction || !Guid.TryParseExact(fields[1], "N", out id) ||
                id == Guid.Empty || !ReadRevision(fields[2], out rev) || !Read(fields[3], Scene, Next, out state) ||
                !ValidHash(fields[4])) return;
            if (role == 1)
                ReceiveGuest(fields, id, rev, state);
            else
                ReceiveHost(fields, id, rev, state);
        }

        public void Tick()
        {
            if (commitTask != null && commitTask.IsCompleted) FinishCommit();
        }

        void ReceiveGuest(string[] fields, Guid id, long rev, int state)
        {
            if (!hello || id != matchId || rev != baseRevision) return;
            if (state == Mismatch && fields.Length == 5 && phase < Saved)
            {
                phase = Mismatch;
                return;
            }
            if (state == Next && fields.Length == 5 && phase == Saved)
                guestNext = true;
            if (phase >= Applying && phase <= Final && state >= Applying && state <= Final &&
                (rules == null || fields[4] != rules.Fingerprint))
            {
                phase = Mismatch;
                return;
            }
            if (phase == Scene || phase == Applying)
            {
                if (fields[4] != "-") remoteFingerprint = fields[4];
                if (state == Applying && fields.Length == 9) remoteApplied = Slice(fields, 5);
            }
            if ((phase == Playing || phase == Final) && state == Final && ValidFinal(fields, 5))
            {
                var values = Slice(fields, 5);
                if (remoteFinal != null && !Same(remoteFinal, values))
                {
                    phase = Mismatch;
                    return;
                }
                remoteFinal = values;
            }
            AdvanceHost();
        }

        void ReceiveHost(string[] f, Guid id, long rev, int state)
        {
            int xp, hLevel, hLimit, gLevel, gLimit, hand, draws, next, earned;
            int oldLevel, oldLimit, oldHand, oldDraws;
            long liveRevision;
            if (f.Length != 19 || state == Next ||
                !Read(f[5],0,int.MaxValue,out xp) || !Read(f[6],0,512,out hLevel) ||
                !Read(f[7],0,100,out hLimit) || !Read(f[8],0,512,out gLevel) ||
                !Read(f[9],0,100,out gLimit) || !Read(f[10],0,100,out hand) ||
                !Read(f[11],0,hand,out draws) || !Read(f[12],-1,int.MaxValue,out next) ||
                !Read(f[13],0,xp,out earned) || !Read(f[14],0,512,out oldLevel) ||
                !Read(f[15],0,100,out oldLimit) || !Read(f[16],0,100,out oldHand) ||
                !Read(f[17],0,oldHand,out oldDraws) || !ReadRevision(f[18],out liveRevision)) return;
            if (matchId != id)
            {
                if (matchId != Guid.Empty && (!localNext || phase != Saved || rev < revision)) return;
                StartMatch(id);
            }
            else if (baseRevision != rev && phase != DiskError && phase != Recovery) return;
            if (phase == Mismatch) return;
            if (phase == Saved && state != Saved) return;
            if ((state == Saved && (localFinal == null || liveRevision <= rev ||
                xp-earned != ownXp-(phase == Saved ? award : 0))) ||
                (state >= Scene && state < Saved && liveRevision != rev))
            {
                phase = Mismatch;
                return;
            }
            if (f[4] != "-")
            {
                remoteFingerprint = f[4];
                if (rules != null && rules.Fingerprint != remoteFingerprint)
                {
                    phase = Mismatch;
                    return;
                }
            }
            if (state >= Applying && state <= Saved)
            {
                if (rules == null || hLimit == 0 || gLimit == 0 || hand == 0) return;
                var expected = rules.Resolve(xp);
                if (!rules.IsLimitForLevel(hLevel,hLimit) ||
                    expected.Level != gLevel || expected.Limit != gLimit || expected.Hand != hand ||
                    expected.Draws != draws || expected.NextXp != next)
                {
                    phase = Mismatch;
                    return;
                }
                own = expected;
                opponent = new ProgressionStats(hLevel,hLimit,0,0,0);
            }
            if (state >= Final && state <= Saving && localFinal == null) return;
            baseRevision = rev;
            revision = liveRevision;
            ownXp = xp;
            award = earned;
            previous = new ProgressionStats(oldLevel,oldLimit,oldHand,oldDraws,0);
            phase = state == Playing && localFinal != null ? Final : state;
        }

        void AdvanceHost()
        {
            if (role != 1) return;
            if (phase == Scene && rules != null && remoteFingerprint != null)
            {
                if (rules.Fingerprint != remoteFingerprint)
                {
                    phase = Mismatch;
                    return;
                }
                own = rules.Resolve(ownXp);
                opponent = rules.Resolve(opponentXp);
                phase = Applying;
            }
            if (phase == Applying && localApplied != null && remoteApplied != null)
                phase = AppliedMatches(remoteApplied, 2) ? Playing : Mismatch;
            if (phase == Final && localFinal != null && remoteFinal != null)
            {
                if (Same(localFinal, remoteFinal)) Commit();
                else phase = Mismatch;
            }
            if (phase == Saved && localNext && guestNext)
            {
                StartMatch(Guid.NewGuid());
                Load(false);
            }
        }

        void Commit()
        {
            phase = Saving;
            string winner = localFinal[7] == "1" ? hostId : localFinal[7] == "2" ? guestId : null;
            int a = rules.Award(ownXp, Int32.Parse(localFinal[8], CultureInfo.InvariantCulture));
            int b = rules.Award(opponentXp, Int32.Parse(localFinal[9], CultureInfo.InvariantCulture));
            CampaignStore target = store;
            long originalRevision = baseRevision;
            Guid id = matchId;
            string guest = guestId;
            commitTask = Task.Run(() => target.Commit(originalRevision, id, guest, winner, a, b));
        }

        void FinishCommit()
        {
            try
            {
                var written = commitTask.GetAwaiter().GetResult();
                previous = own;
                document = written;
                revision = written.Revision;
                award = written.LastCommit.XpAwarded[0];
                guestAward = written.LastCommit.XpAwarded[1];
                ownXp = written.Players[hostId].Xp;
                opponentXp = written.Players[guestId].Xp;
                own = rules.Resolve(ownXp);
                opponent = rules.Resolve(opponentXp);
                phase = Saved;
            }
            catch (CampaignStorageException error)
            {
                phase = error.Reason == CampaignStorageError.Unavailable ? DiskError : Mismatch;
            }
            catch (IOException) { phase = DiskError; }
            catch (UnauthorizedAccessException) { phase = DiskError; }
            finally { commitTask = null; }
        }

        bool AppliedMatches(string[] values, int seat)
        {
            if (own == null || opponent == null || values.Length != 4) return false;
            ProgressionStats a = role == 1 ? own : opponent, b = role == 1 ? opponent : own;
            ProgressionStats who = seat == 1 ? a : b;
            return values[0] == N(a.Limit) && values[1] == N(b.Limit) &&
                values[2] == N(who.Hand) && values[3] == N(who.Draws);
        }

        static bool ValidFinal(string[] fields, int at)
        {
            int value;
            return fields.Length == at + 10 &&
                Read(fields[at],1,10000,out value) && Read(fields[at+1],0,10000,out value) &&
                Read(fields[at+2],0,int.MaxValue,out value) && Read(fields[at+3],0,500,out value) &&
                Read(fields[at+4],0,500,out value) && Read(fields[at+5],1,100,out value) &&
                Read(fields[at+6],1,100,out value) && Read(fields[at+7],1,3,out value) &&
                Read(fields[at+8],0,1000000,out value) && Read(fields[at+9],0,1000000,out value);
        }

        static bool ValidHash(string value)
        {
            if (value == "-") return true;
            if (value.Length != 64) return false;
            foreach (char c in value)
                if (!(c >= '0' && c <= '9') && !(c >= 'A' && c <= 'F')) return false;
            return true;
        }
        static bool ReadRevision(string text, out long value)
        {
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && N(value) == text;
        }
        static bool Read(string text,int min,int max,out int value)
        {
            return ProgressionRules.ReadNumber(text,min,max,out value);
        }
        static string[] Slice(string[] fields,int origin)
        {
            var values = new string[fields.Length-origin];
            Array.Copy(fields,origin,values,0,values.Length);
            return values;
        }
        static bool Same(string[] left,string[] right)
        {
            return string.Join(",",left) == string.Join(",",right);
        }
        static string N(long value) { return ProgressionRules.Format(value); }
        static int Level(ProgressionStats p) { return p == null ? 0 : p.Level; }
        static int Limit(ProgressionStats p) { return p == null ? 0 : p.Limit; }
        static int Hand(ProgressionStats p) { return p == null ? 0 : p.Hand; }
        static int Draws(ProgressionStats p) { return p == null ? 0 : p.Draws; }
    }
}
