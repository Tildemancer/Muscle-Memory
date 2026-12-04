using System;
using System.Collections.Generic;

namespace AutoCraft
{
    // Clay form clicks on one layer, as flat 16x16 arrays with i = x * 16 + z
    // A click is mode * 512 + (remove ? 256 : 0) + i; modes 0-2 are 1x1, 2x2 and 3x3 brushes, 3 copies the layer below
    // No System.Linq, the game's mod compiler doesn't reference it
    public static class Clay
    {
        public const int Copy = 1536;
        static readonly int[] Dx = { -1, 1, 0, 0 }, Dz = { 0, 0, -1, 1 };

        // The whole piece's clicks from form v with pool clay in it to recipe r, as layer * 2048 + click; null when it can't be done
        // Lumps are free, so by default each layer takes its fewest clicks; leastClay takes the fewest lumps, then clicks
        public static List<int> Plan(bool[,,] v, bool[,,] r, int last, int pool, bool leastClay)
        {
            // Per layer, each pool it can end with: fewest lumps, then clicks, and the way and pool that got there
            var ends = new Dictionary<int, (int Lumps, int Clicks, int Way, int From)>[16];
            var ways = new List<List<int>>[16];
            var at = new Dictionary<int, (int Lumps, int Clicks, int Way, int From)> { [pool] = (0, 0, -1, 0) };
            bool[] below = null;
            for (int y = 0; y < 16; y++)
            {
                bool[] cur = Slice(v, y), t = Slice(r, y);
                ways[y] = Ways(cur, t, below, last, !leastClay);
                if (ways[y].Count == 0) return null;
                if (!leastClay) ways[y].RemoveRange(0, ways[y].Count - 1);
                var next = new Dictionary<int, (int Lumps, int Clicks, int Way, int From)>();
                for (int w = 0; w < ways[y].Count; w++)
                {
                    // The change to the pool per click, a dry add taking a lump first
                    var c = (bool[])cur.Clone();
                    var used = new List<int>();
                    foreach (int k in ways[y][w]) used.Add(Apply(c, t, below, k));
                    foreach (var (p, s) in at)
                    {
                        int q = p, lumps = s.Lumps;
                        foreach (int u in used)
                        {
                            if (u > 0 && q <= 0) { q += 25; lumps++; }
                            q -= u;
                        }
                        int clicks = s.Clicks + ways[y][w].Count;
                        if (!next.TryGetValue(q, out var o) || lumps < o.Lumps || (lumps == o.Lumps && clicks < o.Clicks)) next[q] = (lumps, clicks, w, p);
                    }
                }
                ends[y] = at = next;
                // The next layer starts from the shortest way's last click
                var shortest = ways[y][0];
                foreach (var w in ways[y]) if (w.Count < shortest.Count) shortest = w;
                foreach (int k in shortest) if (k < Copy) last = k % 256;
                below = t;
            }
            int end = 0;
            (int Lumps, int Clicks) best = (int.MaxValue, 0);
            foreach (var (p, s) in at)
                if (s.Lumps < best.Lumps || (s.Lumps == best.Lumps && s.Clicks < best.Clicks)) { best = (s.Lumps, s.Clicks); end = p; }
            var plan = new List<int>();
            for (int y = 15; y >= 0; y--)
            {
                var s = ends[y][end];
                for (int k = ways[y][s.Way].Count - 1; k >= 0; k--) plan.Add(y * 2048 + ways[y][s.Way][k]);
                end = s.From;
            }
            plan.Reverse();
            return plan;
        }

