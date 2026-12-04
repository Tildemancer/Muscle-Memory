using System;
using System.Collections.Generic;

namespace AutoCraft
{
    // The anvil's voxel rules on a flat copy, i = (x * 6 + y) * 16 + z, plus a planner
    // Act 0 hits, 1-4 upset north/east/south/west, 5 splits; a plan step is act * 2048 + i
    // No System.Linq, the game's mod compiler doesn't reference it
    public static class Forge
    {
        public const byte E = 0, M = 1, S = 2;
        const int IngotVoxels = 42;  // ItemIngot.VoxelCount
        static readonly int[] DX = { 0, 1, 0, -1 }, DZ = { -1, 0, 1, 0 };
        static readonly float Deg25 = 25 * ((float)Math.PI / 180f);

        public static int I(int x, int y, int z) => (x * 6 + y) * 16 + z;
        static int Y(int i) => i / 16 % 6;
        static bool In(int x, int z) => x >= 0 && x < 16 && z >= 0 && z < 16;

        public static void Apply(byte[] v, int act, int i)
        {
            int x = i / 96, y = Y(i), z = i % 16;
            if (act == 0) Hit(v, x, y, z);
            else if (act == 5) Split(v, x, y, z);
            else Upset(v, x, y, z, act - 1);
        }

        static int ClosestBfs(byte[] v, int vx, int vy, int vz, int f, int maxd)
        {
            var q = new Queue<int>();
            var seen = new HashSet<int>();
            q.Enqueue(vx * 16 + vz);
            while (q.Count > 0)
            {
                int n = q.Dequeue();
                for (int k = 0; k < 4; k++)
                {
                    int nx = n / 16 + DX[k], nz = n % 16 + DZ[k];
                    if (!In(nx, nz) || !seen.Add(nx * 16 + nz)) continue;
                    double x = nx - vx, z = nz - vz, len = Math.Sqrt(x * x + z * z);
                    if (len > maxd) continue;
                    x /= len; z /= len;
                    byte m = v[I(nx, vy, nz)];
                    if ((f < 0 || Math.Abs((float)Math.Acos(DX[f] * x + DZ[f] * z)) < Deg25) && m == E) return I(nx, vy, nz);
                    if (m == M) q.Enqueue(nx * 16 + nz);
                }
            }
            return -1;
        }

        static bool MoveDown(byte[] v, int x, int y, int z, int f, int maxd)
        {
            int oy = y;
            while (y > 0)
            {
                int s = ClosestBfs(v, x, --y, z, f, maxd);
                if (s < 0) continue;
                v[I(x, oy, z)] = E;
                for (int yy = 0; yy <= Y(s); yy++)
                    if (v[I(s / 96, yy, s % 16)] == E) { v[I(s / 96, yy, s % 16)] = M; return true; }
                return true;
            }
            return false;
        }

        static void Hit(byte[] v, int x, int y, int z)
        {
            if (v[I(x, y, z)] != M || y == 0) return;
            int moved = 0, ex = -1, ez = -1;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if ((dx != 0 || dz != 0) && In(x + dx, z + dz) && v[I(x + dx, y, z + dz)] == M && MoveDown(v, x + dx, y, z + dz, -1, 1)) moved++;
            if (v[I(x, y, z)] == M && MoveDown(v, x, y, z, -1, 1)) moved++;
            if (moved > 0) return;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if ((dx == 0 && dz == 0) || !In(x + 2 * dx, z + 2 * dz)) continue;
                    bool spot = v[I(x + 2 * dx, y, z + 2 * dz)] == E;
                    if (v[I(x + dx, y, z + dz)] == M && spot)
                    {
                        v[I(x + dx, y, z + dz)] = E;
                        v[v[I(x + 2 * dx, y - 1, z + 2 * dz)] == E ? I(x + 2 * dx, y - 1, z + 2 * dz) : I(x + 2 * dx, y, z + 2 * dz)] = M;
                    }
                    else if (spot) { ex = x + dx; ez = z + dz; }
                }
            if (ex < 0 || v[I(x, y, z)] != M) return;
            v[I(x, y, z)] = E;
            v[v[I(ex, y - 1, ez)] == E ? I(ex, y - 1, ez) : I(ex, y, ez)] = M;
        }

