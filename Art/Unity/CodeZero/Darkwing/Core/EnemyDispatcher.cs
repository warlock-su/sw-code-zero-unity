using System;

namespace Darkwing.Core
{
    /// <summary>
    /// Enemy behavior dispatch — full transcription of bank 6 $8000-$81BF:
    /// per active slot 1-15, behavior id ($04E0) &lt; $47 jumps through the
    /// $825F/$82A7 pointer table (EnemyBehaviors), then the per-slot
    /// post-processing $8032-$816C runs BEFORE each behavior:
    ///   1. $803C hit-flash: $04C0 drives the $0400 bit3 compose-disable blink,
    ///      gated by $0570 bit6 (can-be-hit).
    ///   2. $8066 $FAAE/$FB08 player-projectile overlap → weapon damage by the
    ///      projectile's anim ($13/$14/$16/$19/$1A = 1, $18 = 2, $17/$29 = 3),
    ///      HP &lt;= 0 → $80F2 death (behavior 5 corpse pop, SFX $1E), otherwise
    ///      $04C0 = $0F flash + hit puff (the projectile slot retasks to anim
    ///      $14 unless it is behavior $07 / anim $17/$18); $81C0 special deaths
    ///      for ids {0F,17,1D,2A,30,32,34,42}: thunder/weapon-1 clears them,
    ///      other gas converts to behavior $1F.
    ///   3. $813B enemy→player contact: $FB7B touch (guards + $FBE9/$FC09
    ///      half-size tables) → SFX $15 + $7C = $3C + $F9C2; spiky armor anims
    ///      ($40/$4E/$9F/$7D/$62/$55/$A6) with a direction mismatch and |dx|
    ///      &gt;= 8 bounce instead (SFX $1A, retask to behavior $06).
    /// Ids &gt;= $47 route to BossBehaviors (bank 1 $8802). The boss slot still
    /// gets hit-flash and contact, but the generic weapon-damage branch is
    /// guarded by the HP $80 bit (gas-immune) — bosses take damage through
    /// BossBehaviors.TakeProjectileHit ($B39E, global $EE accumulator).
    /// </summary>
    public sealed partial class EnemyDispatcher
    {
        private readonly byte[] _bank6;
        public readonly ObjectSystem Objects;
        public readonly PlayerCore Player;
        public ITileMap Tiles;                          // $EB52 probe backend
        public byte[] PaletteMirror = new byte[32];     // $0300-$031F, assigned by DarkwingGame
        internal Action<byte> ApplySpitterPalette;      // $ABDB, offset in bank 6's $AC20 table
        public System.Func<byte, byte> LoadBackgroundPalette; // $C2F9: returns the last loaded byte (bg[15])
        public System.Action<byte> SetPaletteUploadFlag;       // direct STA $18 sites
        public System.Action<int> Sfx;                  // $F84E/$F850 sites
        /// <summary>$B315 fired: the host's end-of-mission event (GameFlow → $D838).</summary>
        public System.Action BossDefeated;

        /// <summary>$0F — the projectile slot found by the last $FAAE scan.</summary>
        public int ProjSlot { get; private set; } = -1;

        /// <summary>$10 — the last $EB52 probe result (max tile type).</summary>
        public int ProbeResult { get; set; }

        /// <summary>$06/$07 — the last probe point sampled; $ED85/$ED9D/$EDB3/$EDD2 align to it.</summary>
        public int ProbePointX;
        public int ProbePointY;

        /// <summary>Golden-harness diagnostics: the slot that produced the last $813B contact
        /// hit this frame (a slot whose own behavior then cleared $04D0 disappears from the
        /// end-of-frame dump, so it has to be snapshotted at the hit itself).</summary>
        public int HurtSlot = -1;
        public int HurtSlotX, HurtSlotY;
        public byte HurtSlotAnim, HurtSlotBh, HurtSlotParam, HurtSlotFlags, HurtSlotState;

        public EnemyDispatcher(byte[] bank6, ObjectSystem objects, PlayerCore player,
                               Darkwing.Audio.AudioSequencer audio = null)
        {
            _bank6 = bank6;
            Objects = objects;
            Player = player;
            Sfx = audio != null ? id => audio.PlaySfx(id) : (System.Action<int>)null;
            EnemyBehaviors.ResetRng();
            BossBehaviors.Reset();
        }