        // Each way to build a layer: clean, or its holes filled 1-3 cells in or whole and then carved
        // Each way kept is shorter than the clean one, which uses the least clay; with fewest, shorter than the last too, so the last is the shortest
        static List<List<int>> Ways(bool[] cur, bool[] t, bool[] below, int last, bool fewest)
        {
            var ways = new List<List<int>>();
            bool[] holes = Holes(t);
            // Two phases of at most 256 clicks each
            int cap = 513;
            foreach (int reach in new[] { 0, 1, 2, 3, 16 })
            {
                if (reach > 0 && holes == null) break;
                var goal = (bool[])t.Clone();
                for (int i = 0; i < 256 && reach > 0; i++) goal[i] |= holes[i] && Near(t, i, reach);
                var c = (bool[])cur.Clone();
                var clicks = new List<int>();
                int l = last;
                if (!Steps(c, goal, t, below, ref l, clicks, cap) || !Steps(c, t, t, below, ref l, clicks, cap) || clicks.Count >= cap) continue;
                ways.Add(clicks);
                if (fewest || ways.Count == 1) cap = clicks.Count;
            }
            return ways;
        }

        // Whether a cell of t lies within reach of cell i
        static bool Near(bool[] t, int i, int reach)
        {
            for (int x = Math.Max(0, i / 16 - reach); x <= Math.Min(15, i / 16 + reach); x++)
                for (int z = Math.Max(0, i % 16 - reach); z <= Math.Min(15, i % 16 + reach); z++)
                    if (t[x * 16 + z]) return true;
            return false;
        }

        // Clicks taking cur to goal, added to clicks; false when it can't get there
        // The shorter of click by click and a cover (removes, then adds), the cover searched only while clicks stay under cap
        static bool Steps(bool[] cur, bool[] goal, bool[] t, bool[] below, ref int last, List<int> clicks, int cap)
        {
            var g = (bool[])cur.Clone();
            var gs = new List<int>();
            int gl = last;
            if (!Greedy(g, goal, t, below, ref gl, gs)) gs = null;
            var k = (bool[])cur.Clone();
            int under = Math.Min(gs == null ? 257 : gs.Count + 1, cap - clicks.Count);
            var ks = Cover(k, goal, t, below, true, under, last);
            var adds = ks == null ? null : Cover(k, goal, t, below, false, under - ks.Count, ks.Count > 0 ? ks[ks.Count - 1] % 256 : last);
            if (adds != null)
            {
                ks.AddRange(adds);
                g = k; gs = ks;
                if (ks.Count > 0) gl = ks[ks.Count - 1] % 256;
            }
            if (gs == null) return false;
            Array.Copy(g, cur, 256);
            clicks.AddRange(gs);
            last = gl;
            return true;
        }

        static bool Greedy(bool[] cur, bool[] goal, bool[] t, bool[] below, ref int last, List<int> clicks)
        {
            for (int n = 0; n < 256; n++)
            {
                int c = Step(cur, goal, t, below, last);
                if (c < 0)
                {
                    for (int i = 0; i < 256; i++) if (cur[i] != goal[i]) return false;
                    return true;
                }
                Apply(cur, t, below, c);
                clicks.Add(c);
                if (c < Copy) last = c % 256;
            }
            return false;
        }