        static void Upset(byte[] v, int x, int y, int z, int k)
        {
            if (v[I(x, y, z)] != M || (y < 5 && v[I(x, y + 1, z)] != E)) return;
            int nx = x + DX[k], nz = z + DZ[k], ox = x - DX[k], oz = z - DZ[k];
            if (!In(nx, nz)) return;
            if (y > 0 && v[I(nx, y, nz)] == E && v[I(nx, y - 1, nz)] != E) { v[I(nx, y, nz)] = M; v[I(x, y, z)] = E; return; }
            if (!In(ox, oz)) return;
            if (y < 5 && v[I(nx, y + 1, nz)] == E && v[I(nx, y, nz)] != E && v[I(ox, y, oz)] == E) { v[I(nx, y + 1, nz)] = M; v[I(x, y, z)] = E; return; }
            if (y > 0 && !MoveDown(v, x, y, z, k, 1)) MoveDown(v, x, y, z, k, 2);
        }

        static void Split(byte[] v, int x, int y, int z)
        {
            if (v[I(x, y, z)] == S)
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (In(x + dx, z + dz) && v[I(x + dx, y, z + dz)] == S) v[I(x + dx, y, z + dz)] = E;
            v[I(x, y, z)] = E;
        }

        [ThreadStatic] static DateTime until;

        // Strikes, plus ingots still to add (0 when the strikes finish it); null when stuck
        // Short of metal, the strikes make room for the next ingot
        // Otherwise, if no plan works, tries one spare ingot
        public static List<int> Advise(byte[] v, bool[] t, out int ingots)
        {
            int lack = Lack(v, t);
            ingots = Math.Max(0, lack + IngotVoxels - 1) / IngotVoxels;
            if (lack > 0) return MakeRoom(v, Math.Min(lack, IngotVoxels));
            var plan = Plan(v, t);
            if (plan != null) return plan;
            var room = MakeRoom(v, 1);
            if (room == null) return null;
            var w = (byte[])v.Clone();
            foreach (int s in room) Apply(w, s / 2048, s % 2048);
            AddIngot(w);
            if (Plan(w, t) == null) return null;
            ingots = 1;
            return room;
        }

        // Metal still to add, if above 0
        public static int Lack(byte[] v, bool[] t)
        {
            int n = 0;
            for (int c = 0; c < 1536; c++) n += (t[c] ? 1 : 0) - (v[c] == M ? 1 : 0);
            return n;
        }

        // As the game adds an ingot
        public static void AddIngot(byte[] v)
        {
            for (int x = 4; x < 11; x++)
                for (int z = 6; z < 9; z++)
                    for (int y = 0, added = 0; y < 6 && added < 2; y++)
                        if (v[I(x, y, z)] == E) { v[I(x, y, z)] = M; added++; }
        }

        // Free cells per column of the ingot's 7x3 footprint, up to cap each
        // An ingot fills 2 per column, so cap 2 is its room
        static int Room(byte[] v, int cap)
        {
            int n = 0;
            for (int x = 4; x < 11; x++)
                for (int z = 6; z < 9; z++)
                {
                    int free = 0;
                    for (int y = 0; y < 6; y++) if (v[I(x, y, z)] == E) free++;
                    n += Math.Min(cap, free);
                }
            return n;
        }

        // Hits and upsets until the next ingot fits need voxels
        // Each step frees the most room, then empties the most footprint, nearest the last strike
        static List<int> MakeRoom(byte[] start, int need)
        {
            var v = (byte[])start.Clone();
            var steps = new List<int>();
            while (Room(v, 2) < need)
            {
                if (steps.Count >= 300) return null;
                int best = -1, score = 0, was = Room(v, 2) * 1000 + Room(v, 6), last = steps.Count > 0 ? steps[steps.Count - 1] % 2048 : 0;
                for (int c = 0; c < 1536; c++)
                {
                    if (!Free(v, c)) continue;
                    for (int a = Y(c) == 0 ? 1 : 0; a <= 4; a++)
                    {
                        var w = (byte[])v.Clone();
                        Apply(w, a, c);
                        int sc = Room(w, 2) * 1000 + Room(w, 6) - was;
                        if (sc > score || (sc == score && sc > 0 && Dist(c, last) < Dist(best % 2048, last))) { score = sc; best = a * 2048 + c; }
                    }
                }
                if (best < 0) return null;
                Apply(v, best / 2048, best % 2048);
                steps.Add(best);
            }
            return steps;
        }

