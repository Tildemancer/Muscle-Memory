using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace AutoCraft
{
    public class AutoCraftSystem : ModSystem
    {
        // The game's internal click handlers, which apply locally and send to the server
        static readonly MethodInfo KnapUse = typeof(BlockEntityKnappingSurface).GetMethod("OnUseOver", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(IPlayer), typeof(Vec3i), typeof(BlockFacing), typeof(bool) }, null);
        static readonly MethodInfo AnvilUse = typeof(BlockEntityAnvil).GetMethod("OnUseOver", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(IPlayer), typeof(Vec3i), typeof(BlockSelection) }, null);
        // Tool mode packet, so the server's copy of the tool gets the mode too
        static readonly Type PacketClient = Type.GetType("Packet_Client, VintagestoryLib"), PacketToolMode = Type.GetType("Packet_ToolMode, VintagestoryLib");
        // One hand for every job, paced no faster than a player can act
        // ClickMs is the game's BuildRepeatDelay, one in-world click per 250 ms in survival
        // StrikeMs is the hammer's swing with the mouse held, 724-737 ms measured at 15-500 fps
        // Tool mode changes are free, the dialog takes no in-world click
        const int ClickMs = 250, StrikeMs = 730, EchoMs = 2000, MaxPlans = 30;

        // ModConfig/musclememory.json
        public class Config
        {
            // Clay: fewest lumps first, then fewest clicks; off takes the fewest clicks, lumps being free
            public bool ClayMinimalWaste = false;
        }

        class Job
        {
            public long SentAt;
            public bool Said, Paused, Cold, Spare, Lumped;
            public int Recipe = -1, Plans, Step, Ask, Last;
            public byte[] Expect, Before;
            public byte[,,] Sent;
            public List<int> Plan;
            public Task<(List<int>, int)> Planning;
        }

        ICoreClientAPI capi;
        Config config;
        long listener, next;
        bool swallow;
        string said;
        long saidAt;
        readonly Dictionary<BlockPos, Job> jobs = new Dictionary<BlockPos, Job>();
        readonly byte[] form = new byte[4096];

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        public override void StartClientSide(ICoreClientAPI api)
        {
            if (KnapUse == null || AnvilUse == null || PacketClient == null || PacketToolMode == null) { Mod.Logger.Error("Knapping/anvil OnUseOver or the tool mode packet not found, auto crafting off"); return; }
            capi = api;
            try { config = api.LoadModConfig<Config>("musclememory.json"); }
            catch (Exception e) { Mod.Logger.Error("musclememory.json unreadable, using defaults: {0}", e.Message); config = new Config(); }
            if (config == null) api.StoreModConfig(config = new Config(), "musclememory.json");
            listener = api.Event.RegisterGameTickListener(Tick, 50);
            api.Input.InWorldAction += OnClick;
        }

        void Tick(float dt)
        {
            IClientPlayer plr = capi.World.Player;
            if (plr?.Entity == null) return;
            try
            {
                if (!capi.Input.InWorldMouseButton.Left && !capi.Input.InWorldMouseButton.Right) swallow = false;
                long now = capi.World.ElapsedMilliseconds;
                if (jobs.Count == 0 || plr.Entity.Controls.HandUse != EnumHandInteract.None) return;
                foreach (var kv in new List<KeyValuePair<BlockPos, Job>>(jobs))
                {
                    if (now < next) return;
                    Job job = kv.Value;
                    BlockEntity be = capi.World.BlockAccessor.GetBlockEntity(kv.Key);
                    bool over = be is BlockEntityKnappingSurface k ? Knap(plr, k, job, now) : be is BlockEntityAnvil a ? Smith(plr, a, job, now)
                        : be is BlockEntityClayForm c ? Form(plr, c, job, now) : true;
                    if (!over) continue;
                    if (job.Said) Say("Done");
                    jobs.Remove(kv.Key);
                }
            }
            catch (Exception e) { Off(e); }
        }

        // Ctrl+click starts or stops a job
        // The whole held click is cancelled so the game doesn't act on it too
        void OnClick(EnumEntityAction action, bool on, ref EnumHandling handled)
        {
            if (action != EnumEntityAction.InWorldLeftMouseDown && action != EnumEntityAction.InWorldRightMouseDown) return;
            // The player's own clicks use the same hand
            next = Math.Max(next, capi.World.ElapsedMilliseconds + ClickMs);
            try
            {
                IClientPlayer plr = capi.World.Player;
                BlockPos sel = plr.CurrentBlockSelection?.Position;
                if (!swallow && (sel == null || !plr.Entity.Controls.CtrlKey || (!jobs.ContainsKey(sel) && !Fits(plr, sel)))) return;
                handled = EnumHandling.PreventDefault;
                if (swallow) return;
                swallow = true;
                if (jobs.Remove(sel)) Say("Stopped");
                else jobs[sel.Copy()] = new Job();
            }
            catch (Exception e) { Off(e); }
        }

        bool Fits(IClientPlayer plr, BlockPos pos)
        {
            CollectibleObject held = plr.InventoryManager.ActiveHotbarSlot?.Itemstack?.Collectible;
            BlockEntity be = capi.World.BlockAccessor.GetBlockEntity(pos);
            return be is BlockEntityKnappingSurface ? held is ItemStone || held is ItemFlint
                : be is BlockEntityAnvil a ? a.WorkItemStack != null && (held is ItemHammer || held?.GetCollectibleInterface<IAnvilWorkable>() != null)
                : be is BlockEntityClayForm && held is ItemClay;
        }

        void Off(Exception e)
        {
            Mod.Logger.Error("Auto crafting off until restart: {0}", e);
            capi.Event.UnregisterGameTickListener(listener);
            capi.Input.InWorldAction -= OnClick;
        }

        bool Knap(IClientPlayer plr, BlockEntityKnappingSurface be, Job job, long now)
        {
            KnappingRecipe r = be.SelectedRecipe;
            if (r == null) return false;
            Start(job, "Knapping " + r.Output.ResolvedItemstack?.GetName());
            Item held = plr.InventoryManager.ActiveHotbarSlot?.Itemstack?.Item;
            if (!Ready(plr, be.Pos, held is ItemStone || held is ItemFlint, job, "a knapping stone")) return false;
            // Cut along the kept shape's edge, nearest the last cut
            // The game drops pieces that come loose
            int pick = -1, best = int.MaxValue;
            for (int i = 0; i < 256; i++)
            {
                int dx = (i >> 4) - (job.Last >> 4), dz = (i & 15) - (job.Last & 15), d = dx * dx + dz * dz;
                if (d < best && be.Voxels[i >> 4, i & 15] && !r.Voxels[i >> 4, 0, i & 15] && Edge(r, i)) { best = d; pick = i; }
            }
            if (pick < 0) return false;
            job.Last = pick;
            next = now + ClickMs;
            KnapUse.Invoke(be, new object[] { plr, new Vec3i(pick >> 4, 0, pick & 15), BlockFacing.UP, true });
            return false;
        }

        static bool Kept(KnappingRecipe r, int x, int z) => x >= 0 && x < 16 && z >= 0 && z < 16 && r.Voxels[x, 0, z];
        static bool Edge(KnappingRecipe r, int i) => Kept(r, (i >> 4) - 1, i & 15) || Kept(r, (i >> 4) + 1, i & 15) || Kept(r, i >> 4, (i & 15) - 1) || Kept(r, i >> 4, (i & 15) + 1);

        bool Smith(IClientPlayer plr, BlockEntityAnvil be, Job job, long now)
        {
            if (be.WorkItemStack == null)
            {
                // Finished, taken off to reheat, or finished by hand
                bool finished = job.Plan != null && job.Step >= job.Plan.Count && job.Ask == 0;
                if (!finished && job.Plan != null) Say("Off the anvil, stopped. Put it back and Ctrl+click it to carry on");
                if (!finished) job.Said = false;
                return true;
            }
            SmithingRecipe r = be.SelectedRecipe;
            if (r == null) return false;
            Start(job, "Forging " + r.Output.ResolvedItemstack?.GetName());
            // One strike in flight; the server's answer replaces Voxels
            if (job.Sent != null)
            {
                if (ReferenceEquals(job.Sent, be.Voxels)) { if (now - job.SentAt < EchoMs) return false; return Quit(job, "No answer from the server, stopped"); }
                job.Sent = null;
            }
            if (job.Planning != null)
            {
                if (!job.Planning.IsCompleted) return false;
                (job.Plan, job.Ask) = job.Planning.Result;
                job.Planning = null;
                job.Step = 0;
                if (job.Ask > 0) Say("Needs " + job.Ask + (job.Ask == 1 ? " more ingot" : " more ingots") + (job.Spare ? " of spare metal" : "")
                    + (job.Plan == null ? ", and the next won't fit. Hammer the stack down first" : job.Plan.Count > 0 ? ". Making room for the next one first" : ". Heat one and add it"));
                else if (job.Plan == null) Say("Can't work out this shape from here, finish it by hand");
            }
            var v = new byte[1536];
            Buffer.BlockCopy(be.Voxels, 0, v, 0, 1536);
            // Replan when the piece or recipe changed
            if (job.Recipe != r.RecipeId * 4 + be.rotation / 90 || job.Expect == null || !Same(v, job.Expect))
            {
                if (++job.Plans > MaxPlans) return Quit(job, "Keeps going off plan, finish it by hand");
                bool[,,] rv = be.recipeVoxels;
                var t = new bool[1536];
                for (int x = 0; x < 16; x++)
                    for (int y = 0; y < 6; y++)
                        for (int z = 0; z < 16; z++) t[Forge.I(x, y, z)] = rv[x, y, z];
                job.Recipe = r.RecipeId * 4 + be.rotation / 90;
                job.Expect = v;
                job.Plan = null;
                job.Spare = Forge.Lack(v, t) <= 0;
                job.Planning = Task.Run(() => (Forge.Advise(v, t, out int n), n));
                return false;
            }
            if (job.Plan == null || job.Step >= job.Plan.Count)
            {
                // Room made, so replan to ask for the ingot
                if (job.Ask > 0 && job.Step > 0) job.Expect = null;
                return false;
            }
            ItemSlot slot = plr.InventoryManager.ActiveHotbarSlot;
            if (!Ready(plr, be.Pos, slot?.Itemstack?.Item is ItemHammer, job, "a hammer")) return false;
            if (!be.CanWorkCurrent) { if (!job.Cold) Say("Too cold, reheat it to carry on"); job.Cold = true; return false; }
            job.Cold = false;
            int s = job.Plan[job.Step++], act = s / 2048, i = s % 2048;
            int mode = act == 0 || act == 5 ? act : ModeFor(plr, act - 1);
            var bs = new BlockSelection { Position = be.Pos };
            SetMode(slot, plr, bs, mode);
            job.Sent = be.Voxels;
            job.SentAt = now;
            next = now + StrikeMs;
            AnvilUse.Invoke(be, new object[] { plr, new Vec3i(i / 96, i / 16 % 6, i % 16), bs });
            Forge.Apply(job.Expect, act, i);
            return false;
        }

        bool Form(IClientPlayer plr, BlockEntityClayForm be, Job job, long now)
        {
            ClayFormingRecipe r = be.SelectedRecipe;
            if (r == null) return false;
            Start(job, "Forming " + r.Output.ResolvedItemstack?.GetName());
            // One click in flight; the form only changes with the server's answer
            Buffer.BlockCopy(be.Voxels, 0, form, 0, 4096);
            if (job.Before != null)
            {
                if (Same(form, job.Before)) { if (now - job.SentAt < EchoMs) return false; return Quit(job, "No answer from the server, stopped"); }
                job.Before = null;
            }
            ItemSlot slot = plr.InventoryManager.ActiveHotbarSlot;
            // Only the form's own clay type adds
            // A dry form needs two: the game spends the last one on a lump with nothing left to add with
            bool dry = be.AvailableVoxels <= 0;
            if (!Ready(plr, be.Pos, slot?.Itemstack?.Collectible is ItemClay clay && clay.Variant["type"] == be.BaseMaterial?.Collectible.Variant["type"] && (!dry || slot.Itemstack.StackSize > 1), job, dry ? "2 or more of the form's clay" : "the form's clay")) return false;
            if (be.AvailableVoxels > 0) job.Lumped = false;
            // Nothing left to change means the piece is done
            bool done = true;
            for (int i = 0; i < 4096 && done; i++) done = be.Voxels[i / 256, i / 16 % 16, i % 16] == r.Voxels[i / 256, i / 16 % 16, i % 16];
            if (done) return false;
            // The piece is planned before its first click, and again only when the form leaves the plan
            if (job.Planning != null)
            {
                if (!job.Planning.IsCompleted) return false;
                job.Plan = job.Planning.Result.Item1;
                job.Planning = null;
                job.Step = 0;
                if (job.Plan == null || job.Plan.Count == 0) return Quit(job, "No way to form this, stopped");
            }
            if (job.Plan == null || job.Step >= job.Plan.Count || !Same(form, job.Expect))
            {
                if (job.Plan != null)
                {
                    Mod.Logger.Notification("Form left the plan at click {0} of {1}, planning again", job.Step, job.Plan.Count);
                    if (++job.Plans > MaxPlans) return Quit(job, "Keeps going off plan, finish it by hand");
                }
                // A form changed by hand while planning shows up as off plan
                job.Expect = (byte[])form.Clone();
                var v = (bool[,,])be.Voxels.Clone();
                int last = job.Last, pool = be.AvailableVoxels;
                bool least = config.ClayMinimalWaste;
                job.Planning = Task.Run(() => (Clay.Plan(v, r.Voxels, last, pool, least), 0));
                job.Plan = null;
                return false;
            }
            int y = job.Plan[job.Step] / 2048, c = job.Plan[job.Step] % 2048;
            var bs = new BlockSelection { Position = be.Pos, Face = BlockFacing.UP, HitPosition = new Vec3d(0.5, 1, 0.5) };
            if (c % 512 < 256 && be.AvailableVoxels <= 0)
            {
                // Out of clay: this click takes a lump and adds in one go, as the game's own does
                // Not with Shift held, which the server handles differently
                EntityControls ctl = plr.Entity.Controls;
                if (ctl.ShiftKey || capi.Input.InWorldMouseButton.Left || capi.Input.InWorldMouseButton.Right) return false;
                // Still dry after a lump: the server didn't take it
                if (job.Lumped) return Quit(job, "The server didn't take a lump, stopped");
                capi.Network.SendHandInteraction(2, bs, null, EnumHandInteract.HeldItemInteract, (int)EnumHandInteractNw.StartHeldItemUse, true, EnumItemUseCancelReason.ReleasedMouse);
                capi.Network.SendHandInteraction(2, bs, null, EnumHandInteract.HeldItemInteract, (int)EnumHandInteractNw.StopHeldItemUse, false, EnumItemUseCancelReason.ReleasedMouse);
                job.Lumped = true;
            }
            SetMode(slot, plr, bs, c / 512);
            if (c < Clay.Copy) job.Last = c % 256;
            Use(be.Pos, c % 256 / 16, y, c % 16, c % 512 >= 256);
            job.Before = (byte[])form.Clone();
            // What the form should look like once the server answers
            bool[] cur = Clay.Slice(be.Voxels, y);
            Clay.Apply(cur, Clay.Slice(r.Voxels, y), y > 0 ? Clay.Slice(be.Voxels, y - 1) : null, c);
            for (int i = 0; i < 256; i++) job.Expect[i / 16 * 256 + y * 16 + i % 16] = (byte)(cur[i] ? 1 : 0);
            job.Step++;
            job.SentAt = now;
            next = now + ClickMs;
            return false;
        }

        // Same packet as the game's clay click
        void Use(BlockPos pos, int x, int y, int z, bool remove)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(x);
            w.Write(y);
            w.Write(z);
            w.Write(remove);
            w.Write((ushort)BlockFacing.UP.Index);
            capi.Network.SendBlockEntityPacket(pos, (int)EnumClayFormingPacket.OnUserOver, ms.ToArray());
        }

        // Hammer modes 1-4 are directions relative to the player's yaw
        static int ModeFor(IClientPlayer plr, int dir)
        {
            float yaw = GameMath.Mod(plr.Entity.Pos.Yaw, 2 * GameMath.PI);
            for (int m = 1; m <= 4; m++)
                if (BlockFacing.HORIZONTALS[m - 1].FaceWhenRotatedBy(0, yaw - GameMath.PI, 0) == BlockFacing.HORIZONTALS[dir]) return m;
            return 0;
        }

        void SetMode(ItemSlot slot, IClientPlayer plr, BlockSelection bs, int mode)
        {
            if (slot.Itemstack.Collectible.GetToolMode(slot, plr, bs) == mode) return;
            slot.Itemstack.Collectible.SetToolMode(slot, plr, bs, mode);
            object tm = Activator.CreateInstance(PacketToolMode), p = Activator.CreateInstance(PacketClient);
            PacketToolMode.GetField("Mode").SetValue(tm, mode);
            PacketToolMode.GetField("X").SetValue(tm, bs.Position.X);
            PacketToolMode.GetField("Y").SetValue(tm, bs.Position.Y);
            PacketToolMode.GetField("Z").SetValue(tm, bs.Position.Z);
            PacketClient.GetField("Id").SetValue(p, 27);
            PacketClient.GetField("ToolMode").SetValue(p, tm);
            capi.Network.SendPacketClient(p);
        }

        void Start(Job job, string msg)
        {
            if (!job.Said) { job.Said = true; Say(msg); }
        }

        bool Ready(IClientPlayer plr, BlockPos pos, bool holding, Job job, string tool)
        {
            if (!holding) { if (!job.Paused) Say("Paused, hold " + tool + " to carry on"); job.Paused = true; return false; }
            job.Paused = false;
            // TestAccess, since TryAccess shows the no-access message every tick
            ILandClaimAPI claims = capi.World.Claims;
            return Near(plr, pos) && (claims == null || claims.TestAccess(plr, pos, EnumBlockAccessFlags.Use) == EnumWorldAccessResponse.Granted);
        }

        // Eye to block centre, a bit stricter than the server's check
        static bool Near(IClientPlayer plr, BlockPos pos) => plr.Entity.Pos.XYZ.Add(plr.Entity.LocalEyePos).DistanceTo(pos.ToVec3d().Add(0.5, 0.5, 0.5)) <= plr.WorldData.PickingRange;

        static bool Same(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        bool Quit(Job job, string why) { Say(why); job.Said = false; return true; }

        // Same message at most once a second
        void Say(string msg)
        {
            long now = capi.World.ElapsedMilliseconds;
            if (msg == said && now - saidAt < 1000) return;
            said = msg;
            saidAt = now;
            capi.ShowChatMessage("[Muscle Memory] " + msg);
        }
    }
}