        // The fewest removes (or adds) fixing every wrong cell and breaking none, walked nearest first and applied to cur
        // null at limit clicks or more
        static List<int> Cover(bool[] cur, bool[] goal, bool[] t, bool[] below, bool remove, int limit, int last)
        {
            int[] b = Bounds(t), buf = new int[9];
            var after = (bool[])cur.Clone();
            var need = new ulong[4];
            for (int i = 0; i < 256; i++)
                if (cur[i] != goal[i] && goal[i] != remove) { after[i] = !remove; need[i >> 6] |= 1UL << i; }
            if (Count(need) == 0) return new List<int>();
            // Clicks changing only cells to fix, less any whose cells another click has too
            var sets = new List<(int C, ulong[] Bits)>();
            for (int m = 0; m < 3; m++)
                for (int i = 0; i < 256; i++)
                {
                    int c = m * 512 + (remove ? 256 : 0) + i;
                    // Adds may aim at clay laid by an earlier add, the walk checks it
                    if (!Aimable(remove ? cur : after, t, below, b, c)) continue;
                    int n = Cells(cur, below, b, c, buf);
                    var bits = new ulong[4];
                    bool ok = n > 0;
                    for (int k = 0; k < n && ok; k++) { ok = goal[buf[k]] != remove; bits[buf[k] >> 6] |= 1UL << buf[k]; }
                    if (ok) sets.Add((c, bits));
                }
            var keep = new List<(int C, ulong[] Bits)>();
            for (int a = 0; a < sets.Count; a++)
            {
                bool dropped = false;
                for (int o = 0; o < sets.Count && !dropped; o++)
                    dropped = o != a && Within(sets[a].Bits, sets[o].Bits) && (!Within(sets[o].Bits, sets[a].Bits) || o < a);
                if (!dropped) keep.Add(sets[a]);
            }
            // Which clicks reach each cell
            var reach = new List<int>[256];
            for (int i = 0; i < 256; i++) reach[i] = new List<int>();
            for (int k = 0; k < keep.Count; k++)
                for (int i = 0; i < 256; i++) if ((keep[k].Bits[i >> 6] >> i & 1) != 0) reach[i].Add(k);
            List<int> best = null;
            int nodes = 0;
            var chosen = new List<int>();
            void Search(ulong[] left)
            {
                int n = Count(left);
                if (n == 0)
                {
                    var walk = Walk(cur, t, below, b, chosen, last);
                    if (walk != null && walk.Count < limit) { best = walk; limit = walk.Count; }
                    return;
                }
                if (++nodes > 5000) return;
                int most = 0, cell = -1;
                foreach (var s in keep) most = Math.Max(most, Count(s.Bits, left));
                if (chosen.Count + (n + most - 1) / most >= limit) return;
                // Branch on the cell the fewest clicks reach, biggest clicks first
                for (int i = 0; i < 256; i++)
                    if ((left[i >> 6] >> i & 1) != 0 && (cell < 0 || reach[i].Count < reach[cell].Count)) cell = i;
                var options = new List<(int Gain, int Index)>();
                foreach (int k in reach[cell]) options.Add((-Count(keep[k].Bits, left), k));
                options.Sort();
                foreach (var (_, k) in options)
                {
                    chosen.Add(keep[k].C);
                    var rest = new ulong[4];
                    for (int w = 0; w < 4; w++) rest[w] = left[w] & ~keep[k].Bits[w];
                    Search(rest);
                    chosen.RemoveAt(chosen.Count - 1);
                }
            }
            Search(need);
            if (best != null) foreach (int c in best) Apply(cur, t, below, c);
            return best;
        }

        // The clicks in walking order, each the nearest a hand could aim that still changes something
        static List<int> Walk(bool[] cur, bool[] t, bool[] below, int[] b, List<int> clicks, int last)
        {
            var s = (bool[])cur.Clone();
            var todo = new List<int>(clicks);
            var walk = new List<int>();
            int[] buf = new int[9];
            while (todo.Count > 0)
            {
                todo.RemoveAll(c => Cells(s, below, b, c, buf) == 0);
                if (todo.Count == 0) break;
                int pick = -1, near = int.MaxValue;
                for (int k = 0; k < todo.Count; k++)
                {
                    int i = todo[k] % 256, d = Math.Max(Math.Abs(i / 16 - last / 16), Math.Abs(i % 16 - last % 16));
                    if (d < near && Aimable(s, t, below, b, todo[k])) { near = d; pick = k; }
                }
                if (pick < 0) return null;
                Apply(s, t, below, todo[pick]);
                // Emptying the bottom layer would make the game delete the form
                if (below == null && Array.IndexOf(s, true) < 0) return null;
                walk.Add(todo[pick]);
                last = todo[pick] % 256;
                todo.RemoveAt(pick);
            }
            return walk;
        }

        static int Count(ulong[] a, ulong[] mask = null)
        {
            int n = 0;
            for (int w = 0; w < 4; w++) n += System.Numerics.BitOperations.PopCount(mask == null ? a[w] : a[w] & mask[w]);
            return n;
        }

        static bool Within(ulong[] a, ulong[] b)
        {
            for (int w = 0; w < 4; w++) if ((a[w] & ~b[w]) != 0) return false;
            return true;
        }

