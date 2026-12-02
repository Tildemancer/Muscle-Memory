using System;

namespace AutoCraft
{
    // Clay form clicks on one layer, as flat 16x16 arrays with i = x * 16 + z
    // A click is mode * 512 + (remove ? 256 : 0) + i; modes 0-2 are 1x1, 2x2 and 3x3 brushes, 3 copies the layer below
    // No System.Linq, the game's mod compiler doesn't reference it
    public static class Clay
    {
        public const int Copy = 1536;

        // Best net click, removes first so the form gets clay back
        // Adds only when canAdd, since adding to an empty form takes clay from the hand
        // -1 when nothing helps
        public static int Next(bool[] cur, bool[] t, bool[] below, bool canAdd)
        {
            int[] b = Bounds(t), buf = new int[9];
            int filled = 0;
            foreach (bool f in cur) if (f) filled++;
            int best = Best(cur, t, below, b, buf, true, filled);
            return best >= 0 || !canAdd ? best : Best(cur, t, below, b, buf, false, filled);
        }

        static int Best(bool[] cur, bool[] t, bool[] below, int[] b, int[] buf, bool remove, int filled)
        {
            int best = -1, score = 0, least = 0;
            for (int c = 0; c <= Copy; c++)
            {
                if (c % 512 >= 256 != remove) continue;
                int n = Cells(cur, below, b, c, buf), f = 0;
                for (int k = 0; k < n; k++) if (t[buf[k]] != remove) f++;
                // Emptying the bottom layer would make the game delete the form
                if (remove && below == null && n == filled) continue;
                int s = n - f;
                if (f - s > score || (f - s == score && score > 0 && s < least)) { best = c; score = f - s; least = s; }
            }
            return best;
        }

        // (added - removed)
        public static int Apply(bool[] cur, bool[] t, bool[] below, int c)
        {
            int[] buf = new int[9];
            int n = Cells(cur, below, Bounds(t), c, buf);
            bool add = c % 512 < 256;
            for (int k = 0; k < n; k++) cur[buf[k]] = add;
            return add ? n : -n;
        }

        // Adds stay inside the layer's bounds, removes inside the block
        static int Cells(bool[] cur, bool[] below, int[] b, int c, int[] into)
        {
            int n = 0, mode = c / 512, ax = c % 256 / 16, az = c % 16;
            bool add = c % 512 < 256;
            if (mode == 3)
            {
                for (int i = 0; i < 256 && n < 4; i++) if (below != null && below[i] && !cur[i]) into[n++] = i;
                return n;
            }
            for (int x = ax - (mode + 1) / 2; x <= ax + mode / 2; x++)
                for (int z = az - (mode + 1) / 2; z <= az + mode / 2; z++)
                    if ((add ? x >= b[0] && x <= b[1] && z >= b[2] && z <= b[3] : x >= 0 && x < 16 && z >= 0 && z < 16) && cur[x * 16 + z] != add) into[n++] = x * 16 + z;
            return n;
        }

        public static bool[] Slice(bool[,,] a, int y)
        {
            var l = new bool[256];
            for (int i = 0; i < 256; i++) l[i] = a[i / 16, y, i % 16];
            return l;
        }

        // The recipe layer's x/z extent, always including 8, 8
        static int[] Bounds(bool[] t)
        {
            int[] b = { 8, 8, 8, 8 };
            for (int i = 0; i < 256; i++)
                if (t[i]) { b[0] = Math.Min(b[0], i / 16); b[1] = Math.Max(b[1], i / 16); b[2] = Math.Min(b[2], i % 16); b[3] = Math.Max(b[3], i % 16); }
            return b;
        }
    }
}