        /// <summary>
        /// $CE39 writes the slot and queues its sound during the player's state handler.
        /// The $CE48 scan takes the $CF29 preference and walks DOWN
        /// while a slot is live; $CE4E-$CE52 aborts the whole shot at slot 1, so slot 1 is
        /// never used for a weapon.
        /// </summary>
        public void SpawnWeapon(PlayerCore.FireSpawn spawn) => CommitWeapon(spawn);

        internal int CommitWeapon(PlayerCore.FireSpawn spawn)
        {
            int slot = spawn.SlotPref;
            while (slot >= 2 && Objects.Slots[slot].Active) slot--;
            if (slot < 2) return 0;
            var s = Objects.Slots[slot];
            s.StateLow = 0x80;                         // $CE57 LDA #$80 / STA $04D0,X
            s.Active = true;
            s.Flags = spawn.Flags;                     // $CE5D $0400,X = $0400
            s.X = spawn.X;                             // $CE81
            s.Y = spawn.Y;                             // $CEB6/$CECA, $0520 copied at $CECD
            s.Direction = spawn.Direction;             // $CED5 $0580,X = $52
            s.Behavior = spawn.Behavior;               // $CEDD $CF2E[$53]
            EnemyBehaviors.SetAnim(s, spawn.Template); // $CEE3 $FA6C with $CF32[$53]
            s.BehaviorParam = 0x01;                    // $CEEE $0570,X = #1
            if (spawn.CutYVelocity) { s.YVelInt = -1; s.YVelFrac = 0xAB; }
            Sfx?.Invoke(spawn.SfxId);                  // $CEE9 $F850 with $CF36[$53]
            return slot;
        }

        /// <summary>Per-frame pass (the master loop's bank-6 task; bank 7 $F8A7).</summary>
        public void RunFrame()
        {
            BeginNativeActorTiming();
            Player.GravityFrac = 0x40;
            ProjSlot = -1;
            HurtSlot = -1;
            // $8000 loop: slot 1's behavior runs first, then for slots 2..15 the
            // post-processing precedes the behavior (the RTS return address $8027
            // interleaves them exactly this way).
            DispatchSlot(1, postProcess: false);
            for (int slot = 2; slot < ObjectSystem.SlotCount; slot++)
                DispatchSlot(slot, postProcess: true);
            Player.GravityFrac = 0x40;
            BeginNativeBank1Timing();
            for (int slot = 1; slot < ObjectSystem.SlotCount; slot++)
            {
                MeasureNativeBank1Slot(slot);
                var state = Objects.Slots[slot];
                if (state.Active && state.Behavior >= 0x47)
                    BossBehaviors.Dispatch(slot, state, state.Behavior, this);
            }
        }

        private void DispatchSlot(int slot, bool postProcess)
        {
            var s = Objects.Slots[slot];
            if (postProcess)
            {
                MeasureNativePostProcess(s, slot);
                PostProcess(slot, s);
            }
            MeasureNativeDispatch(s, slot);
            if (!s.Active) return;                      // $04D0 bit7
            byte behavior = s.Behavior;
            if (behavior >= 0x47)
            {
                return;
            }
            MeasureNativeBehavior(s, slot);
            EnemyBehaviors.Dispatch(slot, s, behavior, this);
        }