        // The click fixing the most cells toward goal and breaking none, aimed at the recipe t, -1 when nothing helps
        // Removes first so the form gets clay back
        static int Step(bool[] cur, bool[] goal, bool[] t, bool[] below, int last)
        {
            int[] b = Bounds(t), buf = new int[9];
            int filled = 0;
            foreach (bool f in cur) if (f) filled++;
            int best = Best(cur, goal, t, below, b, buf, true, filled, last);
            return best >= 0 ? best : Best(cur, goal, t, below, b, buf, false, filled, last);
        }

        // The cells t encloses, null when it has none
        static bool[] Holes(bool[] t)
        {
            var open = new bool[256];
            var queue = new int[256];
            int head = 0, tail = 0;
            for (int i = 0; i < 256; i++)
                if (!t[i] && (i / 16 == 0 || i / 16 == 15 || i % 16 == 0 || i % 16 == 15)) { open[i] = true; queue[tail++] = i; }
            while (head < tail)
            {
                int i = queue[head++];
                for (int j = 0; j < 4; j++)
                {
                    int nx = i / 16 + Dx[j], nz = i % 16 + Dz[j], ni = nx * 16 + nz;
                    if (nx >= 0 && nx < 16 && nz >= 0 && nz < 16 && !t[ni] && !open[ni]) { open[ni] = true; queue[tail++] = ni; }
                }
            }
            var holes = new bool[256];
            bool any = false;
            for (int i = 0; i < 256; i++) { holes[i] = !open[i] && !t[i]; any |= holes[i]; }
            return any ? holes : null;
        }

        // A click within 2 cells of the last one wins when it fixes at least half as many as the best
        // Copy layer counts as next to it, the game picks its cells
        static int Best(bool[] cur, bool[] goal, bool[] t, bool[] below, int[] b, int[] buf, bool remove, int filled, int last)
        {
            (int C, int N, int H, int D) best = (-1, 0, 0, 0), near = best;
            for (int c = 0; c <= Copy; c++)
            {
                if (c % 512 >= 256 != remove) continue;
                int n = Cells(cur, below, b, c, buf), d = c < Copy ? 99 : 0, h = 0;
                bool ok = true;
                for (int k = 0; k < n && ok; k++)
                {
                    int x = buf[k] / 16, z = buf[k] % 16;
                    ok = goal[buf[k]] != remove;
                    d = Math.Min(d, Math.Max(Math.Abs(x - last / 16), Math.Abs(z - last % 16)));
                    // Sides off the form or already as the target wants
                    for (int j = 0; j < 4; j++)
                    {
                        int nx = x + Dx[j], nz = z + Dz[j];
                        if (nx < 0 || nx > 15 || nz < 0 || nz > 15 || goal[nx * 16 + nz] == remove || cur[nx * 16 + nz] != remove) h++;
                    }
                }
                // Emptying the bottom layer would make the game delete the form
                if (!ok || (remove && below == null && n == filled) || !Aimable(cur, t, below, b, c)) continue;
                Keep(ref best, c, n, h, d);
                if (d <= 2) Keep(ref near, c, n, h, d);
            }
            return near.N * 2 >= best.N ? near.C : best.C;
        }

        // Most cells, then most finished sides, then nearest
        static void Keep(ref (int C, int N, int H, int D) p, int c, int n, int h, int d)
        {
            if (n > p.N || (n == p.N && (h > p.H || (h == p.H && d < p.D)))) p = (c, n, h, d);
        }

        // Whether a hand could point at the click's centre
        // The bottom layer has a box on every cell, layers above only on clay and recipe cells
        // An add can also aim at the face of clay next to or below the centre, inside the layer's bounds
        static bool Aimable(bool[] cur, bool[] t, bool[] below, int[] b, int c)
        {
            int i = c % 256, x = i / 16, z = i % 16;
            if (c == Copy || below == null || cur[i] || t[i]) return true;
            if (c % 512 >= 256 || x < b[0] || x > b[1] || z < b[2] || z > b[3]) return false;
            if (below[i]) return true;
            for (int j = 0; j < 4; j++)
            {
                int nx = x + Dx[j], nz = z + Dz[j];
                if (nx >= 0 && nx < 16 && nz >= 0 && nz < 16 && cur[nx * 16 + nz]) return true;
            }
            return false;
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
