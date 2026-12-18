using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PGST
{
    internal sealed class ProgressionStats
    {
        public readonly int Level, Limit, Hand, Draws, NextXp;
        public ProgressionStats(int level, int limit, int hand, int draws, int nextXp)
        {
            Level = level;
            Limit = limit;
            Hand = hand;
            Draws = draws;
            NextXp = nextXp;
        }
    }

    internal sealed class ProgressionRules
    {
        const int MaxLevels = 256;
        readonly int numerator, denominator, first;
        readonly int[,] rows;
        public readonly string Fingerprint;

        ProgressionRules(int numerator, int denominator, int first, int[,] rows, string fingerprint)
        {
            this.numerator = numerator;
            this.denominator = denominator;
            this.first = first;
            this.rows = rows;
            Fingerprint = fingerprint;
        }

        internal static bool ReadNumber(string text, int low, int high, out int value)
        {
            return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) &&
                value >= low && value <= high && Format(value) == text;
        }

        internal static string Format(long value) { return value.ToString(CultureInfo.InvariantCulture); }

        public static ProgressionRules Parse(string[] fields, int offset)
        {
            int length = fields.Length - offset - 3;
            if (length < 4 || length > MaxLevels * 4 || length % 4 != 0) return null;
            int num, den, first;
            if (!ReadNumber(fields[offset], 1, 100000, out num) ||
                !ReadNumber(fields[offset+1], 1, 100000, out den) ||
                !ReadNumber(fields[offset+2], 0, MaxLevels, out first)) return null;
            var rows = new int[length/4,4];
            int previous = -1;
            for (int i = 0; i < rows.GetLength(0); ++i)
            {
                int at = offset + 3 + i * 4;
                int xp, limit, hand, draws;
                if (!ReadNumber(fields[at], previous+1, int.MaxValue-1, out xp) ||
                    !ReadNumber(fields[at+1], 1, 100, out limit) ||
                    !ReadNumber(fields[at+2], 1, 100, out hand) ||
                    !ReadNumber(fields[at+3], 0, hand, out draws)) return null;
                if (i == 0 && xp != 0) return null;
                rows[i,0]=xp;
                rows[i,1]=limit;
                rows[i,2]=hand;
                rows[i,3]=draws;
                previous=xp;
            }
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(
                    string.Join(",", fields, offset, fields.Length-offset)))).Replace("-", "");
            return new ProgressionRules(num, den, first, rows, hash);
        }

        public ProgressionStats Resolve(int xp)
        {
            int i = 0, last = rows.GetLength(0)-1;
            while (i < last && rows[i+1,0] <= xp) ++i;
            return new ProgressionStats(first+i, rows[i,1], rows[i,2], rows[i,3],
                i < last ? rows[i+1,0]-xp : -1);
        }

        public bool IsLimitForLevel(int level, int limit)
        {
            int index = level-first;
            return index >= 0 && index < rows.GetLength(0) && rows[index,1] == limit;
        }

        public int Award(int xp, int consumed)
        {
            return (int)Math.Min((long)consumed*numerator/denominator, int.MaxValue-(long)xp);
        }
    }
}