        // ==================================================================
        // $8032-$816C per-slot post-processing
        // ==================================================================
        private void PostProcess(int slot, ObjectSystem.Slot s)
        {
            // $8032: $0570,X bit6 gate for the flash/projectile handling
            if ((s.BehaviorParam & 0x40) == 0)
            {
                ContactCheck(slot, s); // $813B
                return;
            }
            // $803C-$805B: while the flash counter runs the dispatcher ONLY toggles the
            // bit and jumps back to $813B — $8066 JSR $FAAE is reachable exclusively from
            // the $805E counter==0 branch. Without this gate a projectile (in practice the
            // hit puff itself, $04D0=$80/$0400=$90 after $F872) re-hits the enemy on the
            // following frame, and the $8096 health==0 test launches it one hit early
            // (m1_trench slot 0D died at f293 while the ROM keeps it walking).
            if (s.HitFlash != 0)
            {
                if ((s.HitFlash & 4) != 0) s.Flags &= 0xF7;   // $8041-$8044: three LSRs, original bit 2
                else s.Flags |= 0x08;
                s.HitFlash--;
                ContactCheck(slot, s); // $805B JMP $8039 → $813B
                return;
            }
            s.Flags &= 0xF7;                                            // $805E
            // $8066 projectile overlap
            if (!ProjectileOverlapHit(s))
            {
                ContactCheck(slot, s); // $813B
                return;
            }
            // $8079 compares Y-low only. Damage requires a projectile at least
            // five pixels above the target in these byte coordinates.
            if (s.Behavior is 0x1E or 0x34)
            {
                var proj = Objects.Slots[ProjSlot];
                if ((byte)proj.Y - (byte)s.Y >= -4) { SpecialDeathCheck(s); return; }
            }
            // $808B: HP >= $80 (gas-immune / boss) → special-death check only
            if ((sbyte)s.Health < 0) { SpecialDeathCheck(s); return; }
            if (s.Health == 0) { Death(s); return; }
            // $8096 weapon damage by the projectile's anim
            Sfx?.Invoke(0x1D);
            s.Health = (byte)(s.Health - ProjectileDamage(Objects.Slots[ProjSlot].AnimNumber));
            if ((sbyte)s.Health < 0) { Death(s); return; }
            s.HitFlash = 0x0F;
            // $80D8: the projectile bursts (unless behavior $07 / anim $17/$18)
            var p = Objects.Slots[ProjSlot];
            if (p.Behavior != 0x07 && p.AnimNumber != 0x17 && p.AnimNumber != 0x18)
                SpawnHitPuff();
            ContactCheck(slot, s);
        }

        /// <summary>Weapon damage by projectile anim ($80A0 table).</summary>
        public byte ProjectileDamage(byte projAnim)
        {
            switch (projAnim)
            {
                case 0x13: case 0x14: case 0x16: case 0x19: case 0x1A: return 1;
                case 0x18: return 2;
                case 0x17: case 0x29: return 3;
                default: return 1;
            }
        }

        /// <summary>$80F2 death: corpse pop (behavior 5) with rise velocity + SFX $1E.</summary>
        private void Death(ObjectSystem.Slot s)
        {
            if (s.Behavior == 0x05) return; // already dying ($816C guard)
            var p = Objects.Slots[ProjSlot];
            if (p.Behavior != 0x07 && p.AnimNumber != 0x17 && p.AnimNumber != 0x18)
                SpawnHitPuff();
            s.StateLow = 0;              // $04D0 = $80 (keep active, clear state)
            s.BehaviorParam = 0;
            s.XVelInt = 0;               // $0540
            s.PlacementIndex = 0xFF;
            s.Behavior = 0x05;
            s.YVelFrac = 0x44; s.YVelInt = 3;
            s.XVelFrac = 0x80;
            Sfx?.Invoke(0x1E);
        }

        /// <summary>$81C0 special deaths: ids {0F,17,1D,2A,30,32,34,42}.</summary>
        private void SpecialDeathCheck(ObjectSystem.Slot s)
        {
            switch (s.Behavior)
            {
                case 0x0F: case 0x17: case 0x1D: case 0x2A:
                case 0x30: case 0x32: case 0x34: case 0x42:
                    break;
                default:
                    return; // $81BF RTS
            }
            var p = Objects.Slots[ProjSlot];
            if (p.Behavior == 0x1F) return;              // $821C
            if (p.AnimNumber == 0x14 || p.AnimNumber == 0x16)
            {
                // $821D: clear the enemy outright
                s.Active = false; s.Flags = 0; s.Behavior = 0; s.PlacementIndex = 0xFF;
                return;
            }
            // $822E + $81FD: convert the projectile into a friendly pop (behavior $1F)
            p.Direction = p.Direction switch
            {
                0x01 or 0x09 or 0x05 => 0x0A,
                0x02 or 0x0A or 0x06 => 0x09,
                _ => p.Direction
            };
            p.XVelFrac = 0x80; p.YVelFrac = 0x80;
            p.XVelInt = 3; p.YVelInt = 3;
            p.Behavior = 0x1F;
            p.BehaviorParam = 0;
            Sfx?.Invoke(0x1A);
        }