        // Walks spare voxels into missing spots one at a time, then splits the rest
        // Each walk is the shortest from the 6 nearest spare voxels to a few top missing spots, or when that gets stuck the first that works
        // Null when stuck or after 5 s for both
        static List<int> Plan(byte[] start, bool[] t)
        {
            until = DateTime.UtcNow.AddSeconds(5);
            return Plan(start, t, 6) ?? Plan(start, t, 1);
        }

        static List<int> Plan(byte[] start, bool[] t, int tries)
        {
            var v = (byte[])start.Clone();
            var steps = new List<int>();
            while (steps.Count < 1000 && DateTime.UtcNow < until)
            {
                int i = Array.IndexOf(v, S);
                if (i < 0)
                {
                    int last = steps.Count > 0 ? steps[steps.Count - 1] % 2048 : 0;
                    // Highest layer first, then nearest the last strike
                    var miss = new List<int>();
                    for (int c = 0; c < 1536; c++) if (t[c] && v[c] != M) miss.Add(c);
                    miss.Sort((a, b) => Y(a) != Y(b) ? Y(b) - Y(a) : Dist(a, last) != Dist(b, last) ? Dist(a, last) - Dist(b, last) : a - b);
                    if (miss.Count > 0)
                    {
                        if (!Fill(v, t, miss, steps, tries) && !Helped(v, t, miss, steps) && !Shift(v, t, miss, steps)) return null;
                        continue;
                    }
                    // Excess voxel in the highest layer, nearest the last strike
                    for (int c = 0; c < 1536; c++) if (v[c] == M && !t[c] && (i < 0 || Y(c) > Y(i) || (Y(c) == Y(i) && Dist(c, last) < Dist(i, last)))) i = c;
                    if (i < 0) return steps;
                }
                Apply(v, 5, i);
                steps.Add(5 * 2048 + i);
            }
            return null;
        }

        static int Dist(int a, int b) => Math.Abs(a / 96 - b / 96) + Math.Abs(Y(a) - Y(b)) + Math.Abs(a % 16 - b % 16);
        static bool Free(byte[] v, int c) => v[c] == M && (Y(c) == 5 || v[c + 16] == E);

        // Free voxels outside the target, nearest the goal first
        static List<int> Movers(byte[] v, bool[] t, int goal)
        {
            var l = new List<int>();
            for (int c = 0; c < 1536; c++) if (!t[c] && Free(v, c)) l.Add(c);
            l.Sort((a, b) => Dist(a, goal) != Dist(b, goal) ? Dist(a, goal) - Dist(b, goal) : a - b);
            return l;
        }

        static bool Fill(byte[] v, bool[] t, List<int> miss, List<int> steps, int tries)
        {
            List<int> best = null;
            byte[] after = null;
            int spots = 0;
            foreach (int m in miss)
            {
                if (best != null && (tries == 1 || Y(m) != Y(miss[0]) || ++spots > 2)) break;
                // A floating spot needs support under it first, split off later
                int g = Y(m) == 0 || v[m - 16] != E ? m : m - 16;
                int tried = 0;
                foreach (int e in Movers(v, t, g))
                {
                    var w = (byte[])v.Clone();
                    var path = new List<int>();
                    if (!Track(w, e, g, t, g != m ? g : -1, path)) continue;
                    if (best == null || path.Count < best.Count) { best = path; after = w; }
                    if (++tried >= tries) break;
                }
            }
            if (best != null) { Array.Copy(after, v, v.Length); steps.AddRange(best); return true; }
            return false;
        }