        /// <summary>$813B enemy→player contact.</summary>
        private void ContactCheck(int slot, ObjectSystem.Slot s)
        {
            if (Player.InvulnFrames != 0) return;           // $7C
            if (!EnemyBehaviors.TouchTest(this, s)) return; // $FB7B (CS = not touching)
            byte playerAnim = Objects.Slots[0].AnimNumber;
            if (playerAnim == 0x04 || playerAnim == 0x0D)
            {
                // $816F spiky-armor bounce check
                switch (s.AnimNumber)
                {
                    case 0x40: case 0x4E: case 0x9F: case 0x7D:
                    case 0x62: case 0x55: case 0xA6:
                    {
                        int dir = s.AnimNumber == 0x4E ? s.Direction & 3 : s.Direction;
                        if (dir == Player.DirBits) break;          // same dir → hurt
                        if (EnemyBehaviors.DistX(this, s) < 8) break;
                        Sfx?.Invoke(0x1A);                          // bounce
                        if (s.Behavior != 0x06)
                        {
                            s.StateLow = (byte)0x80;
                            s.Behavior = 0x06;
                        }
                        return;
                    }
                }
            }
            if (s.AnimNumber < 0x3F) return;                // $814F: harmless classes
            if (Player.State == 0x07 || Player.State == 0x12) return;
            Sfx?.Invoke(0x15);                   // $8160
            HurtSlot = slot;                    // harness diagnostics
            HurtSlotX = s.X; HurtSlotY = s.Y; HurtSlotAnim = s.AnimNumber;
            HurtSlotBh = s.Behavior; HurtSlotParam = s.BehaviorParam;
            HurtSlotFlags = s.Flags; HurtSlotState = s.StateLow;
            Player.InvulnFrames = 0x3C;          // $8165 ($F9C2 only runs on $7C=$3C)
            Player.TakeHit(s.AnimNumber);        // $F9C2, with X still = this slot ($FA29)
        }

        // ==================================================================
        // Shared primitive surface (EnemyBehaviors / BossBehaviors call these)
        // ==================================================================

        /// <summary>$FAAE/$FB08 projectile→enemy overlap; sets ProjSlot ($0F) on hit.</summary>
        public bool ProjectileOverlapHit(ObjectSystem.Slot target)
        {
            for (int y = 4; y >= 2; y--) // $10 counts 4..2 ($FB06 loop)
            {
                var p = Objects.Slots[y];
                if (!p.Active || (p.Flags & 0x80) == 0) continue;
                if (p.Behavior == 0x1F) continue;
                if (!target.Active) continue;
                if (target.Behavior is 0x00 or 0x01 or 0x02 or 0x03 or 0x04) continue;
                if ((target.Flags & 0x80) == 0) continue;
                if ((target.Flags & 0x04) != 0) continue; // bit2: projectiles pass through
                // $FB12-$FB22 compares the low byte of the magnitude of the full X difference.
                // $FAF2 stages only Y-low, so $FB2A uses this same rectangle across room rows.
                int dx = Math.Abs(p.X - target.X) & 0xFF;
                int dy = Math.Abs((byte)p.Y - (byte)target.Y);
                int cls = target.BehaviorParam & 0x1F;
                if (dx < EnemyBehaviors.ProjectileXSize[cls] &&
                    dy < EnemyBehaviors.ProjectileYSize[cls])
                {
                    ProjSlot = y;
                    return true; // CC = hit
                }
            }
            return false;
        }

        /// <summary>$F872 retask the projectile slot into a hit puff. $FA84 (not the plain
        /// $FA6C setter) also restates the slot: $04D0=$80, $0400=$90.</summary>
        public void SpawnHitPuff()
        {
            if (ProjSlot < 0) return;
            var p = Objects.Slots[ProjSlot];
            p.AnimNumber = 0x14; p.AnimTimer = 0; p.AnimFrame = 0;   // $FA84
            p.StateLow = 0x80;
            p.Flags = 0x90;
            p.Behavior = 0x00;                                        // $F879
            p.BehaviorParam = 0x00;                                   // $F87C
        }

        /// <summary>$FA4C free object slot 15..4 (-1 = none).</summary>
        public int FindFreeSlot() => EnemyBehaviors.FindFreeSlot(this);

        public int FindSlotWithBehavior(byte behavior)
        {
            for (int i = 15; i >= 1; i--)
            {
                var t = Objects.Slots[i];
                if (t.Active && t.Behavior == behavior) return i;
            }
            return -1;
        }

        public int CountBehavior(byte behavior)
        {
            int n = 0;
            for (int i = 15; i >= 1; i--)
            {
                var t = Objects.Slots[i];
                if (t.Active && t.Behavior == behavior) n++;
            }
            return n;
        }

        /// <summary>$A3D8 scan slots $0C-$0E for the lit flamethrower (Moliarty).</summary>
        public int FindLitFlamethrower()
        {
            for (int i = 0x0C; i <= 0x0E; i++)
            {
                var t = Objects.Slots[i];
                if (t.T480 != 0)
                    return i;
            }
            return -1;
        }

        /// <summary>$EB52 probe (max tile type at the offset set); records ProbeResult ($10).</summary>
        public int Probe(ObjectSystem.Slot s, int setX, int setY)
        {
            ProbeResult = EnemyBehaviors.Probe(this, s, setX, setY);
            return ProbeResult;
        }

        /// <summary>$F200 move right with wall probe/snap (slot wrapper).</summary>
        public void WalkRight(ObjectSystem.Slot s, int probeSet, int probeY) =>
            EnemyBehaviors.WalkRight(this, s, probeSet, probeY);

        /// <summary>$F254 move left with wall probe/snap (slot wrapper).</summary>
        public void WalkLeft(ObjectSystem.Slot s, int probeSet, int probeY) =>
            EnemyBehaviors.WalkLeft(this, s, probeSet, probeY);

        /// <summary>$F2D7 fall-and-land (enemy path); also records the probe result.</summary>
        public bool FallLand(ObjectSystem.Slot s, int probeSet, int probeY)
        {
            bool landed = EnemyBehaviors.FallAndLand(this, s, probeSet, probeY);
            Probe(s, probeSet, probeY);
            return landed;
        }

        /// <summary>$FB7B enemy→player touch test.</summary>
        public bool TouchTest(ObjectSystem.Slot s) => EnemyBehaviors.TouchTest(this, s);

        /// <summary>$F880 restore the player idle anim per world (boss cinematic).</summary>
        public void RestorePlayerIdle()
        {
            Player.State = 0;
        }

        /// <summary>
        /// Serialize future-affecting dispatcher state (RNG counters $E4-$E7, boss
        /// globals, per-slot behavior timers).
        /// </summary>
        public void SaveState(System.IO.BinaryWriter w)
        {
            w.Write(EnemyBehaviors.RngE4);
            w.Write(EnemyBehaviors.RngE5);
            w.Write(EnemyBehaviors.RngE6);
            w.Write(EnemyBehaviors.RngE7);
            w.Write(BossBehaviors.DamageAccum);
            w.Write(BossBehaviors.InvulnTimer);
            w.Write(BossBehaviors.DefeatTimer);
            w.Write((byte)ProjSlot);
            foreach (var s in Objects.Slots)
            {
                w.Write(s.T480); w.Write(s.T490); w.Write(s.T4A0); w.Write(s.T4B0);
            }
        }

        public void LoadState(System.IO.BinaryReader r)
        {
            EnemyBehaviors.RngE4 = r.ReadByte();
            EnemyBehaviors.RngE5 = r.ReadByte();
            EnemyBehaviors.RngE6 = r.ReadByte();
            EnemyBehaviors.RngE7 = r.ReadByte();
            BossBehaviors.DamageAccum = r.ReadByte();
            BossBehaviors.InvulnTimer = r.ReadByte();
            BossBehaviors.DefeatTimer = r.ReadByte();
            ProjSlot = r.ReadByte();
            foreach (var s in Objects.Slots)
            {
                s.T480 = r.ReadByte(); s.T490 = r.ReadByte();
                s.T4A0 = r.ReadByte(); s.T4B0 = r.ReadByte();
            }
        }
    }
}