        // Parks a voxel beside a missing spot, then walks another in over it
        static bool Helped(byte[] v, bool[] t, List<int> miss, List<int> steps)
        {
            foreach (int m in miss)
                for (int k = 0; k < 4; k++)
                    for (int y = Math.Max(0, Y(m) - 1); y <= Y(m); y++)
                    {
                        int hx = m / 96 + DX[k], hz = m % 16 + DZ[k];
                        if (!In(hx, hz)) continue;
                        int h = I(hx, y, hz);
                        if (v[h] != E || t[h]) continue;
                        foreach (int e in Movers(v, t, h))
                        {
                            var w = (byte[])v.Clone();
                            var first = new List<int>();
                            if (!Track(w, e, h, t, h, first)) continue;
                            foreach (int e2 in Movers(w, t, m))
                                if (Track(w, e2, m, t, -1, first)) { Array.Copy(w, v, v.Length); steps.AddRange(first); return true; }
                            break;
                        }
                    }
            return false;
        }

        // Pushes voxels into the hole one at a time, moving the hole back until a spare voxel can fill it
        static bool Shift(byte[] v, bool[] t, List<int> miss, List<int> steps)
        {
            foreach (int m in miss)
            {
                var q = new Queue<(byte[] s, int h, List<int> path)>();
                var seen = new HashSet<int> { m };
                q.Enqueue((v, m, new List<int>()));
                while (q.Count > 0 && DateTime.UtcNow < until)
                {
                    var (s, h, path) = q.Dequeue();
                    if (path.Count >= 12) continue;
                    int hx = h / 96, hz = h % 16;
                    for (int x = Math.Max(0, hx - 2); x <= Math.Min(15, hx + 2); x++)
                        for (int y = 0; y < 6; y++)
                            for (int z = Math.Max(0, hz - 2); z <= Math.Min(15, hz + 2); z++)
                            {
                                int c = I(x, y, z);
                                if (!Free(s, c)) continue;
                                for (int a = 1; a <= 4; a++)
                                {
                                    var w = (byte[])s.Clone();
                                    Apply(w, a, c);
                                    if (Moved(s, w, c) != h) continue;
                                    var np = new List<int>(path) { a * 2048 + c };
                                    if (!t[c]) { Array.Copy(w, v, v.Length); steps.AddRange(np); return true; }
                                    if (seen.Add(c)) q.Enqueue((w, c, np));
                                }
                            }
                }
            }
            return false;
        }

        // Breadth-first walk of one voxel by upsets
        // Done when the goal has metal and more targets are filled than before
        static bool Track(byte[] v, int src, int goal, bool[] t, int extra, List<int> steps)
        {
            int filled0 = Filled(v, t, extra);
            var q = new Queue<(byte[] s, int p, List<int> path)>();
            var seen = new HashSet<int> { src };
            q.Enqueue((v, src, new List<int>()));
            while (q.Count > 0 && DateTime.UtcNow < until)
            {
                var (s, p, path) = q.Dequeue();
                if (path.Count >= 14) continue;
                for (int a = 1; a <= 4; a++)
                {
                    var w = (byte[])s.Clone();
                    Apply(w, a, p);
                    int n = Moved(s, w, p);
                    if (n < 0) continue;
                    var np = new List<int>(path) { a * 2048 + p };
                    if (w[goal] == M && Filled(w, t, extra) > filled0) { Array.Copy(w, v, v.Length); steps.AddRange(np); return true; }
                    if (!Free(w, n) || !seen.Add(n)) continue;
                    q.Enqueue((w, n, np));
                }
            }
            return false;
        }

        static int Filled(byte[] v, bool[] t, int extra)
        {
            int n = 0;
            for (int c = 0; c < 1536; c++) if ((t[c] || c == extra) && v[c] == M) n++;
            return n;
        }

        // Where p's voxel landed, or -1 if anything else nearby changed
        static int Moved(byte[] s, byte[] w, int p)
        {
            int px = p / 96, pz = p % 16, n = -1;
            for (int x = Math.Max(0, px - 2); x <= Math.Min(15, px + 2); x++)
                for (int y = 0; y < 6; y++)
                    for (int z = Math.Max(0, pz - 2); z <= Math.Min(15, pz + 2); z++)
                    {
                        int c = I(x, y, z);
                        bool was = s[c] == M, now = w[c] == M;
                        if (was && !now && c != p) return -1;
                        if (!was && now) { if (n >= 0) return -1; n = c; }
                    }
            return w[p] == M ? -1 : n;
        }
    }
}
