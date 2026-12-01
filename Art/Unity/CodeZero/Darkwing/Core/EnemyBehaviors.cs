using System;

namespace Darkwing.Core
{
    /// <summary>
    /// Enemy behavior routines — transcription of PRG bank 6 ($82EF-$B5F3),
    /// dispatched through the $825F/$82A7 pointer table (ids $00-$46). Each
    /// handler mirrors the original's per-frame state machine for its slot:
    /// state var $04D0 low bits, timers $0480-$04B0, signed 8.8 velocities
    /// ($0530/$0540 X, $0550/$0560 Y up-positive) integrated exactly like the
    /// fixed-bank helpers ($F4FD/$F51B X, $F539/$F55E/$F5A4/$F581 Y), tile
    /// probes via the $ED19/$ECAD offset tables with the $ED85/$ED9D/$EDB3/
    /// $EDD2 snaps, RNG via the $E4-$E7 counters (doc §4), SFX via ctx.Sfx
    /// (the $F84E/$F850 sites), spawns through the slot pool ($FA4C/$FA84/
    /// $FA9A). Bank-1 boss ids (&gt;= $47) route to BossBehaviors.
    /// </summary>
    public static class EnemyBehaviors
    {
        // ==================================================================
        // RNG ($E4-$E7 zero-page counters; doc §4). Advanced in place at each
        // use site with `state[i] += state[i-1] + carry`; masked by the caller.
        // Deterministic; serialized via EnemyDispatcher.SaveState.
        // ==================================================================
        public static byte RngE4, RngE5, RngE6, RngE7;

        public static void ResetRng()
        {
            RngE4 = 0x88; RngE5 = RngE6 = RngE7 = 0; // RESET $C5A5-$C5A7 after RAM clear
        }

        /// <summary>Fixed bank $CAD8 -> $C2DE: feedback then four chained RORs.</summary>
        public static void AdvanceRng()
        {
            byte a = RngE4, b = RngE5, c = RngE6, d = RngE7;
            RngE4 = (byte)((a >> 1) | (((a ^ b) & 2) != 0 ? 0x80 : 0));
            RngE5 = (byte)((b >> 1) | ((a & 1) << 7));
            RngE6 = (byte)((c >> 1) | ((b & 1) << 7));
            RngE7 = (byte)((d >> 1) | ((c & 1) << 7));
        }

        // E5 += E4 + C ($8D2A, $8D3F, $A153, $ADCA, $B405)
        private static byte RngE5PlusE4(bool carry) { int v = RngE5 + RngE4 + (carry ? 1 : 0); RngE5 = (byte)v; return RngE5; }
        // E6 += E4 + C ($94FA)
        internal static byte RngE6PlusE4(bool carry) { int v = RngE6 + RngE4 + (carry ? 1 : 0); RngE6 = (byte)v; return RngE6; }
        // E6 += E7 + C ($8785 debris second-roll)
        private static byte RngE6PlusE7(bool carry) { int v = RngE6 + RngE7 + (carry ? 1 : 0); RngE6 = (byte)v; return RngE6; }
        // E6 += E5 + C ($8745/$875F debris)
        private static byte RngE6PlusE5(bool carry) { int v = RngE6 + RngE5 + (carry ? 1 : 0); RngE6 = (byte)v; return RngE6; }
        // E7 += E6 + C ($AA69-region / $8785 second E6 update uses E6 += E7)
        internal static byte RngE7PlusE6(bool carry) { int v = RngE7 + RngE6 + (carry ? 1 : 0); RngE7 = (byte)v; return RngE7; }
        // E5 += E4 - $0490,X (perturbed, $A7AB Bushroot — implemented at its site)
        // E4 += E5, E4 EOR $04F0 → E4/E6 (orb spawner $9447 — implemented at its site)
        private static void RngIncE6E7() { RngE6++; RngE7++; } // cheap bump (bank 6 $BAD0 class)

        // ---- per-site wrappers (BossBehaviors consumes these) ----
        internal static int RngE5Mask7(bool carry = false) => RngE5PlusE4(carry) & 7; // $9959 ball
        internal static int RngE5Mask15(bool carry = false) => RngE5PlusE4(carry);   // $AF74/$AAEC-class
        // $99EE wolf wait roll: the only entry is the equal CMP #$0D, so C is always 1 and
        // the roll is E6 = E7 + E6 + 1 with the index from the NEW E6 (E7 untouched).
        internal static int RngWolfWaitRoll() => RngE6PlusE7(true);
        // $9E81→$9F43 Liquidator turn roll: all three arena-mark BEQs leave C=1, so
        // E7 = E6 + E7 + 1 with the index from the NEW E7 (E6 untouched).
        internal static int RngLiquidatorTurnRoll() => RngE7PlusE6(true);
        // $A0ED: CPY #$47 in $8810 leaves C=1 through the state-0 geyser entry.
        internal static int RngGeyserPeakRoll() { RngE4 = (byte)(RngE5 + RngE4 + 1); return RngE4 & 7; }
        internal static int RngBushroot(int hop)                                    // $A7AB E5 += E4 - $0490
        {
            int sum = RngE5 + RngE4 + 1; // equal CMP at $A66C/$A670/$A674
            RngE5 = (byte)(sum - hop - (sum > 255 ? 0 : 1));
            return RngE5;
        }
        internal static int RngOrbVolley(ushort xPos, bool carry = false)           // $9447 ADC $E5 / EOR $04F0
        {
            int v = (RngE4 + RngE5 + (carry ? 1 : 0)) & 0xFF;
            v ^= xPos & 0xFF;
            RngE4 = (byte)v;
            RngE6 = (byte)v;
            return RngE4;
        }

        /// <summary>$B36A boss flash wrapper for BossBehaviors call sites.</summary>
        internal static void HitFlashShared(EnemyDispatcher ctx, ObjectSystem.Slot s) => BossBehaviors.HitFlash(ctx, s);

        // ---- aim tables exposed for the boss flamethrower ($A5B7-family sectors) ----
        internal static byte AimFracShared(int sector) => ThrowerFrac[sector & 0x0F];
        internal static byte AimIntShared(int sector) => ThrowerInt[sector & 0x0F];
        internal static byte AimYFracShared(int sector) => ThrowerYF2[sector & 0x0F];
        internal static sbyte AimYIntShared(int sector) => (sbyte)ThrowerYI2[sector & 0x0F];

        // ==================================================================
        // Hitbox tables (half-sizes, px; indexed by $0570 & $1F) — doc §5.4.
        // ==================================================================
        public static readonly byte[] ProjectileYSize = // $FB39
        {
            0x0F,0x0F,0x0D,0x0F,0x07,0x0B,0x0F,0x13,0x07,0x0B,0x04,0x09,0x13,0x07,0x07,0x07,
            0x0B,0x13,0x13,0x0D,0x0D,0x0F,0x04,0x13,0x03,0x03,0x03,0x03,0x03,0x03,0x03,0x03
        };
        public static readonly byte[] ProjectileXSize = // $FB59
        {
            0x0E,0x0E,0x0A,0x12,0x0E,0x12,0x0E,0x06,0x06,0x0E,0x04,0x0E,0x0E,0x0A,0x06,0x0A,
            0x0A,0x12,0x0A,0x0C,0x08,0x0C,0x03,0x0A,0x02,0x02,0x02,0x02,0x02,0x02,0x02,0x02
        };
        public static readonly byte[] TouchYHalf = // $FBE9
        {
            0x16,0x0C,0x12,0x16,0x0E,0x14,0x16,0x1C,0x16,0x12,0x0C,0x10,0x16,0x0E,0x14,0x0E,
            0x12,0x1A,0x1A,0x12,0x14,0x16,0x16,0x16,0x0E,0x0A,0x0A,0x0A,0x0A,0x0A,0x0A,0x0A
        };
        public static readonly byte[] TouchXHalf = // $FC09
        {
            0x16,0x0C,0x12,0x1A,0x0F,0x12,0x16,0x10,0x0C,0x16,0x0C,0x10,0x1A,0x12,0x13,0x12,
            0x12,0x16,0x12,0x12,0x10,0x14,0x1A,0x16,0x10,0x0A,0x0A,0x0A,0x0A,0x0A,0x0A,0x0A
        };

        // Probe offset tables (fixed bank), 108 bytes each: $ECAD Y / $ED19 X.
        // One table index selects BOTH offsets, and $EB52 advances the index by 1 per
        // sample, so a set is a run of points, not a triple of X with one Y.
        internal static readonly byte[] ProbeX =
        {
            0x0C,0x0C,0x0C, 0xF4,0xF4,0xF4, 0xF5,0x00,0x0B, 0xF5,0x00,0x0B,
            0x02,0x02,0x02, 0xFE,0xFE,0xFE, 0xFF,0x01,0x01, 0xFF,0x01,0x01,
            0x0C,0x0C,0x0C, 0xF4,0xF4,0xF4, 0xFF,0x00,0x01, 0xFF,0x00,0x01,
            0x09,0x09,0xF7, 0xF7,0xF8,0x08, 0xF8,0x08,0x14, 0x14,0xEC,0xEC,
            0xFF,0x01,0xFF, 0x01,0x04,0x04, 0x04,0xFC,0xFC, 0xFC,0xFF,0x00,
            0x01,0xFF,0x00, 0x01,0xFD,0x03, 0xFD,0x03,0x0C, 0x0C,0x0C,0xF4,
            0xF4,0xF4,0xF5, 0x00,0x0B,0xF5, 0x00,0x0B,0x10, 0x10,0x10,0xF0,
            0xF0,0xF0,0xF1, 0x00,0x0F,0xF1, 0x00,0x0F,0x10, 0x10,0x10,0xF0,
            0xF0,0xF0,0xF9, 0x00,0x07,0xF9, 0x00,0x07,0xF9, 0x07,0xFD,0x03
        };
        internal static readonly byte[] ProbeY =
        {
            0xF5,0x00,0x0B, 0xF5,0x00,0x0B, 0x0C,0x0C,0x0C, 0xF4,0xF4,0xF4,
            0xFF,0x01,0x01, 0xFF,0x01,0x01, 0x02,0x02,0x02, 0xFE,0xFE,0xFE,
            0xFF,0x00,0x01, 0xFF,0x00,0x01, 0x02,0x02,0x02, 0xFE,0xFE,0xFE,
            0xF9,0x07,0xF9, 0x07,0x08,0x08, 0xF8,0xF8,0xFC, 0x04,0xFC,0x04,
            0x02,0x02,0xFE, 0xFE,0xFD,0x00, 0x03,0xFD,0x00, 0x03,0xEC,0xEC,
            0xEC,0xFD,0xFD, 0xFD,0x10,0x10, 0xF0,0xF0,0xFD, 0x00,0x03,0xFD,
            0x00,0x03,0x04, 0x04,0x04,0xFC, 0xFC,0xFC,0xF1, 0x00,0x0F,0xF1,
            0x00,0x0F,0x10, 0x10,0x10,0xF0, 0xF0,0xF0,0xF9, 0x00,0x07,0xF9,
            0x00,0x07,0x08, 0x08,0x08,0xF8, 0xF8,0xF8,0x08, 0x08,0xFC,0xFC
        };

        // 24-sector direction → direction code table ($F9A2, 32 entries).
        internal static readonly byte[] SectorTable =
        {
            0x04,0x05,0x06,0x04, 0x08,0x07,0x06,0x04, 0x0C,0x0B,0x0A,0x04, 0x08,0x09,0x0A,0x04,
            0x04,0x03,0x02,0x04, 0x00,0x01,0x02,0x04, 0x0C,0x0D,0x0E,0x04, 0x00,0x0F,0x0E,0x04
        };
        // $9F3C maps the 16 angles returned by $F93F to direction bits.
        private static readonly byte[] SectorDir = { 0x08,0x09,0x09,0x09,0x01,0x05,0x05,0x05,0x04,0x06,0x06,0x06,0x02,0x0A,0x0A,0x0A };
        // $AA42/$AA52 give X speed in 8.8 format. $AA62/$AA72 give the same
        // magnitudes rotated by four angles for Y. Both halves of each table repeat.
        private static readonly ushort[] ChaserSpeed = { 0x0000, 0x0092, 0x010F, 0x0162, 0x0180, 0x0162, 0x010F, 0x0092 };

        // RNG result tables.
        private static readonly byte[] WalkerDelay = { 0x1E,0x3C,0x1E,0x78,0x78,0x1E,0x3C,0x1E };   // $8D37
        private static readonly byte[] WalkerHopYF = { (byte)0xDC,(byte)0x8C,(byte)0xDC,(byte)0x8C }; // $8D55
        private static readonly byte[] WalkerHopYI = { 0x03,0x05,0x03,0x05 };                          // $8D59
        private static readonly byte[] HopperDelay = { 0x1E,0x3C,0x5A,0x1E };                          // $9507
        private static readonly byte[] GrabberDelay = { 0x78,0x1E,0x3C,0x78,0x3C,0x1E,0x1E,0x3C };    // $9655
        private static readonly byte[] SwimmerWait = { 0x1E,0x3C,0x0F,0x3C };                          // $A160
        private static readonly byte[] DrifterDelay = { 0x40,0x30,0x40,0x30 };                         // $ADE6 (timer) / $ADEA (frac) / $ADEE (int)
        private static readonly byte[] DrifterFrac  = { (byte)0x80,0x00,(byte)0x80,0x00 };
        private static readonly byte[] DrifterInt   = { 0x01,0x02,0x01,0x02 };
        private static readonly byte[] DebrisVelFrac = { 0x1C,0x23,0x22,0x24,0x1C,0x1D,0x25,0x23,0x24,0x1C,0x1D,0x22,0x1D,0x25,0x1D,0x22,0x24,0x23,0x1C,0x22,0x25,0x23,0x25,0x1D,0x1D,0x25,0x23,0x1C,0x23,0x1D,0x22,0x1D }; // $87A2
        private static readonly byte[] DebrisVelFrac2 = { 0x1C,0x23,0x25,0x24,0x1C,0x1D,0x25,0x1C,0x1C,0x1C,0x1D,0x25,0x24,0x25,0x1D,0x25,0x24,0x23,0x1C,0x25,0x1D,0x23,0x25,0x1D,0x1D,0x25,0x23,0x1C,0x23,0x1D,0x25,0x1C }; // $87C2
        private static readonly byte[] FlyerDiveFrac = { 0x00,(byte)0x87,(byte)0xD4,(byte)0xB2,0x00,(byte)0xB2,(byte)0xD4,(byte)0x87,0x00,(byte)0x87,(byte)0xD4,(byte)0xB2,0x00,(byte)0xB2,(byte)0xD4,(byte)0x87 }; // $9EFC
        private static readonly byte[] FlyerDiveInt  = { 0x00,0x01,0x02,0x03,0x04,0x03,0x02,0x01,0x00,0x01,0x02,0x03,0x04,0x03,0x02,0x01 }; // $9F0C
        private static readonly byte[] FlyerRiseFrac = { 0x00,(byte)0xB2,(byte)0xD4,(byte)0x87,0x00,(byte)0x87,(byte)0xD4,(byte)0xB2,0x00,(byte)0xB2,(byte)0xD4,(byte)0x87,0x00,(byte)0x87,(byte)0xD4,(byte)0xB2 }; // $9F1C
        private static readonly byte[] FlyerRiseInt  = { 0x04,0x03,0x02,0x01,0x00,0x01,0x02,0x03,0x04,0x03,0x02,0x01,0x00,0x01,0x02,0x03 }; // $9F2C
        private static readonly byte[] ThrowerFrac = { 0x00,0x24,0x1F,(byte)0xC5,0x00,(byte)0xC5,0x1F,0x24,0x00,0x24,0x1F,(byte)0xC5,0x00,(byte)0xC5,0x1F,0x24 }; // $A799
        private static readonly byte[] ThrowerInt  = { 0x00,0x01,0x02,0x02,0x03,0x02,0x02,0x01,0x00,0x01,0x02,0x02,0x03,0x02,0x02,0x01 }; // $A7A9
        private static readonly byte[] ThrowerYF2  = { 0x00,(byte)0xC5,0x1F,0x24,0x00,0x24,0x1F,(byte)0xC5,0x00,(byte)0xC5,0x1F,0x24,0x00,0x24,0x1F,(byte)0xC5 }; // $A7B9
        private static readonly byte[] ThrowerYI2  = { 0x03,0x02,0x02,0x01,0x00,0x01,0x02,0x02,0x03,0x02,0x02,0x01,0x00,0x01,0x02,0x02 }; // $A7C9
        private static readonly byte[] HeavyVelFrac = { 0x00,(byte)0xFF,0x14,(byte)0xFF,0x4B,(byte)0xFF,(byte)0x9F,(byte)0xFF,0x00,0x00,0x61,0x00,(byte)0xB5,0x00,(byte)0xEC,0x00,0x00,0x01,(byte)0xEC,0x00,(byte)0xB5,0x00,0x61,0x00,0x00,0x00,(byte)0x9F,(byte)0xFF,0x4B,(byte)0xFF,0x14,(byte)0xFF }; // $8E55 (8.8 frac,hi per entry)
        private static readonly byte[] HeavyVelInt  = { 0x00,0x00,0x61,0x00,(byte)0xB5,0x00,(byte)0xEC,0x00,0x00,0x01,(byte)0xEC,0x00,(byte)0xB5,0x00,0x61,0x00,0x00,0x00,(byte)0x9F,(byte)0xFF,0x4B,(byte)0xFF,0x14,(byte)0xFF,0x00,(byte)0xFF,0x14,(byte)0xFF,0x4B,(byte)0xFF,(byte)0x9F,(byte)0xFF }; // $8E75
        private static readonly byte[] HeavyPhase  = { 0x09,0x0A,0x0B,0x0C,0x0D,0x0E,0x0F,0x01,0x02,0x03,0x04,0x05,0x06,0x07,(byte)0xBD,(byte)0xD0 }; // $8E95
        private static readonly byte[] SwimmerWalkLen = { (byte)0x98,0x78,0x58,(byte)0xC8 }; // $9420
        private static readonly byte[] AimFrac  = { 0x00,0x61,(byte)0xB5,(byte)0xEC,0x00,(byte)0xEC,(byte)0xB5,0x61,0x00,0x61,(byte)0xB5,(byte)0xEC,0x00,(byte)0xEC,(byte)0xB5,0x61 }; // $B193
        private static readonly byte[] AimInt   = { 0x00,0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x01,0x00,0x00,0x00 }; // $B1A3
        private static readonly byte[] AimYFrac = { 0x00,(byte)0xEC,(byte)0xB5,0x61,0x00,0x61,(byte)0xB5,(byte)0xEC,0x00,(byte)0xEC,(byte)0xB5,0x61,0x00,0x61,(byte)0xB5,(byte)0xEC }; // $B1B3
        private static readonly byte[] AimYInt  = { 0x01,0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00,0x00 }; // $B1C3
        private static readonly byte[] BombHopFrac = { (byte)0xDC,(byte)0xBE,(byte)0x80,0x03 }; // $B5EB
        private static readonly byte[] BombHopInt  = { 0x03,0x01,0x00,0x00 };                   // $B5EE
        private static readonly byte[] BallBounceFrac = { (byte)0xDC,(byte)0x8C,(byte)0xEA,(byte)0x8C }; // $B427
        private static readonly byte[] BallBounceInt  = { 0x03,0x05,0x07,0x05 };                          // $B42B

        // ==================================================================
        // Object type table (bank 4 $8AB3/$8C57; 105 records [flags, behavior,
        // anim, param] + 105 HP). Loaded from Art/Unity/CodeZero/Darkwing/Data/object_types.bytes.
        // ==================================================================
        public static byte[] TypeFlags = new byte[0];
        public static byte[] TypeBehavior = new byte[0];
        public static byte[] TypeAnim = new byte[0];
        public static byte[] TypeParam = new byte[0];
        public static byte[] TypeHp = new byte[0];

        public static void LoadTypeTable(byte[] data)
        {
            if (data == null || data.Length < 525) return;
            TypeFlags = new byte[105]; TypeBehavior = new byte[105];
            TypeAnim = new byte[105]; TypeParam = new byte[105]; TypeHp = new byte[105];
            for (int t = 0; t < 105; t++)
            {
                TypeFlags[t] = data[t * 4];
                TypeBehavior[t] = data[t * 4 + 1];
                TypeAnim[t] = data[t * 4 + 2];
                TypeParam[t] = data[t * 4 + 3];
                TypeHp[t] = data[420 + t];
            }
        }

        /// <summary>Type table row for a placed type ($FF = terminator, never an object).</summary>
        public static bool TryGetType(int type, out byte flags, out byte behavior, out byte anim, out byte param, out byte hp)
        {
            flags = behavior = anim = param = hp = 0;
            if (type < 0 || type >= 105) return false;
            flags = TypeFlags.Length == 105 ? TypeFlags[type] : (byte)0xD0;
            behavior = TypeBehavior.Length == 105 ? TypeBehavior[type] : (byte)0;
            anim = TypeAnim.Length == 105 ? TypeAnim[type] : (byte)0;
            param = TypeParam.Length == 105 ? TypeParam[type] : (byte)0;
            hp = TypeHp.Length == 105 ? TypeHp[type] : (byte)1;
            return true;
        }

        // ==================================================================
        // Dispatch (bank 6 $8000 target table)
        // ==================================================================
        public static void Dispatch(int slot, ObjectSystem.Slot s, byte behavior, EnemyDispatcher ctx)
        {
            switch (behavior)
            {
                case 0x00: case 0x44: case 0x45: break;                    // $82EF RTS no-op
                case 0x01: GasCloud(s, ctx); break;                        // $82F0 normal gas cloud
                case 0x02: GasLob(s, ctx); break;                          // $8385 lobbed gas
                case 0x03: ThunderBolt(s, ctx); break;                     // $841C thunder bolt
                case 0x04: ArrowBomb(s, ctx); break;                       // $85BC arrow/bomb
                case 0x05: DeathPop(s, ctx); break;                        // $86A2 corpse pop
                case 0x06: BounceAway(s, ctx); break;                      // $87E2 spiky bounce
                case 0x07: LobSplitter(s, ctx); break;                     // $85FF 8-dir splitter
                case 0x08: LingeringGasOrBonus(s, ctx); break;             // $8837 lingering gas / bonus pickup
                case 0x09: Pickup(s, ctx); break;                          // $8A1A weapon pickup
                case 0x0A: Debris(s, ctx); break;                          // $8B80 death debris
                case 0x0B: EightDirMover(s, ctx); break;                   // $8BDA 8-direction mover
                case 0x0C: case 0x0D: ThugWalker(s, ctx); break;           // $8C34 thug walker
                case 0x0E: BayonetWalker(s, ctx); break;                   // $8DAF aggro walker
                case 0x0F: HeavyImmuneWalker(s, ctx); break;               // $8EA3 gas-immune heavy
                case 0x10: ClimberFrog(s, ctx); break;                     // $906A wall climber
                case 0x11: case 0x16: Carrier(s, ctx); break;              // $90D3 carried/grabbed enemy
                case 0x12: PipePopper(s, ctx); break;                      // $9265 sewer pipe popper
                case 0x13: case 0x14: case 0x19: case 0x1C: Swimmer(s, ctx); break; // $92E6 swimmer family
                case 0x15: case 0x38: Riser(s, ctx); break;                // $A41E riser bomb
                case 0x17: Hopper(s, ctx); break;                          // $9424 fish hopper
                case 0x18: SwayWick(s, ctx); break;                        // $950B sway swinger
                case 0x1A: SwayPendulum(s, ctx); break;                    // $954B pendulum sway
                case 0x1B: Grabber(s, ctx); break;                         // $95B8 grabber clock
                case 0x1D: HeavyCharger(s, ctx); break;                    // $98EE heavy ceiling charger
                case 0x1E: FallingSpike(s, ctx); break;                    // $9ABE falling spike
                case 0x1F: FriendlyPop(s, ctx); break;                     // $8812 converted friendly
                case 0x20: Patroller(s, ctx); break;                       // $9A03 patroller + throw
                case 0x21: case 0x22: VineSnapper(s, ctx); break;          // $9F4C forest vine
                case 0x23: Sinker(s, ctx); break;                          // $9BC9 sinking riser
                case 0x24: Diver(s, ctx); break;                           // $9C8A sewer diver
                case 0x25: BombFrog(s, ctx); break;                        // $A6B4 bombing frog
                case 0x26: Roamer(s, ctx); break;                          // $A09C wanderer
                case 0x27: Faller(s, ctx); break;                          // $A7D9 ceiling dropper
                case 0x28: Jumper(s, ctx); break;                          // $A8BB jumper
                case 0x29: Shooter(s, ctx); break;                         // $9E85 aimed shooter
                case 0x2A: Floater(s, ctx); break;                         // $9DBD floating mine
                case 0x2B: Chaser(s, ctx); break;                          // $A9BF warehouse chaser
                case 0x2C: Bouncer(s, ctx); break;                         // $AA82 accelerating bouncer
                case 0x2D: Dropper(s, ctx); break;                         // $A53E dropper spawner
                case 0x2E: Zipper(s, ctx); break;                          // $A00A fast zipper
                case 0x2F: Spitter(s, ctx); break;                         // $ABBE wall spitter
                case 0x30: Slider(s, ctx); break;                          // $AD5B sliding turret
                case 0x31: LingerGrant(s, ctx); break;                   // $883F lingering-gas body
                case 0x32: SkyBomber(s, ctx); break;                       // $B007 falling bomber
                case 0x33: Rainmaker(s, ctx); break;                       // $AAD1 waterfall spawner
                case 0x34: DiveBomber(s, ctx); break;                      // $ADF2 dive bomber
                case 0x35: Hopper2(s, ctx); break;                         // $AC2C hopping turret
                case 0x36: case 0x3E: Flinger(s, ctx); break;              // $A28F grab-and-throw
                case 0x37: QuackerjackCore6(s, ctx); break;                // $965D boss core (bank-6 copy)
                case 0x39: Roller(s, ctx); break;                          // $A164 steam roller
                case 0x3A: Flyer(s, ctx); break;                           // $9FCB swooping flyer
                case 0x3B: Jumper2(s, ctx); break;                         // $A631 jumper variant
                case 0x3C: Stalker(s, ctx); break;                         // $AEBC stalker bomber
                case 0x3D: MiniDoor(s, ctx); break;                        // $B1D3 spawned door prop
                case 0x3F: PickupGrant(s, ctx); break;                     // $8A22 pickup grant body
                case 0x40: case 0x41: HoverBomber(s, ctx); break;          // $B2FC hovering bomber
                case 0x42: Licker(s, ctx); break;                          // $B483 tower licker
                case 0x43: Lobber(s, ctx); break;                          // $B570 hop lobber
                case 0x46: GrabbedCarrier(s, ctx); break;                  // $9822 grab-carry controller
                default: break; // unreachable: table covers $00-$46
            }
        }

        // ==================================================================
        // Shared fixed-bank helper transcriptions
        // ==================================================================

        /// <summary>$FA6C SetAnim X: anim = A, frame/timer = 0.</summary>
        internal static void SetAnim(ObjectSystem.Slot s, byte anim)
        {
            s.AnimNumber = anim; s.AnimFrame = 0; s.AnimTimer = 0;
        }

        /// <summary>$FA9A kill slot X: LDA #$00 → $04D0,X / $0400,X / $04C0,X / $04E0,X,
        /// then #$FF → $0590,X. $04D0 is zeroed as a whole byte, so the low state nibble
        /// goes with it — clearing only bit7 would leave $80|state and keep the slot readable
        /// as state 1 by the $8000 dispatcher.</summary>
        internal static void KillSlot(ObjectSystem.Slot s)
        {
            s.Active = false; s.StateLow = 0; s.Flags = 0; s.HitFlash = 0;
            s.Behavior = 0; s.PlacementIndex = 0xFF;
        }

        /// <summary>$FA4C checks slots 15..5. Reaching slot 4 signals a full object pool.</summary>
        internal static int FindFreeSlot(EnemyDispatcher ctx)
        {
            for (int i = 15; i >= 5; i--)
                if (!ctx.Objects.Slots[i].Active) return i;
            return -1;
        }

        /// <summary>$FA5C find free projectile slot 4..1 (returns -1 = none/CS).</summary>
        internal static int FindFreeProjSlot(EnemyDispatcher ctx)
        {
            for (int i = 4; i >= 2; i--)
                if (!ctx.Objects.Slots[i].Active) return i;
            return -1;
        }

        /// <summary>$FA84 spawn-init slot Y: anim A, frame/timer 0, active, flags $90.</summary>
        internal static void SpawnInit(EnemyDispatcher ctx, int y, byte anim)
        {
            var t = ctx.Objects.Slots[y];
            SetAnim(t, anim);
            t.Active = true;
            t.StateLow = 0x80; // $FA84-$FA89 re-arms the complete state byte
            t.Flags = 0x90;
        }

        /// <summary>$FC29 mark placement index in the $0340 already-spawned bitmask.</summary>
        internal static void MarkPlacement(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (s.PlacementIndex == 0xFF) return;
            ctx.Objects.MarkSpawned(s.PlacementIndex);
        }

        // ---- 8.8 position/velocity integration ----

        /// <summary>$F4FD X += ($0540.$0530) unsigned 16.8.</summary>
        internal static void IntegrateXPos(ObjectSystem.Slot s)
        {
            int acc = (s.X << 8) | s.XFrac;
            acc += (s.XVelInt << 8) | s.XVelFrac;
            s.X = (ushort)((acc >> 8) & 0xFFFF);
            s.XFrac = (byte)acc;
        }

        /// <summary>$F51B X -= ($0540.$0530).</summary>
        internal static void IntegrateXNeg(ObjectSystem.Slot s)
        {
            int acc = (s.X << 8) | s.XFrac;
            acc -= (s.XVelInt << 8) | s.XVelFrac;
            s.X = (ushort)((acc >> 8) & 0xFFFF);
            s.XFrac = (byte)acc;
        }

        /// <summary>$F539 Y += ($0560.$0550) (down-positive mover convention).</summary>
        internal static void IntegrateYAdd(ObjectSystem.Slot s)
        {
            int acc = (s.Y << 8) | s.YFrac;
            acc += (s.YVelInt << 8) | s.YVelFrac;
            s.Y = (ushort)((acc >> 8) & 0xFFFF);
            s.YFrac = (byte)acc;
        }

        /// <summary>$F539 exactly, including the $F54C-$F55A screen radix: the byte written
        /// to $0510,X is kept under $F0, and the row byte $0520,X takes the carry out of
        /// <c>ADC #$0F</c> — which is always 1 here, because the CMP only passes at ≥ $F0.</summary>
        internal static void IntegrateYRideSlot(ObjectSystem.Slot s)
        {
            int frac = s.YFrac + s.YVelFrac;                                  // $F53C ADC $0550,X
            s.YFrac = (byte)frac;
            int lo = ((s.Y & 0xFF) + (s.YVelInt & 0xFF) + (frac >> 8)) & 0xFF; // $F546 ADC $0560,X
            s.Y = (ushort)((s.Y & 0xFF00) | lo);                              // $F549 STA $0510,X
            if (lo >= 0xF0)                                                   // $F54C CMP #$F0
                s.Y = (ushort)((((s.Y >> 8) + 1) << 8) | ((lo + 0x0F + 1) & 0xFF)); // $F550-$F55A
        }

        /// <summary>$F5C9: apply the 8.8 Y velocity through the branch that matches its sign
        /// (non-negative → $F581 at $F5D4, negative → $F5A4), then $F5DA decays the velocity by
        /// $0099 and clamps a fall at $F8.00. Both calls use JMP, so the decay always runs.</summary>
        internal static void ApplyYVelocityDecay(ObjectSystem.Slot s, byte gravityFrac)
        {
            if (s.YVelInt >= 0) IntegrateYRising(s);          // $F5CC BPL $F5D4
            else IntegrateYSub(s);                            // $F5CE JSR $F5A4
            ApplyGravity(s, gravityFrac);                     // $F5D1/$F5D7 JMP $F5DA
        }

        /// <summary>$F55E/$F581/$F5A4 Y -= ($0560.$0550) (up-positive velocity).</summary>
        internal static void IntegrateYSub(ObjectSystem.Slot s)
        {
            int f = s.YFrac - s.YVelFrac;                       // $0460 -= $0550
            s.YFrac = (byte)f;
            int low = (s.Y & 0xFF) - (s.YVelInt & 0xFF) - (f < 0 ? 1 : 0); // $0510 -= $0560
            int screen = s.Y >> 8;
            low &= 0xFF;
            if (low >= 0xF0) { low -= 240; screen++; }          // $F5BB screen radix
            s.Y = (ushort)(((screen & 0xFF) << 8) | low);
        }

        /// <summary>$F581 rising integrate: same subtraction, but a borrow dips into the
        /// previous screen and steps 16 px further so the pixel byte stays under 240.</summary>
        internal static void IntegrateYRising(ObjectSystem.Slot s)
        {
            int f = s.YFrac - s.YVelFrac;
            s.YFrac = (byte)f;
            int low = (s.Y & 0xFF) - (s.YVelInt & 0xFF) - (f < 0 ? 1 : 0);
            int screen = s.Y >> 8;
            if (low < 0) { low = (low - 16) & 0xFF; screen--; } // $F596
            s.Y = (ushort)(((screen & 0xFF) << 8) | (low & 0xFF));
        }

        /// <summary>$F5DA gravity: velocity -= $99/256, clamp fall to 8.00.</summary>
        internal static void ApplyGravity(ObjectSystem.Slot s, byte gravityFrac)
        {
            int v = (sbyte)s.YVelInt * 256 + s.YVelFrac;
            v -= gravityFrac;
            if ((byte)(v >> 8) >= 0x80 && (byte)(v >> 8) < 0xF9) v = -0x0800; // $F5EB clamps F8.xx too
            s.YVelInt = (sbyte)((v >> 8) & 0xFF);
            s.YVelFrac = (byte)v;
        }

        /// <summary>$F5FC cut velocity to -0.33 (landing).</summary>
        internal static void CutVelocity(ObjectSystem.Slot s)
        {
            s.YVelFrac = 0xAB; s.YVelInt = -1;
        }

        // ---- Probes ($EB52) + snaps ($ED85/$ED9D/$EDB3/$EDD2) ----

        /// <summary>
        /// $EB52/$EBE8 probe. ONE table index selects the X offset ($ED19) and the Y
        /// offset ($ECAD) together and the sampling loop advances that index by one per
        /// point ($EBA4 INC $40 / DEC $41), so a set is setY+1 points at indices
        /// setX..setX+setY — a floor set is ±11 at +12, a side set is +12 at −11/0/+11.
        /// Returns the max tile type ($10): 0 air, 1 one-way, >= 3 solid; 6/7 zero it
        /// ($EBE3) and 7 also sets $0400 bit5 ($EBDB). The last point sampled stays in
        /// ctx.ProbePointX/Y ($06/$07) because the snaps align to it, not to the slot.
        /// </summary>
        internal static byte Probe(EnemyDispatcher ctx, ObjectSystem.Slot s, int setX, int setY)
        {
            if (ctx.Tiles == null) return 0;
            byte result = 0;
            bool enemy = ctx.Objects != null && System.Array.IndexOf(ctx.Objects.Slots, s) >= 2;
            var map = ctx.Tiles as LevelTileMap;
            for (int i = 0; i <= setY; i++)
            {
                int idx = setX + i;
                int px = (s.X + (sbyte)ProbeX[idx]) & 0xFFFF;   // $06/$03 (high = cell column)
                int py = ProbePointY(s, (sbyte)ProbeY[idx]);
                if (map != null) py = map.ProbeAddress.SelectPoint(px, py);
                ctx.ProbePointX = px;
                ctx.ProbePointY = py;
                // $EC4D-$EC64: an enemy (X >= 2) cannot probe into another
                // vertical viewport. The subtraction is in the ROM's row/low-byte
                // representation, including the borrow from low - $FA into row - $FB.
                // Eagerly decoding the next room invented a floor for sewer $37.
                int relativeY = (ushort)(py - ((ctx.Player.ScrollYRow << 8) | ctx.Player.ScrollY));
                byte t = 0;
                if (!enemy || relativeY < 0x100)
                {
                    if (map == null) t = ctx.Tiles.TypeAt(px, py);
                    else
                    {
                        byte index = map.ProbeAddress.WindowIndex(px);
                        t = (px & 0x8000) != 0 ? map.ReadWrappedProbe(index, map.ProbeAddress.Quadrant, out _)
                            : map.ActorTypeAt(px, py, s.Behavior is 3 or 0x39);
                    }
                }
                if (t > result) result = t;
                if (enemy && result >= 2) break;                    // $EB9A-$EBA2 retain this point for the snap
            }
            if (result == 7) s.Flags |= 0x20;                   // $EBDB
            if (result == 6 || result == 7) result = 0;         // $EBE3
            ctx.ProbeResult = result;                            // $10
            return result;
        }

        /// <summary>
        /// $EC1B-$EC4B: Y is mixed-radix — the low byte is a pixel inside a 240 px screen
        /// and the high byte counts screens, so a point landing in [$F0,$FF] normalizes by
        /// ±16 and carries into the screen byte ($F5BB/$EC47 do the same for positions).
        /// </summary>
        private static int ProbePointY(ObjectSystem.Slot s, int off)
        {
            int low = (s.Y & 0xFF) + off;
            int screen = s.Y >> 8;
            if (low >= 0xF0) { low = (low + 16) & 0xFF; screen++; }
            else if (low < 0) { low = (low - 16) & 0xFF; screen--; }
            return ((screen & 0xFF) << 8) | (low & 0xFF);
        }

        /// <summary>$ED85 snap left after pushing right into a wall (aligns the probe point).</summary>
        internal static void SnapXWallRight(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.X = (ushort)((s.X - (ctx.ProbePointX & 0x0F)) & 0xFFFF);
        }

        /// <summary>$ED9D snap right after pushing left into a wall.</summary>
        internal static void SnapXWallLeft(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.X = (ushort)((s.X + 16 - (ctx.ProbePointX & 0x0F)) & 0xFFFF);
        }

        /// <summary>$EDD2 snap up onto the floor tile top (aligns the probe point Y).</summary>
        internal static void SnapToFloor(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int low = (s.Y & 0xFF) - (ctx.ProbePointY & 0x0F);
            int screen = s.Y >> 8;
            if (low < 0) { low += 240; screen--; }
            s.Y = (ushort)(((screen & 0xFF) << 8) | low);
        }

        /// <summary>$EDB3 snap down below a ceiling tile.</summary>
        internal static void SnapToCeiling(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int low = (s.Y & 0xFF) + 16 - (ctx.ProbePointY & 0x0F);
            int screen = s.Y >> 8;
            if (low >= 240) { low -= 240; screen++; }
            s.Y = (ushort)(((screen & 0xFF) << 8) | low);
        }

        /// <summary>
        /// $F200 move right at own velocity, probe right wall (set A, y Y), snap, face right.
        /// Returns the probe code left in $10 (callers like $8CF4 read it after the move).
        /// </summary>
        internal static byte WalkRight(EnemyDispatcher ctx, ObjectSystem.Slot s, int probeSet, int probeY)
        {
            IntegrateXPos(s);
            byte code = Probe(ctx, s, probeSet, probeY);
            if (code >= 3) SnapXWallRight(ctx, s);
            s.Flags |= 0x40;
            return code;
        }

        /// <summary>$F254 move left at own velocity, probe left wall (set 3), snap, face left.</summary>
        internal static byte WalkLeft(EnemyDispatcher ctx, ObjectSystem.Slot s, int probeSet, int probeY)
        {
            IntegrateXNeg(s);
            byte code = Probe(ctx, s, probeSet, probeY);
            if (code >= 3) SnapXWallLeft(ctx, s);
            s.Flags = (byte)(s.Flags & ~0x40);
            return code;
        }

        /// <summary>
        /// $F2D7 enemy path: integrate vertical velocity, apply gravity, probe
        /// floor at (setX, setY); lands (returns true) → $EDD2 snap + $F5FC cut.
        /// Rising into a ceiling ($EDB3 snap + cut) returns false.
        /// </summary>
        internal static bool FallAndLand(EnemyDispatcher ctx, ObjectSystem.Slot s, int probeSet, int probeY)
        {
            if (s.YVelInt < 0) // falling ($F2E8 BMI → $F5A4)
            {
                IntegrateYSub(s);
                ApplyGravity(s, ctx.Player.GravityFrac);            // $F31F
                byte floor = Probe(ctx, s, probeSet, probeY);       // $F326
                if (floor == 0) return false;
                // $F32E-$F344 (enemy branch, $F33A CPX #$01): any solid type snaps and lands;
                // type 1 only while the probe point sits in the first half of its 16 px block
                // ($F332 LDA $07 / AND #$0F / CMP #$08). $EDD2 + $F5FC + SEC.
                if (floor >= 2 || (floor == 1 && (ctx.ProbePointY & 0x0F) < 8))
                {
                    SnapToFloor(ctx, s);
                    CutVelocity(s);
                    return true;
                }
                return false;
            }
            // rising ($F3C4): $F581 integrate, gravity, then the probe index widens by the
            // sample count ($40 = $40 + $41 + 1) so the points sit above the head.
            IntegrateYRising(s);
            ApplyGravity(s, ctx.Player.GravityFrac);                // $F42A
            // $F432/$F436: for an enemy ANY non-zero probe ($EDB3) snap plus ($F471) cut, and
            // $F474 always clears carry — hitting a ceiling is never a landing.
            if (Probe(ctx, s, probeSet + probeY + 1, probeY) >= 1)
            {
                SnapToCeiling(ctx, s);
                CutVelocity(s);
            }
            return false;
        }

        // $F2AF uses the actor's downward speed unchanged. $F2BD snaps on class 3 or higher.
        private static byte DescendAndProbe(EnemyDispatcher ctx, ObjectSystem.Slot s, int probeSet, int lastPoint)
        {
            IntegrateYRideSlot(s);
            byte hit = Probe(ctx, s, probeSet, lastPoint);
            if (hit >= 3) SnapToFloor(ctx, s);
            return hit;
        }

        // ---- Direction/aim helpers ----

        /// <summary>$F928 |player.X - s.X| (16-bit, returned as the original's byte).</summary>
        internal static int DistX(EnemyDispatcher ctx, ObjectSystem.Slot s) =>
            Math.Abs((int)(short)(ctx.Player.X - s.X)) & 0xFF;

        /// <summary>$F919 |player.Y - s.Y| (low byte).</summary>
        internal static int DistY(EnemyDispatcher ctx, ObjectSystem.Slot s) =>
            Math.Abs((ctx.Player.Y & 0xFF) - (s.Y & 0xFF));

        /// <summary>$F93F 24-sector code to the player (0-$1F; table SectorTable).</summary>
        internal static int SectorToPlayer(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            // $F949/$F964 use the borrow of the full coordinate subtraction for
            // the quadrant. $F95A/$F973 retain only the low byte of each magnitude.
            int dy = ctx.Player.Y - s.Y;
            int dx = ctx.Player.X - s.X;
            int y = (dy < 0 ? 4 : 0) | (dx < 0 ? 2 : 0);
            int ady = Math.Abs(dy) & 0xFF;
            int adx = Math.Abs(dx) & 0xFF;
            if (adx < ady) { (adx, ady) = (ady, adx); y += 1; } // dominant axis first
            int refine = 0;
            int q = adx >> 2;
            if (q < ady) refine = 1;
            if ((q << 1) < ady) refine = 2;
            return (y << 2) + refine;
        }

        /// <summary>Direction bits for the sector to the player ($9F3C via the sector code).</summary>
        internal static byte DirToSector(EnemyDispatcher ctx, ObjectSystem.Slot s) =>
            SectorDir[SectorTable[SectorToPlayer(ctx, s) & 31] & 0x0F];

        /// <summary>$F7EE face the player: dir 1 (right) unless the player is to the left.</summary>
        internal static void FacePlayer(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.Direction = (short)(s.X - ctx.Player.X) >= 0 ? (byte)2 : (byte)1;
        }

        /// <summary>$F808 apply dir bit0 to the flags h-flip bit6.</summary>
        internal static void ApplyFacing(ObjectSystem.Slot s)
        {
            if ((s.Direction & 1) != 0) s.Flags |= 0x40;
            else s.Flags = (byte)(s.Flags & ~0x40);
        }

        /// <summary>$F81D face the player + apply facing.</summary>
        internal static void FacePlayerApply(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            FacePlayer(ctx, s);
            ApplyFacing(s);
        }

        /// <summary>$F808-with-dir-3-rotate: some callers pass $0580 pre-xored.</summary>
        internal static void SetVel(ObjectSystem.Slot s, byte frac, byte xFrac, byte yFrac, sbyte yInt)
        {
            s.XVelFrac = xFrac; s.YVelFrac = yFrac; s.YVelInt = yInt;
        }

        /// <summary>$882C init a spawned child's X velocity ($0530=0, $0540=3 → 3.00 rightward base).</summary>
        internal static void InitChildVel(ObjectSystem.Slot s)
        {
            s.XVelFrac = 0; s.XVelInt = 3;
        }

        // ---- Shared spawners ----

        /// <summary>$8D61 walker gas throw: spawn a behavior-1 cloud offset ±$12 by dir bit1.</summary>
        internal static void SpawnWalkerGas(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEE) : 0x0012; // $8DAB {$0012, $FFEE}
            int px = (short)(s.X + off);
            t.X = (ushort)px;
            t.Y = (ushort)(s.Y - 2);
            SpawnInit(ctx, y, 0x40);
            t.Behavior = 0x01;
            t.BehaviorParam = 0x0A;
            t.StateLow = 0x01;
            InitChildVel(t);
        }

        /// <summary>$8634 arrow/bomb split: spawn 2 behavior-7 clouds (dirs from $869C).</summary>
        internal static void SpawnSplitClouds(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int n = 1;
            while (n >= 0)
            {
                int y = FindFreeProjSlot(ctx);
                if (y < 0) return;
                var t = ctx.Objects.Slots[y];
                t.X = s.X; t.Y = s.Y;
                t.BehaviorParam = 0x01;
                t.YVelFrac = 0x2E; t.XVelFrac = 0x2E;
                t.YVelInt = 3; t.XVelInt = 3;
                t.Behavior = 0x07;
                SpawnInit(ctx, y, (byte)(0x1A - n));
                t.Direction = (byte)(((s.Direction & 2) != 0 ? 6 : 5) + n * 4);
                n--;
            }
        }

        /// <summary>$8715 death debris: 1 (sometimes 2) behavior-0A chunks with RNG velocities.</summary>
        internal static void SpawnDeathDebris(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X; t.Y = s.Y;
            t.BehaviorParam = 0x06;
            t.Health = 0;
            byte debrisAnim;
            if (s.AnimNumber == 0x38)
            {
                byte r = RngE6PlusE5(true); // $8745: carry from CMP #$38 (equal)
                if (r < 0x50) return;
                debrisAnim = DebrisVelFrac2[r & 0x1F];
            }
            else
            {
                byte r = RngE6PlusE5(s.AnimNumber >= 0x38); // $875F inherits CMP #$38
                if (r < 0x7F) return;
                debrisAnim = DebrisVelFrac[r & 0x1F];
            }
            SpawnInit(ctx, y, debrisAnim);
            t.Behavior = 0x0A;
            t.YVelFrac = 0xAB; t.YVelInt = -1;
            byte r2 = RngE6PlusE7(true); // $8785: successful CMP #$50/#$7F, FA84 preserves carry
            if (r2 == 0x30 || r2 == 0x50 || r2 == 0x80 || r2 == 0xA0)
                SpawnInit(ctx, y, 0x1E); // second-roll retask of the same slot
        }

        /// <summary>$8B34 flying pickup icon: behavior-0B mover rising at 0.5 px/f.</summary>
        internal static void SpawnPickupFlyer(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X; t.Y = s.Y;
            SpawnInit(ctx, y, (byte)((s.AnimNumber - 0x1C) + 0x1F)); // $8B7D table
            t.Behavior = 0x0B;
            t.Direction = 0x08;
            t.BehaviorParam = 0;
            t.Health = 0;
            t.YVelInt = 0; t.YVelFrac = 0x80;
        }

        /// <summary>$97E0 Quackerjack ball child: anim $14 puff child at Y-$18.</summary>
        internal static void SpawnBallChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X;
            t.Y = (ushort)(s.Y - 0x18);
            t.BehaviorParam = 0; t.XVelFrac = 0; t.XVelInt = 0;
            t.YVelFrac = 0; t.YVelInt = 0;
            t.Behavior = 0;
            SpawnInit(ctx, y, 0x14);
            t.Direction = (byte)(s.Direction ^ 3);
        }

        // ==================================================================
        // Projectile behaviors (player doc §7)
        // ==================================================================

        /// <summary>$82F0 behavior 1: normal gas cloud. Horizontal 4 px/f (6 once anim $18);
        /// screen-edge bursts into anim $14.</summary>
        private static void GasCloud(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0;
                s.XVelInt = (byte)(s.AnimNumber == 0x18 ? 6 : 4);
                // $830A is INC $04D0,X, not a store: the $CE39 bullet arrives with bit 7 set
                // and must keep it (gold_b_attack f30 reads $04D0 = $81).
                s.StateLow++;
            }
            if (s.AnimNumber == 0x14) return; // burst: static
            bool right = (s.Direction & 1) != 0;
            if (ctx.Player.ScrollState == 4) // $831D/$8342 read $2B, not camera row $FB
            {
                if (right && (s.X & 0xFF) >= 0xF0) { IntegrateXPos(s); return; }
                if (!right && (s.X & 0xFF) < 0x10) { IntegrateXNeg(s); return; }
            }
            int screenX = (s.X - ctx.Player.ScrollX) & 0xFF; // $832D unsigned compare
            int hit;
            if (right)
            {
                if (screenX >= 0xFC) { KillSlot(s); return; }  // $8337: >= $FC → kill
                hit = WalkRight(ctx, s, 0x0C, 1);
            }
            else
            {
                if (screenX < 8)
                {
                    if ((ctx.Player.X & 0xFF) >= 4) { KillSlot(s); return; } // $835C reads player $04F0
                    IntegrateXNeg(s); return;               // $8361 BCC $834F
                }
                hit = WalkLeft(ctx, s, 0x0F, 1);
            }
            // $836B consumes the move's $10; it performs no second probe.
            if (hit >= 3 && hit != 7)
            {
                if (s.AnimNumber != 0x18) SetAnim(s, 0x14);
                else KillSlot(s);
            }
        }

        /// <summary>$8385 behavior 2: lobbed gas. X 0.5 px/f, Y 3.00 up + gravity arc;
        /// floor → anim $14 burst, 2 behavior-1 clouds (dirs 2,1), SFX $24.</summary>
        private static void GasLob(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelInt = 0; s.YVelFrac = 0;
                ctx.Player.DrainActiveMeter(0xFE); // $8982 add -$02 (lob cost)
                ctx.Player.AddSavedMeter(0xFE);    // $890B
                s.StateLow++;
                s.XVelFrac = 0x80;
                s.YVelInt = 3; s.YVelFrac = 0;
            }
            if (s.AnimNumber == 0x14) return;
            if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
            bool landed = FallAndLand(ctx, s, 0x12, 1); // $83C2: A=$12, Y=$01
            if (landed)
            {
                SetAnim(s, 0x14);
                // $83DB is distinct from the arrow's $8634 splitter: anim $18,
                // behavior 1, and no writes to the child's old velocity/fraction bytes.
                for (int n = 1; n >= 0; n--)
                {
                    int y = FindFreeProjSlot(ctx); if (y < 0) break;
                    var t = ctx.Objects.Slots[y]; t.X = s.X; t.Y = s.Y;
                    t.BehaviorParam = 1; SpawnInit(ctx, y, 0x18); t.Behavior = 1;
                    t.Direction = n == 1 ? (byte)1 : (byte)2; // $841A
                }
                ctx.Sfx?.Invoke(0x24);
            }
        }

        /// <summary>$841C thunder bolt. State 0 drains and records the meter, then every
        /// frame: anim $14 pre-launch travel (frame 4 hands the stick anim $17 with speed
        /// 3.99), the state-2/$83 stuck chain ($851E), or the launch travel ($846D) whose
        /// side probe of >=3 (and !=7) pins the bolt to the wall ($0570=$84, state 2).</summary>
        private static void ThunderBolt(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                              // $841C
            {
                s.YVelInt = 0; s.XVelInt = 0; s.XVelFrac = 0;          // $8423-$8429
                s.YVelFrac = 1;                                        // $842E
                ctx.Player.DrainActiveMeter(0xFD);                     // $8433 JSR $8982
                ctx.Player.AddSavedMeter(0xFD);                        // $8438 JSR $890B
                s.StateLow++;                                          // $843B INC $04D0,X
                s.T480 = 0xFF;                                         // $843E
            }
            if (s.AnimNumber == 0x14)                                  // $8443
            {
                if (s.AnimFrame == 4)                                  // $844D
                {
                    SetAnim(s, 0x17);                                  // $8454
                    s.XVelFrac = 0x99; s.XVelInt = 3;                  // $8459-$8460 3.99
                }
                else
                {
                    ThunderPreLaunch(s, ctx);                          // $84F2
                    return;
                }
            }
            if ((s.StateLow & 0x02) != 0) { ThunderStuck(s, ctx); return; }  // $8466 → $851E
            ThunderTravel(s, ctx);                                     // $846D
        }

        /// <summary>$846D launch travel: the $2B==4 screen-edge integrator branches, the
        /// $FC screen-edge kill (right >= $F4; left < $10 kills regardless of the dead
        /// player-$2A check), then the walk whose probe result sticks the bolt to a wall.</summary>
        private static void ThunderTravel(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            bool right = (s.Direction & 1) != 0;                       // $846F-$8474
            if (right)
            {
                if (ctx.Player.ScrollState == 4 && (s.X & 0xFF) >= 0xF0)  // $8476-$8483 JMP, not JSR
                { IntegrateXPos(s); return; }                          // $F4FD returns to caller
                if ((byte)(s.X - ctx.Player.ScrollX) >= 0xF4) { KillSlot(s); return; }  // $8486-$8492
                WalkRight(ctx, s, 0x18, 2);                            // $8493 (Y=$02 from $846D)
            }
            else
            {
                if (ctx.Player.ScrollState == 4 && (s.X & 0xFF) < 0x10)   // $849B-$84A8 JMP
                { IntegrateXNeg(s); return; }                          // $F51B returns to caller
                if ((byte)(s.X - ctx.Player.ScrollX) < 0x10)           // $84AB-$84B4
                {
                    // $84BA BCC $84A8 tail-jumps to the left integrator; only the
                    // other branch reaches $84BC JMP $FA9A.
                    if ((ctx.Player.X & 0xFF) < 0x2A) { IntegrateXNeg(s); return; }
                    KillSlot(s);                                       // $FA9A
                    return;
                }
                WalkLeft(ctx, s, 0x1B, 2);                             // $84BF
            }
            // $84C4: the $66 zone gate skips the stick check while a door flagged it negative
            // (right: Xlo >= $F0 and left: Xlo < $10 stay untouched).
            if ((sbyte)ctx.Player.PendingMissionFlag < 0)
            {
                if (right) { if ((s.X & 0xFF) >= 0xF0) return; }
                else if ((s.X & 0xFF) < 0x10) return;                  // $84C8-$84DD
            }
            int probe = ctx.ProbeResult;                               // $84DF LDA $10
            if (probe < 3 || probe == 7) return;                       // $84E1-$84E7
            s.BehaviorParam = 0x84;                                    // $84E9
            s.StateLow++;                                              // $84EE → state 2
        }

        /// <summary>$84F2 pre-launch travel (anim $14, frame != 4): short walk with probe
        /// Y=1; a probe of 3 releases the bolt into the fall ($0570=0, anim $17, state $83).</summary>
        private static void ThunderPreLaunch(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0x0C, 1);    // $84F4-$84FD
            else WalkLeft(ctx, s, 0x0F, 1);                            // $8503
            if (ctx.ProbeResult != 3) return;                          // $8508-$850C
            SetAnim(s, 0x17);                                          // $850E
            s.BehaviorParam = 0;                                       // $8513
            s.StateLow = 0x83;                                         // $8518
        }

        /// <summary>$851E stuck chain. State 3 ($83) releases into the fall; state 2 counts
        /// $0480 from $FF to $78 (anim $29) and releases when the player stands close (X
        /// < $0C, Y < $0E, idle), when its own timer hits 0, or when the player waits below
        /// (X < $10, own Ylo < $10, player Ylo >= $EC). Two bolts free their partner: while
        /// slot 2 is active the pair within |dx| < $18 / |dy| < $08 hands slot 2 state $83.</summary>
        private static void ThunderStuck(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 3) { s.BehaviorParam = 0; ApplyYVelocityDecay(s, ctx.Player.GravityFrac); return; }  // $8527 → $85B3
            if (DistX(ctx, s) < 0x0C && DistY(ctx, s) < 0x0E && ctx.Player.State == 0)  // $852A-$853C
            {
                s.StateLow++;                                          // $853E state 2→3: release
                return;
            }
            // $8542 pair release: the OTHER bolt of the pair is slot 2 (this one is slot 3).
            if (System.Array.IndexOf(ctx.Objects.Slots, s) != 2)
            {
                var other = ctx.Objects.Slots[2];
                if (other.Active)
                {
                    var third = ctx.Objects.Slots[3];                    // $854B/$8569 use slot 3 even when X is 4
                    int dx = System.Math.Abs((int)third.X - other.X) & 0xFF; // $855A keeps only the low byte
                    if (dx < 0x18)                                    // $8561
                    {
                        int dy = (other.Y & 0xFF) - (third.Y & 0xFF);
                        if (System.Math.Abs(dy) < 0x08)                // $8573
                            other.StateLow = 0x83;                     // $8577
                    }
                }
            }
            if ((s.StateLow & 0x0F) == 3) { s.BehaviorParam = 0; ApplyYVelocityDecay(s, ctx.Player.GravityFrac); return; }  // $857C-$8583
            if (s.T480 == 0) { s.StateLow++; return; }                 // $8585-$858C state 2→3
            if (DistX(ctx, s) < 0x10 && (s.Y & 0xFF) < 0x10 && (ctx.Player.Y & 0xFF) >= 0xEC)  // $858E-$85A1
            {
                s.StateLow++;                                          // $858A state 2→3: release
                return;
            }
            s.T480--;                                                  // $85A3
            if (s.T480 == 0x78) SetAnim(s, 0x29);                      // $85A6-$85AF
        }

        /// <summary>$85BC behavior 4: arrow/bomb. No motion; anim frame 4 + timer 2 →
        /// spawn 2 behavior-7 clouds then die.</summary>
        private static void ArrowBomb(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                int free = 0;
                for (int i = 4; i >= 2; i--) if (!ctx.Objects.Slots[i].Active) free++;
                if (free != 2) return;
                ctx.Player.DrainActiveMeter(0xFE);
                ctx.Player.AddSavedMeter(0xFE);
                s.StateLow++;
            }
            if (s.AnimFrame == 4 && s.AnimTimer == 2)
            {
                SpawnSplitClouds(ctx, s); // $869C table (dirs 6/A vs 5/9 by dir bit1)
                KillSlot(s);
            }
        }

        /// <summary>$85FF behavior 7: split cloud 8-dir mover (dirs 1/2/5/6/9/A).</summary>
        private static void LobSplitter(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.Direction)
            {
                case 0x09: IntegrateXPos(s); WalkFaceR(s); IntegrateYWrappedSubtract(s); break;   // + F55E
                case 0x05: IntegrateXPos(s); WalkFaceR(s); IntegrateYRideSlot(s); break;   // + F539
                case 0x0A: IntegrateXNeg(s); WalkFaceL(s); IntegrateYWrappedSubtract(s); break;
                default:   IntegrateXNeg(s); WalkFaceL(s); IntegrateYRideSlot(s); break;   // $860E falls through
            }
        }

        internal static void WalkFaceR(ObjectSystem.Slot s) => s.Flags |= 0x40;
        internal static void WalkFaceL(ObjectSystem.Slot s) => s.Flags = (byte)(s.Flags & ~0x40);
        internal static void IntegrateYWrappedSubtract(ObjectSystem.Slot s)
        {
            int fraction = s.YFrac - s.YVelFrac;
            s.YFrac = (byte)fraction;
            int low = (s.Y & 0xFF) - (byte)s.YVelInt - (fraction < 0 ? 1 : 0);
            int page = s.Y >> 8;
            if (low < 0) { low -= 0x10; page--; }
            s.Y = (ushort)((page << 8) | (low & 0xFF));
        }

        // ==================================================================
        // Death / debris / pickups
        // ==================================================================

        /// <summary>$86A2 behavior 5: death pop. Rise 3.27 px/f, debris once, anim retask,
        /// falls off screen. Shared tail $87FE (X by dir + $F5C9).</summary>
        private static void DeathPop(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow = 1;
                if (s.AnimNumber != 0x96 && s.AnimNumber != 0x61 && s.AnimNumber != 0x45 &&
                    s.AnimNumber != 0x46 && s.AnimNumber != 0x56)
                    SpawnDeathDebris(ctx, s);
            }
            s.AnimFrame = 0; s.AnimTimer = 0; // $F869
            switch (s.AnimNumber) // $86C9 retask table
            {
                case 0xA0: SetAnim(s, 0xA2); break;
                case 0x7E: case 0x7F: SetAnim(s, 0x44); break;
                case 0x69: case 0x6B: case 0x6A: case 0x72: SetAnim(s, 0xBA); break;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                if (s.AnimNumber == 0x5F) { s.Direction ^= 3; s.StateLow++; } // $8702-$870E
            }
            BounceTail(s, ctx); // $87FE
        }

        /// <summary>$87E2 behavior 6: bounce-away (spiky armor retask): rise 1.43 px/f
        /// + horizontal 1 px/f.</summary>
        private static void BounceAway(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0;
                s.YVelFrac = 0x6E; s.YVelInt = 1;
                s.XVelInt = 1;
                s.StateLow = 1;
            }
            BounceTail(s, ctx);
        }

        /// <summary>$87FE shared tail: X by dir bit0 (own velocity), $F5C9 integrate.</summary>
        private static void BounceTail(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.Direction & 1) != 0) IntegrateXNeg(s); else IntegrateXPos(s); // $8803-$880B
            ApplyYVelocityDecay(s, ctx.Player.GravityFrac);              // $880E JSR $F5C9
        }

        /// <summary>$8837 behavior 8: lingering gas / bonus pickup. Touch → clear the slot
        /// and run the (anim−$22) grant table.</summary>
        private static void LingeringGasOrBonus(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (!TouchTest(ctx, s)) return; // $883A BCS $8856: not touching → linger
            MarkPlacement(ctx, s);          // $883C JSR $FC29
            LingerGrant(s, ctx);
        }

        /// <summary>$883F (also behavior $31's dispatch entry): $FA9A clear plus the
        /// 7-entry (anim−$22) grant table at $8857/$885E. Anim ≥ $29 is out of range.</summary>
        private static void LingerGrant(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            KillSlot(s);
            switch (s.AnimNumber)
            {
                case 0x22: case 0x23: RepairHealth(ctx, s); break;                            // $89D6
                case 0x24: case 0x25: BonusPoints(ctx, s, s.AnimNumber == 0x24 ? 10 : 1); break; // $88D9
                case 0x26: WeaponPickup(ctx, s, 2, 0x7B); break;                                 // $8865
                case 0x27: WeaponPickup(ctx, s, 1, 0x7A); break;                                 // $8889
                case 0x28: WeaponPickup(ctx, s, 3, 0x7C); break;                                 // $88AD
            }
        }

        private static void RepairHealth(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            ctx.Sfx?.Invoke(0x17);
            if (s.AnimNumber == 0x22) ctx.Player.HitLadder = 0;
            else if (ctx.Player.HitLadder > 0 && ctx.Player.HitLadder < 4) ctx.Player.HitLadder--;
        }

        private static void BonusPoints(EnemyDispatcher ctx, ObjectSystem.Slot s, int units)
        {
            ctx.Sfx?.Invoke(0x17);
            if (ctx.Player.ActiveGasEnergyLo != 0)
                ctx.Player.AddActiveGasUnits(s.AnimNumber == 0x24 ? 10 : 1);
            if (ctx.Player.GasEnergyLo == 0) { ctx.Player.GasEnergyHi = 0x70; ctx.Player.GasEnergyLo = 0x70; }
            ctx.Player.AddSavedMeter((byte)(units == 10 ? 0x0A : 0x01));
        }

        /// <summary>$8865/$8889/$88AD weapon grant: icon + $54 + saved meter, then the
        /// $05C0 active-meter gate promotes $53 and copies the saved meter ($88CE).</summary>
        private static void WeaponPickup(EnemyDispatcher ctx, ObjectSystem.Slot s, int weapon, byte icon)
        {
            ctx.Sfx?.Invoke(0x18);
            ctx.Player.PendingWeaponIcon = icon;
            ctx.Player.WeaponSelected = (byte)weapon;
            ctx.Player.AddSavedMeter(0x0A);
            if (ctx.Player.ActiveGasEnergyLo == 0) return; // $887B/$889F/$88C3: LDA $05C0 / BEQ
            ctx.Player.WeaponActive = (byte)weapon;
            ctx.Player.CommitSavedGasMeter();
        }

        /// <summary>$8A1A behavior 9: weapon pickup — touch → mark + kill + grant.</summary>
        private static void Pickup(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (!TouchTest(ctx, s)) return; // $8A1D BCS: not touching → idle
            MarkPlacement(ctx, s);
            PickupGrant(s, ctx);
        }

        /// <summary>$8A22 pickup grant body: kill + (anim-$1C) jump table.</summary>
        private static void PickupGrant(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            KillSlot(s);
            switch (s.AnimNumber)
            {
                case 0x1C: // $8A3F weapon 1 icon + energy digit +1
                    ctx.Sfx?.Invoke(0x17);
                    SpawnPickupFlyer(ctx, s);
                    ctx.Player.AddEnergyDigit(1);
                    break;
                case 0x1D: // $8A4D weapon 2 icon + energy digit +5
                    ctx.Sfx?.Invoke(0x17);
                    SpawnPickupFlyer(ctx, s);
                    ctx.Player.AddEnergyDigit(5);
                    break;
                case 0x1E: // $8AF4 bonus +1 HUD energy column
                    ctx.Sfx?.Invoke(0x19);
                    SpawnPickupFlyer(ctx, s);
                    ctx.Player.AddHudEnergy(1);
                    break;
                default: // $8A8A cascade entry (flying icons $1F-$21 land here)
                    ctx.Player.AddEnergyDigit(1);
                    break;
            }
        }

        /// <summary>$8B80 behavior 0A: death debris. Arc (F2D7 $28,2), land → blink
        /// $FF→0 frames, then anim >= $22 → lingering gas, else pickup grant.</summary>
        private static void Debris(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.T480 = 0xFF;
                s.StateLow = 1;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                bool landed = FallAndLand(ctx, s, 0x28, 2);
                if (landed) s.StateLow++;                           // $8B9B INC $04D0,X ($81 -> $82)
                return;
            }
            if (s.T480 == 0) { KillSlot(s); return; }
            s.T480--;
            if (s.T480 < 0x3C)
            {
                if ((s.T480 & 1) != 0) s.Flags = (byte)(s.Flags & ~0x08);
                else s.Flags |= 0x08;
            }
            if (s.AnimNumber >= 0x22) LingeringGasOrBonus(s, ctx);
            else Pickup(s, ctx);
        }

        /// <summary>$8BDA behavior 0B: 8-direction mover (dir bits: 1 +x, 2 -x, 4 +Y, 8 -Y).</summary>
        private static void EightDirMover(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.Direction)
            {
                case 0x01: WalkFaceR(s); IntegrateXPos(s); break;                       // $8BFE
                case 0x02: WalkFaceL(s); IntegrateXNeg(s); break;                       // $8C04
                case 0x08: IntegrateYWrappedSubtract(s); break;                         // $8C0A (F55E)
                case 0x04: IntegrateYRideSlot(s); break;                                // $8C0D (F539)
                case 0x09: WalkFaceR(s); IntegrateXPos(s); IntegrateYWrappedSubtract(s); break; // $8C10
                case 0x05: WalkFaceR(s); IntegrateXPos(s); IntegrateYRideSlot(s); break; // $8C19
                case 0x0A: WalkFaceL(s); IntegrateXNeg(s); IntegrateYWrappedSubtract(s); break; // $8C22
                case 0x06: WalkFaceL(s); IntegrateXNeg(s); IntegrateYRideSlot(s); break; // $8C2B
            }
        }

        // ==================================================================
        // Walkers / ground enemies
        // ==================================================================

        /// <summary>$8C34 behaviors 0C/0D: thug walker. Walk 1 px/f on the $16/$32/$3C
        /// timer cadence, aggro within $32 px → chase + throw gas ($8D61) on the RNG
        /// delay; anim $43 wind-up; turn + hop on solid probe.</summary>
        private static void ThugWalker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.T480 = 0x16;
                s.T490 = WalkerDelay[RngE5PlusE4(false) & 0x07]; // $8D2A
                s.StateLow = 1;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                // $8C58: the walk (move + $8C67 probes) only runs while T480 counts DOWN
                // in anim $41; the wind-up anim $43 freezes horizontally ($8CA2 goes
                // straight to the $8C7D distance gate).
                if (s.T480 != 0 && s.AnimNumber != 0x43)
                {
                    s.T480--;
                    MoveThug(s, ctx);
                    ThugDistanceGate(s, ctx);
                    return;
                }
                if (s.T480 == 0 && s.AnimNumber != 0x43)
                {
                    SetAnim(s, 0x43);                       // $8C97
                    s.T480 = 0x3C;                          // $8C9C
                    return;
                }
                ThugAttack(s, ctx);                         // $8CA2
                return;
            }
            // fall/chase state ($8CBD): $F2D7 integrates gravity and probes the floor.
            bool landed = FallAndLand(ctx, s, 6, 2); // $F2D7($06, $02)
            if (landed)
            {
                if (s.AnimNumber != 0x41) SetAnim(s, 0x41);
            }
            else SetAnim(s, 0x42); // $8CD6 airborne pose
            // $8CDB: the walk runs in both the landed and air frames, and $8CF4 reads
            // $10 LEFT BY THAT MOVE (the wall probe), not the floor probe result.
            byte code = MoveThug(s, ctx);
            if (landed && code >= 3)
            {
                s.Direction ^= 3;
                int i = RngE5PlusE4(true) & 0x03; // $8CF6 CMP #3 passed before $8D3F
                s.YVelFrac = WalkerHopYF[i];
                s.YVelInt = (sbyte)WalkerHopYI[i];
            }
            // $8D05: behavior $0C exits before the gas block — only $0D spits.
            if (s.Behavior != 0x0C && s.AnimNumber == 0x41)
            {
                if (s.T490 == 0)
                {
                    s.T490 = WalkerDelay[RngE5PlusE4(true) & 0x07]; // $8D0F CMP #$41
                    ctx.Sfx?.Invoke(0x23);            // $8D1E LDA #$23 / JSR $F850
                    SpawnWalkerGas(ctx, s);
                }
                s.T490--;                             // $8D26 only runs in the standing pose
            }
        }

        /// <summary>$8C7D: while the player is further than $32 px (LOW BYTE ONLY —
        /// $F928 returns the 8-bit magnitude, so 0x130 reads as 0x30 and aggroes),
        /// stay in the walk state; otherwise face the player and enter the fall state.</summary>
        private static void ThugDistanceGate(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $8C7D: health==0 skips the distance gate, so the INC always runs.
            if (s.Health != 0 && DistX(ctx, s) >= 0x32) return;   // $8C85 CMP #$32 / BCS $8C8F
            FacePlayerApply(ctx, s);                              // $8C89 JSR $F81D
            s.StateLow++;                                         // $8C8C INC $04D0,X
        }

        private static byte MoveThug(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.Direction & 1) != 0) return WalkRight(ctx, s, 0, 2);
            return WalkLeft(ctx, s, 3, 2);
        }

        /// <summary>$8CA2 wind-up window: timer counts down without moving; if it is
        /// still running the $8C7D distance gate decides whether to start falling;
        /// expiry → anim $41, timer $32, turn.</summary>
        private static void ThugAttack(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            s.T480--;
            if (s.T480 != 0) { ThugDistanceGate(s, ctx); return; }
            SetAnim(s, 0x41);
            s.T480 = 0x32;
            s.Direction ^= 3;
        }

        /// <summary>$8DAF behavior 0E: bayonet walker. Aggro at |dy| < 8 → lunge anim $46
        /// param $49; otherwise paces through the $8E55 velocity phase table (sine bob).</summary>
        private static void BayonetWalker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                if (DistY(ctx, s) < 8)
                {
                    SetAnim(s, 0x46);
                    s.BehaviorParam = 0x49;
                    FacePlayerApply(ctx, s);
                    s.StateLow++;
                    return;
                }
                return;
            }
            StepHoverArc(s, (byte)(ctx.Player.AreaId == 5 ? 0x0C : 0x06)); // $8E1C
        }

        // The $8DCE lunge and $AC46 hover use the same fourteen vectors and
        // add only to Y-low. Crossing a byte boundary keeps the same room row.
        private static void StepHoverArc(ObjectSystem.Slot s, byte cadence)
        {
            if (s.T480 == 0)
            {
                int i = BayonetPhases[s.T490] * 2; // bank6 $8E95
                s.YVelFrac = HeavyVelFrac[i]; s.YVelInt = (sbyte)HeavyVelFrac[i + 1];
                int vx = (short)(HeavyVelInt[i] | (HeavyVelInt[i + 1] << 8));
                if (vx < 0) vx = -vx;
                s.XVelFrac = (byte)vx; s.XVelInt = (byte)(vx >> 8);
                s.T490++; if (s.T490 == 14) s.T490 = 0;
                s.T480 = cadence;
            }
            s.T480--;
            int yf = s.YFrac + s.YVelFrac;                           // $8E30-$8E40, LOW byte only
            s.YFrac = (byte)yf;
            s.Y = (ushort)((s.Y & 0xFF00) | (byte)((byte)s.Y + (byte)s.YVelInt + (yf >> 8)));
            if ((s.Direction & 2) == 0) IntegrateXPos(s); else IntegrateXNeg(s);
        }

        private static readonly byte[] BayonetPhases = { 9,10,11,12,13,14,15,1,2,3,4,5,6,7 }; // $8E95

        private static void BayonetPace(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $8E43 tail: vertical bob + X move by dir bit1 (mirror of the lunge tail)
            IntegrateYAdd(s);
            if ((s.Direction & 2) == 0) IntegrateXPos(s); else IntegrateXNeg(s);
        }

        /// <summary>$8EA3 behavior 0F: heavy gas-immune walker. Pace 4 px/f, anim $5C/$5D
        /// cadence; aggro within $48 px → charge anim $5E → jump arc ($5B). HP $80
        /// (gas-immune; the post-processing $81C0 path handles conversions).</summary>
        private static void HeavyImmuneWalker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 4;
                s.T480 = 0x3C;
                s.StateLow = 1;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                if (s.T480 == 0)
                {
                    if (s.AnimNumber == 0x5C) { HeavyTurn(s, ctx); return; }      // $8EC6-$8ECC → $8EE7
                    if (s.AnimNumber == 0x5D) { HeavyStride(s, ctx); return; }    // $8ECD-$8ED0 → $8EFB
                    SetAnim(s, 0x5C);                                             // $8ED1-$8ED6
                    s.Health = 2;                                                 // $8ED8 STA $05A0,X
                    return;
                }
                s.T480--;                                    // $8EDC DEC $0480,X
                // $8EDF-$8EE4: JSR $F928 / CMP #$48 / BCC $8ED1. The test CLOSES the
                // pace anim when the player comes within $48 px; it is not a walk
                // command. The port ran HeavyStride when the distance was >= $48, which
                // both inverted the sense and moved the enemy, so m1_longroute slot 0E
                // walked from X=$02F8 to $02EC by f568 while the ROM froze it at $02F8,
                // and the ported player then died on f611 to an enemy the ROM keeps away.
                if (DistX(ctx, s) < 0x48)
                {
                    SetAnim(s, 0x5C);
                    s.Health = 2;
                }
                return;                                      // $8EE6 / $8EDB RTS
            }
            // charge state ($8F3F)
            if (s.AnimNumber == 0x5B) { HeavyChargeWalk(s, ctx); return; }   // $8F44 → $8F91
            if (s.AnimNumber == 0x5C) { HeavyChargeTurn(s, ctx); return; }   // $8F48 → $8FD4
            if (s.AnimNumber != 0x5D) { HeavyChargeJump(s, ctx); return; }   // $8F54
            HeavyChargeWind(s, ctx);                                          // $8F4E → $8FED
        }

        private static void HeavyStride(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HeavyWobble(s);                                        // $8EFB-$8F22
            if (s.AnimFrame == 3 && s.AnimTimer == 0x10)           // $8F25-$8F31
            {
                s.StateLow++;                                     // $8F33 INC $04D0,X ($81 -> $82)
                SetAnim(s, 0x5E);                                  // $8F36-$8F38
                HeavySpawnPuff(ctx, s);                            // $8F3B JSR $9028
            }
        }

        /// <summary>$8EFB-$8F22 / $8FED-$9014: the heavy's pace wobble. It is a 4-frame
        /// cycle on $0490 that nets ZERO displacement and touches only the X LOW byte
        /// ($04F0), so a nudge at $02 never borrows out of $0500. The port kept $0490 at
        /// 0 after the nudge instead of INCing it, which turned the once-per-cycle
        /// -2 px into a continuous 2 px/frame walk.</summary>
        private static void HeavyWobble(ObjectSystem.Slot s)
        {
            if (s.T490 == 0)
            {
                NudgeXLo(s, -2);                 // $8F00-$8F08
                s.T490 = 1;                      // $8F22, via either the BNE or the $8F0B fallthrough
            }
            else if (s.T490 == 4)
            {
                s.T490 = 0;                      // $8F12-$8F14
                NudgeXLo(s, 2);                  // $8F17-$8F1D
                if ((s.X & 0xFF) == 0) s.T490 = 1;   // $8F20 BNE $8F25 → else falls into the INC
            }
            else s.T490++;                       // $8F22
        }

        private static void NudgeXLo(ObjectSystem.Slot s, int delta) =>
            s.X = (ushort)((s.X & 0xFF00) | ((s.X + delta) & 0xFF));

        /// <summary>$8EE7: the turn anim only hands over to the stride at frame 1/$10.</summary>
        private static void HeavyTurn(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.AnimFrame == 1 && s.AnimTimer == 0x10) { SetAnim(s, 0x5D); s.T490 = 0; }
        }

        /// <summary>$8FD4: same hand-over as $8EE7 but the miss path burns $0490
        /// ($8FDB-$8FE0 → $8FD0 DEC $0490,X), which the non-charge branch does not do.</summary>
        private static void HeavyChargeTurn(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.AnimFrame == 1 && s.AnimTimer == 0x10)
            {
                SetAnim(s, 0x5D);   // $8FE2-$8FE4
                s.T490 = 0;         // $8FE7-$8FE9
            }
            else s.T490--;          // $8FD0
        }

        private static void HeavyChargeWind(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HeavyWobble(s);                                       // $8FED-$9014
            if (s.AnimFrame == 3 && s.AnimTimer == 0x10)          // $9017-$9023
            {
                SetAnim(s, 0x5E);                                 // $8F36 via $9025
                HeavySpawnPuff(ctx, s);                           // $8F3B JSR $9028
            }
        }

        private static void HeavyChargeWalk(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $8F91: $0490 is a one-shot hop counter. The enemy moves only while it is
            // nonzero, then DECs it and RTSes; at 0 the handler FREEZES (the $8FAB path
            // just RTSes unless the animation reaches frame $0A / timer $04).
            if (s.T490 != 0)
            {
                if ((s.Direction & 1) != 0) IntegrateXNeg(s); else IntegrateXPos(s);
                if (s.T490 != 0) { s.T490--; return; }            // $8FA6-$8FD0
            }
            if (s.AnimFrame == 0x0A && s.AnimTimer == 4)          // $8FAB-$8FB7
            {
                s.Direction ^= 3;                                 // $8FBC-$8FBE EOR #$03
                s.Health = s.T4A0;                                // $8FC1-$8FC4
                SetAnim(s, 0x5C);                                 // $8FC7-$8FC9
                ApplyFacing(s);                            // $8FCC JSR $F808
            }
        }

        private static void HeavyChargeJump(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $8F54: charge jump arc (F2D7 $28,1) + chase move
            bool landed = FallAndLand(ctx, s, 0x28, 1);
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0, 1); else WalkLeft(ctx, s, 3, 1);
            if (landed && ctx.ProbeResult >= 3)                     // $8F73-$8F79: AFTER the side probe
            {
                s.T4A0 = s.Health;
                s.Health = 0x80; // gas-immune while airborne
                SetAnim(s, 0x5B);
                s.T490 = 1;
            }
        }

        private static void HeavySpawnPuff(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X; t.Y = (ushort)(s.Y + 2);
            t.BehaviorParam = 0;
            t.XVelFrac = 0;
            SpawnInit(ctx, y, 0x14);
            t.XVelInt = 1;
            t.Behavior = 0x0B;
            t.Direction = (byte)(s.Direction ^ 3);
        }

        /// <summary>$906A behavior 10: rail handle. $90CD maps init / wait / move
        /// to $907D / $9331 / $909D; $9379 owns the player's grab and release.</summary>
        private static void ClimberFrog(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0:
                    s.T490 = 0; s.XVelFrac = 0; s.XVelInt = 1;
                    s.T480 = 1; s.T4A0 = 6; s.Direction = 1;
                    s.StateLow = 1;
                    break;
                case 1: // $9331: wait until the player grabs the handle
                    s.AnimFrame = 0; s.AnimTimer = 0;
                    SwimmerChase(s, ctx);
                    if (s.T490 != 0) s.StateLow++;
                    break;
                case 2: // $909D: move along the rail, then carry the player
                    PipeHopTail(s, ctx);
                    if (s.Direction == 2) WalkLeft(ctx, s, 0x2E, 1);
                    else WalkRight(ctx, s, 0x2C, 1);
                    if (ctx.ProbeResult != 0) ClimberTurn(s, ctx);
                    SwimmerChase(s, ctx);
                    break;
            }
        }

        private static void ClimberTurn(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            s.Direction ^= 3;
            ApplyFacing(s);
        }

        /// <summary>$90D3 behaviors 11/16: the carried/grabbed enemy controller.
        /// Every gate below is transcribed from raw PRG bank 6 ($180D3-$18200), verified
        /// byte-for-byte against `extracted/raw/prg.bin`; the port splits $04D0 into
        /// `Active` (bit 7) + `StateLow`, so the ROM's `INC $04D0,X` is a StateLow
        /// increment and `STA $04D0,#$80` is Active + StateLow 0.</summary>
        private static void Carrier(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0) // $90D3-$90ED init
            {
                s.YVelInt = 0; s.YVelFrac = 0x80;
                s.T490 = 0x10;
                s.StateLow = (byte)(s.StateLow + 1);   // $90E7 INC $04D0,X ($80 -> $81)
                s.T4B0 = (byte)(s.Y & 0xFF);           // $90EA latch Y low
            }
            // $90F0 — falls through in the same frame as the init.
            if (ctx.Player.State == 7) return;                                // $90F3
            if (ctx.Player.State == 0x0B) { CarrierRiseOrRelease(ctx, s); return; }  // $90F9 JMP $917C
            if (s.T480 != 0) { CarrierDrag(ctx, s); return; }                 // $9101 BNE $9145
            // $9104 trigger gate.
            if (DistX(ctx, s) >= 0x0C) return;                                // $9108 BCS
            if (!PlayerAtOrBelowSlot(ctx, s)) return;                         // $910E BCC ($F919 carry)
            int dy = DistY(ctx, s);
            if (dy >= 0x14) return;                                           // $9112
            if (dy < 0x0C) return;                                            // $9116
            if (ctx.Player.YVelInt < 0) { CarrierRisingGate(ctx, s); return; } // $9118 BMI $9130
            CarrierGrab(ctx, s);                                              // $911D
        }

        /// <summary>$911D: the shared grab body — queues SFX $12, sets the carried state.</summary>
        private static void CarrierGrab(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (ctx.Player.State == 4) return;                                // $9121
            ctx.Sfx?.Invoke(0x12);
            ctx.Player.State = 4;
            s.T480++;                                                         // $912C INC $0480,X
        }

        /// <summary>$9130: gate used while the player rises — wider Y band, tight X band.</summary>
        private static void CarrierRisingGate(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (!PlayerAtOrBelowSlot(ctx, s)) return;                         // $9133 BCC
            int dy = DistY(ctx, s);
            if (dy < 0x0F) return;                                            // $9137
            if (dy >= 0x14) return;                                           // $913B
            if (DistX(ctx, s) >= 0x08) return;                                // $9141 BCS
            CarrierGrab(ctx, s);                                              // $9143 → $911D
        }

        /// <summary>$9145: while $0480,X is set the slot drags the player up half a pixel
        /// per frame and watches the player state for release.</summary>
        private static void CarrierDrag(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if ((s.StateLow & 0x02) == 0)                                     // $9145 AND #$02
            {
                if (s.T490 == 0) { CarrierStatusAdvance(ctx, s); return; }    // $914C BEQ $9192
                IntegrateYRideSlot(s);                                        // $9151 JSR $F539 (indexed: the SLOT, not the player)
                int frac = ctx.Player.YFrac + 0x80;                           // $9154-$9162 player += 0.5 px
                ctx.Player.YFrac = (byte)frac;
                ctx.Player.Y = (ushort)((ctx.Player.Y & 0xFF00) |
                    (byte)(((ctx.Player.Y & 0xFF) + (frac >> 8)) & 0xFF));
                s.T490--;                                                     // $9165 DEC $0490,X
            }
            byte st = ctx.Player.State;
            if (st == 0 || st == 1 || st == 2) { CarrierRelease(ctx, s); return; }  // $916A/$9172/$9176
            if (st == 4 || st == 6) return;                                   // $916E/$917A
            CarrierRiseOrRelease(ctx, s);                                     // $917C
        }

        /// <summary>$917C: rising keeps the grab window open; otherwise drop back.</summary>
        private static void CarrierRiseOrRelease(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (ctx.Player.YVelInt < 0) { CarrierRisingGate(ctx, s); return; } // $917F BMI $9130
            CarrierRelease(ctx, s);                                            // $9181
        }

        /// <summary>$9192: the drag counter expired — advance the status and, once the
        /// $04A0 kind latch says so, release a behavior-$12 child at slot X + $18.</summary>
        private static void CarrierStatusAdvance(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.StateLow = (byte)(s.StateLow + 1);                              // $9192 INC $04D0,X
            bool eleven = s.Behavior == 0x11;
            byte kind = eleven ? (byte)0x80 : (byte)0x81;                     // $9205 / $9237
            s.T4A0 = CountCarrierKind(ctx, kind) == 1 ? (byte)0xFF : (byte)0x00;
            if (s.T4A0 != 0) return;                                          // $91AA/$91A2 BNE $9191
            int y = FindFreeSlot(ctx);                                        // $91AF JSR $FA4C
            if (y < 0) return;                                                // $91B1 BCS
            var t = ctx.Objects.Slots[y];
            t.X = (ushort)((s.X + 0x18) & 0xFFFF);                            // $91B6-$91C8
            t.Y = (ushort)((s.Y & 0xFF00) | 0x01);                            // $91CD/$91D3
            SpawnInit(ctx, y, 0x5A);                                          // $91D8 JSR $FA84 #$5A
            t.Behavior = 0x12;                                                // $91DD
            t.BehaviorParam = 0x47;                                           // $91E2 $0570,Y
            t.PlacementIndex = kind;                                          // $91F2 $0590,Y
            t.YVelFrac = kind;                                                // $91F5 $0550,Y
            t.Health = kind;                                                  // $91F8 $05A0,Y
            t.YVelInt = 7;                                                    // $91FD $0560,Y
        }

        /// <summary>$9201/$9233: count active slots 15..5 whose $0590 equals the carrier kind
        /// (the loop exits when Y reaches 4, so slot 4 is never tested).</summary>
        private static int CountCarrierKind(EnemyDispatcher ctx, byte kind)
        {
            int count = 0;
            for (int y = 0x0F; y >= 0x05; y--)
            {
                var slot = ctx.Objects.Slots[y];
                if (slot.Active && slot.PlacementIndex == kind) count++;
            }
            return count;
        }

        /// <summary>$F919 carry out: player $0510 >= slot $0510 (unsigned byte compare).</summary>
        private static bool PlayerAtOrBelowSlot(EnemyDispatcher ctx, ObjectSystem.Slot s) =>
            (ctx.Player.Y & 0xFF) >= (s.Y & 0xFF);

        private static void CarrierRelease(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.Y = (ushort)((s.Y & 0xFF00) | s.T4B0); // $9181 restore latched Y
            s.StateLow = 0x80; s.T480 = 0;
        }

        /// <summary>$9265 behavior 12: the object a carrier releases. It falls through
        /// $F2AF's own $F539 integration until the floor probe answers solid, then bursts
        /// (anim $2A/$33, $0570 $87/$8E, SFX $26) and spawns 2 behavior-0B droplets.</summary>
        private static void PipePopper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) != 0) return;                            // $926A BNE $92E3 (RTS)
            // $926C LDA #$40 / LDY #$01 / JSR $F2AF. The helper integrates BEFORE probing
            // ($F2B3 JSR $F539), so the fall is part of the call, not a separate step —
            // gold_m1_longroute slot 0E moves 0390→0397→039F at $07.$80 and $EDD2 writes
            // $051E = $B0 over $F54C's $B5 at f335 (Art/Temp/watch0e/writes.csv).
            IntegrateYRideSlot(s);                                           // $F2B3 JSR $F539
            byte hit = Probe(ctx, s, 0x40, 1);                               // $F2B6 JSR $EB52
            if (hit >= 3) SnapToFloor(ctx, s);                               // $F2BD/$F2BF JSR $EDD2
            if (hit < 3) return;                                             // $9277 BCC $92E3
            if (s.AnimNumber == 0x33) { s.BehaviorParam = 0x8E; }
            else { SetAnim(s, 0x2A); s.BehaviorParam = 0x87; }
            ctx.Sfx?.Invoke(0x26);                                           // $9290 JSR $F850 #$26
            s.StateLow++;                                                    // $9293 INC $04D0,X
            int n = 1;
            while (n >= 0)
            {
                int y = FindFreeSlot(ctx);
                if (y < 0) return;
                var t = ctx.Objects.Slots[y];
                t.X = s.X; t.Y = (ushort)(s.Y + 0x10);
                t.BehaviorParam = 0; t.XVelFrac = 0;
                SpawnInit(ctx, y, 0x14);
                t.XVelInt = 1;
                t.Behavior = 0x0B;
                t.Direction = PipePopperDirs[n];
                n--;
            }
        }

        private static readonly byte[] PipePopperDirs = { 0x01, 0x02 }; // $92E4

        private static void PipeHopTail(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T4A0 == 0) { ctx.Sfx?.Invoke(0x27); s.T4A0 = 6; }
            s.T4A0--;
        }

        /// <summary>$92E6 behaviors 13/14/19/1C: swimmer family (state table $9418:
        /// 0 init, 1 $F869+aggro ($9331), 2 rise ($9341), 3 rise-move ($9372),
        /// 4 grabbed ($9892)). Walk length per behavior from $9420.</summary>
        private static void Swimmer(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $92F9
                    s.T490 = 0; s.T4B0 = 0; s.XVelFrac = 0; s.XVelInt = 1;
                    s.T480 = 1; s.T4A0 = 6;
                    s.T4B0 = s.Behavior == 0x13 ? SwimmerWalkLen[0]
                           : s.Behavior == 0x14 ? SwimmerWalkLen[1]
                           : s.Behavior == 0x19 ? SwimmerWalkLen[2]
                           : SwimmerWalkLen[3];
                    s.StateLow = 1;
                    break;
                case 1: // $9331
                    s.AnimFrame = 0; s.AnimTimer = 0; // $F869
                    SwimmerChase(s, ctx);
                    if (s.T490 != 0) s.StateLow++;
                    break;
                case 2: // $9341
                    PipeHopTail(s, ctx);
                    SwimmerChase(s, ctx);
                    IntegrateXPos(s);
                    s.T4B0--;
                    if (s.T4B0 == 0)
                    {
                        if (s.T490 != 0 && ctx.Player.YVelInt == -1)
                        {
                            ctx.Player.CutVelocity(); ctx.Player.State = 1;
                            s.T490 = 0; s.YVelFrac = 0; s.YVelInt = 0;
                        }
                        s.StateLow++;
                    }
                    break;
                case 3: // $9372 rise + chase
                    ApplyYVelocityDecay(s, ctx.Player.GravityFrac);
                    IntegrateXPos(s);
                    break;
            }
        }

        private static void SwimmerChase(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $9379: lunge at the player, carry into state 4 via the $50=4 path
            s.T480--;
            if (s.T480 != 0) return;
            if (s.T490 == 0)
            {
                if ((s.X >> 8) != (ctx.Player.X >> 8)) { s.T480 = 1; return; }
            }
            if (s.T490 != 0)
            {
                if (ctx.Player.YVelInt >= 0) { s.T480 = 1; return; }
                s.T490 = 0;
                if (ctx.Player.PressedThisFrame == 4)
                { s.T480 = 0x1E; ctx.Player.State = 1; return; }
            }
            if (ctx.Player.State == 7) { s.T480 = 1; return; }
            if (DistX(ctx, s) >= 8) { s.T480 = 1; return; }
            int py = ctx.Player.Y;
            ctx.Player.Y = (ushort)((py & 0xFF00) | (byte)(py - 0x12));
            if (DistY(ctx, s) < 5)
            {
                ctx.Player.State = 4;
                ctx.Player.YVelInt = -1;
                s.T490 = 1;
                ctx.Player.X = s.X;
                ctx.Player.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 0x16));
                s.T480 = 1;
            }
            else { ctx.Player.Y = (ushort)py; s.T480 = 1; } // $93F0 rearms every failed probe
        }

        private static void GrabbedShared(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $9892 (behavior 46 grab): pace the grabbed player between states
            if (ctx.Player.State == 0x0B) { s.StateLow = 0x80; return; }
            GrabbedWatch(ctx, s);
        }

        private static void GrabbedWatch(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (ctx.Player.State == 4)
            {
                ctx.Player.State = 1;
                ctx.Sfx?.Invoke(0x2C);
                s.T480 = 0xFF;
            }
        }

        /// <summary>Bank 6 $A41E: the flinger's child descends, then lifts the hanging player
        /// until it returns to the release height for its type.</summary>
        private static void Riser(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $A431
                    // The indirect dispatch at $A429–$A42E leaves the high byte of $A431 in A.
                    s.T480 = s.T4B0 = s.YVelFrac = 0xA4;
                    s.YVelInt = 1; s.T4A0 = 1; s.T490 = 8;
                    s.StateLow++;
                    break;
                case 1: // $A44D
                    IntegrateYRideSlot(s);
                    RiserWobble(s, ctx);
                    int limit = s.Behavior == 0x38 ? 0x88 : 0x68;
                    if ((byte)s.Y >= limit) { s.StateLow++; s.YVelFrac = 0x80; s.YVelInt = 0; }
                    s.T490--;
                    if (s.T490 == 0) { ctx.Sfx?.Invoke(0x2E); s.T490 = 8; }
                    break;
                case 2: // $A488
                    IntegrateYRising(s);                               // $F55E
                    RiserWobble(s, ctx);
                    int floor = s.Behavior == 0x38 ? 0x48 : 0x18;
                    if ((byte)s.Y == floor)
                    {
                        if (s.T480 != 0) { ctx.Player.CutVelocity(); ctx.Player.State = 1; }
                        KillSlot(s);
                        return;
                    }
                    s.T490--;
                    if (s.T490 == 0) { ctx.Sfx?.Invoke(0x2E); s.T490 = 0x10; }
                    break;
            }
        }

        private static void RiserWobble(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (--s.T4A0 != 0) return;
            s.T4A0 = 1;                                            // $A523 normal retry
            if (s.T480 != 0)
            {
                if (ctx.Player.YVelInt >= 0) return;
                s.T480 = 0;
                if (ctx.Player.PressedThisFrame == 4)              // $A4DA exact Down edge
                {
                    s.T4A0 = 0x1E;
                    ctx.Player.State = 1;
                    return;
                }
            }
            if (ctx.Player.State == 7 || (s.X >> 8) != (ctx.Player.X >> 8)) return;
            if ((sbyte)(DistX(ctx, s) - 8) >= 0) return;          // $A4F1 BPL
            s.T4B0 = (byte)ctx.Player.Y;
            int dy = Math.Abs((byte)(s.T4B0 - 0x10) - (byte)s.Y);
            if ((sbyte)(dy - 0x11) >= 0) return;                  // $A50A BPL
            ctx.Player.State = 4;
            ctx.Player.Y = (ushort)((ctx.Player.Y & 0xFF00) | (byte)(s.Y + 0x10));
            s.T480 = 1;
            ctx.Player.YVelInt = -1;
        }

        /// <summary>$9424 behavior 17: fish hopper. Idle anim $4D on the RNG delay
        /// ($94FA table {1E,3C,5A,1E}); burst to anim $4C when frame 11/timer 4,
        /// HP toggles $80 bit, spawns a behavior-0B splash child ($94B1);
        /// rises while T490 counts, then re-arms.</summary>
        private static void Hopper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow = 1;
                s.T480 = HopperDelay[RngE6PlusE4(false) & 0x03]; // $94FA: E6 += E4
            }
            if ((s.StateLow & 0x02) == 0)
            {
                if (s.T480 == 0)
                {
                    if (s.AnimNumber != 0x4D) { SetAnim(s, 0x4D); return; }
                    FacePlayerApply(ctx, s);                    // $9454
                    if (s.Flags is not 0x50 and not 0x10)
                    {
                        if (s.AnimFrame == 3 && s.AnimTimer == 4)
                        {
                            s.Health ^= 0x80;                    // $9470-$9478
                            SpawnHopperShot(s, ctx);
                        }
                        if (s.AnimFrame != 0x0B || s.AnimTimer != 4) return;
                    }
                    SetAnim(s, 0x4C); s.Health |= 0x80;
                    s.T490 = 0x1E; s.StateLow++;
                    return;
                }
                FacePlayerApply(ctx, s); // $F81D
                s.T480--;
                return;
            }
            // burst state ($949F)
            if (s.T490 == 0)
            {
                s.StateLow--;
                s.T480 = HopperDelay[RngE6PlusE4(false) & 0x03];
            }
            s.T490--;
        }

        private static void SpawnHopperShot(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int y = FindFreeSlot(ctx);                           // $94B1
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            t.X = (ushort)(s.X + ((s.Direction & 2) != 0 ? -0x12 : 0x12));
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 1));
            SpawnInit(ctx, y, 0x4E);
            t.Behavior = 0x0B; t.BehaviorParam = 0x0A;
            InitChildVel(t);
        }

        /// <summary>$950B behavior 18: sway swinger. Horizontal 0.5 px/f; timer $32 →
        /// reverse + SFX cue; timer $65 re-arm.</summary>
        private static void SwayWick(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelInt = 0; s.XVelFrac = 0x80; // $9512/$9515/$9517
                s.T480 = 0x32;
                s.StateLow = 1;
            }
            if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
            if (s.T480 == 0)
            {
                s.Direction ^= 3;
                ApplyFacing(s); // $F808 site cue
                s.T480 = 0x65;
            }
            s.T480--;
        }

        /// <summary>$954B behavior 1A: pendulum sway. Wait |dx| < $48 → drop phase;
        /// swings via F2D7($28,$01) arcs at 2.4/2.6 px/f, reverses on floor probe.</summary>
        private static void SwayPendulum(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelFrac = 0; s.XVelInt = 0;
                s.XVelFrac = (byte)0x80;
                s.YVelInt = 3;
                if (DistX(ctx, s) >= 0x48) return;
                s.StateLow = 1;
                return;
            }
            if (s.AnimNumber != 0x67)
            {
                if (DescendAndProbe(ctx, s, 0x28, 1) == 0) return;
                SetAnim(s, 0x67);
                FacePlayerApply(ctx, s);
                return;
            }
            bool landed2 = FallAndLand(ctx, s, 0x28, 1); // $F2D7($28,$01)
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0x24, 1);
            else WalkLeft(ctx, s, 0x26, 1);
            if (landed2)
            {
                if (ctx.ProbeResult < 3) return;
                s.Direction ^= 3;
            }
        }

        /// <summary>$95B8 behavior 1B: grabber clock. RNG delay ($9655), tick SFX $32,
        /// spawns a behavior-0B hand (anim $9F, param 2) every cycle ($95FB).</summary>
        private static void Grabber(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow = 1;
                s.T480 = NextGrabberDelay(false);
            }
            if (s.T480 == 0)
            {
                if (s.Flags != 0x50 && s.Flags != 0x10)
                {
                    if (s.AnimFrame != 1 || s.AnimTimer != 0x10) return;
                    s.T480 = NextGrabberDelay(true); // $95E2 CMP #$10, equal
                    ctx.Sfx?.Invoke(0x32);
                    SpawnGrabberHand(ctx, s);
                }
            }
            s.AnimFrame = 0; s.AnimTimer = 0; // $F869
            s.T480--;
        }

        private static byte NextGrabberDelay(bool carry)
        {
            RngE4 = (byte)(RngE4 + RngE5 + (carry ? 1 : 0)); // $9648-$964D
            return GrabberDelay[RngE4 & 7];
        }

        private static void SpawnGrabberHand(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEC) : 0x14; // $9644 {14 00, EC FF}
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 0x16)); // $962B copies Y-high
            SpawnInit(ctx, y, 0x9F);
            t.Behavior = 0x0B;
            t.BehaviorParam = 0x02;
            InitChildVel(t);
        }

        /// <summary>$98EE behavior 1D: heavy ceiling charger. Hangs (anim $48), T480=$41
        /// rise window; aggro |dx| < $30 → anim $4A drop; frame 9 → SFX $2B + throw
        /// child ($99BC, behavior $20, param $0F); anim $4B → hang again ($999D).</summary>
        private static void HeavyCharger(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.T480 = 0x41; s.T490 = 5; s.T4A0 = 0x30;
                s.StateLow = 1;
            }
            if (s.AnimNumber == 0x4A) { HeavyDrop(s, ctx); return; }
            if (s.AnimNumber == 0x4B) { HeavyHang(s, ctx); return; }
            if (ctx.Player.AreaId != 3)                 // $991D LDA $31 / CMP #$03 / BEQ $9939
            {
                if ((s.T4B0 & 1) != 0) { IntegrateXPos(s); WalkFaceR(s); }
                else { IntegrateXNeg(s); WalkFaceL(s); }
            }
            if (DistX(ctx, s) < 0x30)
            {
                FacePlayerApply(ctx, s);
                SetAnim(s, 0x4A);
            }
            HeavyPatrolTimer(s);
        }

        /// <summary>$9948-$995D: the walk-direction timer. Shared by the hang pass and by every
        /// drop frame that is not one of the two $0430=8 events ($9988/$998F BNE $9948).</summary>
        private static void HeavyPatrolTimer(ObjectSystem.Slot s)
        {
            if (s.T4A0 == 0)
            {
                s.T4B0 ^= 1;
                s.T4A0 = 0x30;
            }
            s.T4A0--;
        }

        private static void HeavyDrop(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.Flags == 0x50 || s.Flags == 0x10) return;
            if (s.AnimFrame == 9 && s.AnimTimer == 8)
            {
                ctx.Sfx?.Invoke(0x2B);
                FacePlayerApply(ctx, s);
                SpawnHeavyChild(ctx, s);
                return;
            }
            if (s.AnimFrame == 0x0A && s.AnimTimer == 8)
            {
                SetAnim(s, 0x4B);
                s.Health = s.T490;
                return;
            }
            HeavyPatrolTimer(s);
        }

        private static void SpawnHeavyChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFFF) : 0x01; // $99FF {01 00, FF FF}
            t.X = (ushort)((short)(s.X + off));
            t.Y = s.Y;
            SpawnInit(ctx, y, 0x49);
            t.Behavior = 0x20;
            t.BehaviorParam = 0x0F;
        }

        private static void HeavyHang(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T480 == 0)
            {
                SetAnim(s, 0x48);
                s.T490 = s.Health;
                s.Health = (byte)0x80;
                s.T480 = 0x41;
                return;
            }
            s.T480--;
        }

        /// <summary>$9ABE behavior 1E: falling spike. Shivers on the RNG delay ($8D2A),
        /// then drops ($0570=$4C touch); floor → anim $65 shatter + spike chunks
        /// ($9B6E behavior-1 spawn); projectile hits only below the top (post-processing).</summary>
        private static void FallingSpike(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                               // $9AC3
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.StateLow++;                                           // $9ACD
                s.T480 = 0x18;
                s.T490 = WalkerDelay[RngE5PlusE4(false) & 0x07];        // $9AD5 JSR $8D2A
            }
            if ((s.StateLow & 0x02) == 0)                               // $9ADB
            {
                if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
                if (s.T480 == 0)
                {
                    s.T480 = 0x31;
                    s.Direction ^= 3;
                    ApplyFacing(s);                                     // $F808
                }
                s.T480--;
                if (s.Flags == 0x50 || s.Flags == 0x10) return;         // $9B0A-$9B13
                if (s.T490 == 0) { SpikeDrip(ctx, s); return; }         // $9B18 BEQ $9B6E
                s.T490--;
                if (ProjectileOverlap(ctx, s))                          // $9B1D JSR $FAAE, CC = hit
                {
                    SetAnim(s, 0x64);
                    s.StateLow++;                                       // $9B27 INC $04D0
                }
                return;
            }
            // $9B2B: hit — wait for anim $64 frame 4 / timer 8, then play $65 back to $63.
            if (s.T4A0 == 0)
            {
                if (s.AnimFrame != 4 || s.AnimTimer != 8) return;      // $9B30-$9B3C
                s.BehaviorParam = 0x56;
                s.T4A0++;
            }
            if (s.AnimNumber != 0x65) { SetAnim(s, 0x65); return; }     // $9B46-$9B52
            if ((s.AnimFrame ^ s.AnimTimer) != 0) return;               // $9B53-$9B59
            SetAnim(s, 0x63);
            s.StateLow--;                                               // $9B60 DEC $04D0
            s.BehaviorParam = 0x4C;
            s.T4A0 = 0;
        }

        /// <summary>$9B6E-$9BC8: drop one behavior-1 drip (anim $62) beside the spike, then
        /// re-roll the $0490 delay through $8D2A — also when no slot was free ($9B71 BCS $9BC2).</summary>
        private static void SpikeDrip(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            bool carry = true;                                          // $9B71 BCS: no free slot
            if (y >= 0)
            {
                carry = (byte)s.Y >= 2;                                 // $9B98 SEC / SBC #$02
                var t = ctx.Objects.Slots[y];
                t.Direction = s.Direction;
                int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEE) : 0x12; // $8DAB
                t.X = (ushort)((short)(s.X + off));
                t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 2));     // $9B95-$9BA1, no borrow into $0520
                SpawnInit(ctx, y, 0x62);
                t.Behavior = 0x01;
                t.BehaviorParam = 0x0A;
                t.StateLow = 0x81;
                t.XVelFrac = 0; t.XVelInt = 2;
            }
            s.T490 = WalkerDelay[RngE5PlusE4(carry) & 0x07];            // $9BC2 JSR $8D2A (ADC, no CLC)
        }

        private static bool ProjectileOverlap(EnemyDispatcher ctx, ObjectSystem.Slot s) => ctx.ProjectileOverlapHit(s);

        /// <summary>$8812 behavior 1F: friendly pop (converted projectile): X ±1, rises
        /// via $F55E until culled.</summary>
        private static void FriendlyPop(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.Direction == 0x0A) IntegrateXNeg(s);
            else IntegrateXPos(s);
            IntegrateYRising(s);
        }

        /// <summary>$9A03 behavior 20: patroller. Walks, turns at the timer; RNG check
        /// for a same-Y behavior-1D partner ($9A88) — throws via T490; state 2 counts
        /// T4A0 → kill; state 3 = turn hop.</summary>
        private static void Patroller(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.T490 = 0; s.XVelFrac = 0; s.XVelInt = 4;
                s.StateLow = 1;
                s.T480 = 0x1E; s.T4A0 = 0x10;
            }
            byte st = (byte)(s.StateLow & 0x0F);
            if (st == 2) { s.T4A0--; if (s.T4A0 == 0) s.StateLow = 1; return; }
            if (st == 3) { if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s); return; }
            if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
            if (s.T480 == 0)                                // $9A3F
            {
                s.StateLow++;                               // $9A44
                if (s.T490 != 0)                            // $9A47 BNE $9A60
                {
                    PatrollerPartnerCheck(ctx, s);          // $9A60 JSR $9A88
                    if (s.T4A0 == 0) s.StateLow++;          // $9A68 INC $04D0
                    else KillSlot(s);                       // $9A6C JMP $FA9A
                    return;
                }
                s.Direction ^= 3;                           // $9A4C-$9A51
                s.T480 = 0x1F;                              // $9A54
                s.T490++;                                   // $9A59, then falls into $9A5C
            }
            s.T480--;                                       // $9A5C DEC $0480
        }

        /// <summary>$9A88: counts live slots 15..5 holding behavior $1D whose $0510 (low Y byte
        /// only) equals this one's; exactly one partner gives T4A0 = $FF, any other count 0.</summary>
        private static void PatrollerPartnerCheck(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int count = 0;
            for (int i = 15; i >= 5; i--)
            {
                var t = ctx.Objects.Slots[i];
                if (t.Active && t.Behavior == 0x1D && (byte)t.Y == (byte)s.Y) count++;
            }
            s.T4A0 = (byte)(count == 1 ? 0xFF : 0);
        }

        /// <summary>bank6 $9F4C behaviors 21/22: vine snapper. Aggro |dx| < $10, |dy| < $17
        /// → drop; bite probe ($F2D7 $06,$02) + 1 px/f walk; touch class $00/$95 by
        /// proximity. $9F95 mirrors the direction test for behavior 22.</summary>
        private static void VineSnapper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                if (DistX(ctx, s) < 0x10 && DistY(ctx, s) < 0x17)
                {
                    s.StateLow = 1;
                    s.Direction = 2;
                }
                s.AnimFrame = 0; s.AnimTimer = 0; // $F869
                return;
            }
            if (ctx.Player.State == 7) return;
            FallAndLand(ctx, s, 6, 2); // $F2D7($06,$02)
            s.BehaviorParam = DistY(ctx, s) < 6 ? (byte)0x00 : (byte)0x95;
            // $9F9C even dir → $F200, odd → $F254; $9FB7 flips the test for behavior 22.
            bool odd = (s.Direction & 1) != 0;
            VineWalk(ctx, s, s.Behavior == 0x22 ? odd : !odd);
        }

        /// <summary>$9FA3/$9FBE: the chosen service fixes both the probe set and the flip
        /// bit — $F200 probes set 0 and sets $0400 bit6, $F254 probes set 3 and clears it.
        /// A non-zero probe code turns the walker ($9FAC/$9FC7, EOR #$03).</summary>
        private static void VineWalk(EnemyDispatcher ctx, ObjectSystem.Slot s, bool serviceF200)
        {
            byte code = serviceF200 ? WalkRight(ctx, s, 0, 2) : WalkLeft(ctx, s, 3, 2);
            if (code != 0) s.Direction ^= 3;
        }

        /// <summary>$9BC9 behavior 23: sinking riser — rises 1 px/f while close, sinks
        /// after the T480 cadence; grabbed player carried up (SFX site $93D6-class).</summary>
        private static void Sinker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 1; s.T480 = 5;
                s.StateLow = 1;
                s.T4A0 = (byte)0x9B;
            }
            if (s.T480 != 0)                                       // $9BE5
            {
                if (DistX(ctx, s) < 0x10 && DistY(ctx, s) < 0x12)  // $9BEA-$9BF6
                {
                    IntegrateYRideSlot(s);                          // $9BF8 JSR $F539: sinks
                    s.T480--;                                       // $9BFB
                    // $9BFE-$9C15: the rider's $0460 += 0 and $0510 += 1 with the $F0 radix
                    // folded into the low byte only; $0520 is not touched.
                    var p = ctx.Player;
                    int low = (byte)p.Y + 1;
                    if (low >= 0xF0) low += 0x10;
                    p.Y = (ushort)((p.Y & 0xFF00) | (low & 0xFF));
                }
                return;
            }
            if (s.T4B0 == 0)                                        // $9C19
            {
                if (SinkerScan(ctx, s)) s.T4A0 = (byte)0x9B;        // $9C21 BNE $9C29 (none live)
                else s.T4A0++;                                      // $9C23
                s.T4B0++;                                           // $9C2E
            }
            // $9C31-$9C49: with the player close, only a falling player lets the timer run.
            if (DistX(ctx, s) < 0x10 && ctx.Player.YVelInt < 0) return;
            if (s.T490 != 5)                                        // $9C38-$9C3D
            {
                IntegrateYSub(s);                                   // $9C3F JSR $F55E rise
                s.T490++;
                return;
            }
            s.T480 = 5; s.T490 = 0; s.T4B0 = 0;                     // $9C4C-$9C56
            if (s.T4A0 >= (byte)0x9E) s.T4A0 = (byte)0x9B;          // $9C59-$9C63
        }

        private static bool SinkerScan(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            for (int i = 15; i >= 5; i--)
            {
                var t = ctx.Objects.Slots[i];
                if (!t.Active) continue;
                if (t.AnimNumber == 0x9B || t.AnimNumber == 0x9C || t.AnimNumber == 0x9D) return false;
            }
            return true;
        }

        /// <summary>$9C8A behavior 24: sewer diver (state table $9DB3: 0 init, 1 rise,
        /// 2 wait, 3 surface ($9D01), 4 submerge ($9D25)). Anim $9E surfacing burst.</summary>
        private static void Diver(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $9C9D
                    DiverWait(ctx, s);
                    break;
                case 1: // $9CDD rise
                    if (--s.T490 == 0) { s.StateLow++; return; }
                    IntegrateYSub(s);                          // $9CE6 JSR $F55E
                    break;
                case 2: // $9CEA: a carried player ($0480 != 0) starts the ride
                    if (s.T480 != 0)
                    {
                        s.XVelFrac = 0; s.XVelInt = 1;
                        s.StateLow++;
                        return;
                    }
                    DiverCatch(ctx, s);                        // $9CFD JSR $9D3A
                    break;
                case 3: // $9D01: ride right until the $40=0/$41=2 probe hits
                    if (Probe(ctx, s, 0, 2) != 0)
                    {
                        s.YVelFrac = 0x80; s.YVelInt = 0;
                        s.StateLow++;
                        return;
                    }
                    IntegrateXPos(s);                          // $9D1E JSR $F4FD
                    DiverCatch(ctx, s);                        // $9D21 JSR $9D3A
                    break;
                case 4: // $9D25 submerge, dropping a still-carried player
                    if (s.T480 != 0)
                    {
                        ctx.Player.YVelFrac = 0xAB; ctx.Player.YVelInt = -1; // $9D2A JSR $F607
                        ctx.Player.State = 1;                  // $9D2D-$9D2F
                        s.T480 = 0;
                    }
                    IntegrateYSub(s);                          // $9D36 JSR $F55E
                    break;
            }
        }

        /// <summary>$9C9D-$9CDC: the first live slot found from 15 down to 5 decides. With the
        /// diver's own anim already $9E it initialises; otherwise the scan copies a behavior-23
        /// slot's $04A0 into its anim and keeps looking past every other live slot.</summary>
        private static void DiverWait(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            for (int i = 15; i >= 5; i--)
            {
                var t = ctx.Objects.Slots[i];
                if (!t.Active) continue;                       // $9CA2 BMI
                if (s.AnimNumber == 0x9E)                      // $9CAD
                {
                    s.T480 = 0; s.T4B0 = 0;                    // $9CBF-$9CC4
                    s.YVelInt = 0; s.YVelFrac = 0x80;          // $9CC7-$9CCC
                    s.T490 = 0x80; s.T4A0 = 1;                 // $9CD1-$9CD6
                    s.StateLow++;                              // $9CD9
                    return;
                }
                if (t.Behavior != 0x23) continue;              // $9CB4
                SetAnim(s, t.T4A0);                            // $9CB8 LDA $04A0,Y / JSR $FA6C
                return;
            }
        }

        /// <summary>$9D3A-$9DB2: every $04A0 frames a falling player close above the diver is
        /// caught (state 4, placed $10 below on the low $0510 byte, $0560=$FF); a fresh Down
        /// press drops off instead and blocks the catch for $1E frames.</summary>
        private static void DiverCatch(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (--s.T4A0 != 0) return;                        // $9D3A-$9D3D
            var p = ctx.Player;
            if (p.YVelInt >= 0) { s.T4A0 = 1; return; }        // $9D3F BPL $9D9E
            s.T480 = 0;                                        // $9D44
            if (p.PressedThisFrame == 0x04)                    // $9D49-$9D4D
            {
                s.T4A0 = 0x1E; p.State = 1; s.T480 = 0;        // $9DA4-$9DAF
                return;
            }
            if (p.State == 0x07 || DistX(ctx, s) >= 8)         // $9D4F-$9D5A
            { s.T4A0 = 1; return; }
            byte saved = (byte)p.Y;                            // $9D5C STA $04B0,X
            s.T4B0 = saved;
            p.Y = (ushort)((p.Y & 0xFF00) | (byte)(saved - 0x10)); // $9D62-$9D65
            int dy = DistY(ctx, s);                            // $9D68 JSR $F919
            p.Y = (ushort)((p.Y & 0xFF00) | saved);            // $9D6B-$9D6E
            if (dy >= 0x11) { s.T4A0 = 1; return; }            // $9D71
            p.State = 0x04;                                    // $9D75-$9D77
            p.X = s.X;                                         // $9D79-$9D88 ($0500/$04F0)
            p.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 0x10)); // $9D7F/$9D8B-$9D91
            s.T480 = 1;                                        // $9D94-$9D96
            p.YVelInt = -1;                                    // $9D99-$9D9B ($0550 kept)
            s.T4A0 = 1;                                        // $9D9E
        }

        /// <summary>$9DBD behavior 2A: floating mine — wait for |dx| < $40 → arm;
        /// rise/fall bob ($9DDC..), frame 13 → HP latch; frame $16/$17 → SFX $29 +
        /// spawn behavior-0B shock (anim $A1, param 2, $9E3C); proximity disarm.</summary>
        private static void Floater(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                if (DistX(ctx, s) < 0x40)
                {
                    s.StateLow = 1;
                    s.T480 = 0x1E;
                    s.T490 = 1;
                }
                s.AnimFrame = 0; s.AnimTimer = 0; // $F869
                return;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                FacePlayerApply(ctx, s); // $F81D
                s.Health = (byte)0x80;
                s.BehaviorParam = 0x50;
                if (s.AnimFrame == 0x0D)
                {
                    s.StateLow = 2;   // the ROM leaves $04D0=$82 here: the transition sets state 2
                    s.Health = s.T490;
                }
                return;
            }
            // armed bob ($9E01)
            s.T490 = s.Health;
            if (s.Flags == 0x50 || s.Flags == 0x10) return;
            if (s.AnimFrame == 0x16)
            {
                if (s.AnimTimer == 4)
                {
                    ctx.Sfx?.Invoke(0x29);
                    SpawnFloaterShock(ctx, s);
                }
                return;
            }
            if (s.AnimFrame >= 0x17)
            {
                s.Health = (byte)0x80;
                s.BehaviorParam = 0;
                s.StateLow = 1;
                return;
            }
        }

        private static void SpawnFloaterShock(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEE) : 0x12;
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)(s.Y - 2);
            SpawnInit(ctx, y, 0xA1);
            t.Behavior = 0x0B;
            t.BehaviorParam = 0x02;
            InitChildVel(t);
        }

        /// <summary>$9E85 behavior 29: aimed shooter — anim $8C charge (T480 rise),
        /// fires 8-dir children via $F93F sectors ($9EFC tables), then $8BDA mover.</summary>
        private static void Shooter(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelInt = 0; s.T490 = 0;
                s.YVelFrac = (byte)0x80;
                s.T480 = 0x3C;
                s.StateLow = 1;
            }
            if (s.AnimNumber == 0x8C && s.T480 != 0)
            {
                IntegrateYSub(s); // $F55E charge rise
                s.T480--;
                return;
            }
            if (s.AnimNumber != 0x8C && s.AnimNumber != 0x8A)
            {
                if (DistX(ctx, s) < 0x48) { SetAnim(s, 0x8C); return; }
                if (ctx.PaletteMirror[1] != 0) return; // $9EB7 LDA $0301
                s.AnimFrame = 0; s.AnimTimer = 0; // $F869
                return;
            }
            if (s.T490 != 0) { EightDirMover(s, ctx); return; }
            // $9ECC: a completed $8C charge and a fresh $8A share this release path.
            s.Direction = DirToSector(ctx, s);
            s.XVelFrac = FlyerDiveFrac[SectorTable[SectorToPlayer(ctx, s) & 31] & 0x0F];
            s.XVelInt = FlyerDiveInt[SectorTable[SectorToPlayer(ctx, s) & 31] & 0x0F];
            s.YVelFrac = FlyerRiseFrac[SectorTable[SectorToPlayer(ctx, s) & 31] & 0x0F];
            s.YVelInt = (sbyte)FlyerRiseInt[SectorTable[SectorToPlayer(ctx, s) & 31] & 0x0F];
            ApplyFacing(s); // $F808
            s.T490++;
            EightDirMover(s, ctx); // $9EF9 JMP $8BDA, including the release frame
        }

        /// <summary>$9FCB behavior 3A: swooping flyer — descend $44/$03, on player
        /// touch → behavior 5 + player grab ($FA78 anim 9, $51=$78, $F607).</summary>
        private static void Flyer(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelInt = 0;
                s.YVelFrac = 0x44; s.YVelInt = 3;
                s.XVelFrac = (byte)0x80;
                s.Direction ^= 3;
                s.StateLow = 1;
            }
            if (TouchTest(ctx, s))
            {
                s.Behavior = 0x05;
                ctx.Player.State = 0x13;
                ctx.Player.SetAnimPlayer(0x09);
                ctx.Player.StateTimer = 0x78;
                ctx.Player.YVelFrac = 0xAB; ctx.Player.YVelInt = -1; // $F607
                return;
            }
        }

        /// <summary>$A00A behavior 2E: fast zipper — dash phases ($82/$83 anims),
        /// reverses on timer expiry and waits before its next dash.</summary>
        private static void Zipper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 2;
                s.StateLow++;
                s.T480 = 0x28; s.T490 = 0x3C;
            }
            if (s.AnimNumber != 0x82 && s.AnimNumber != 0x83)
            {
                if (s.T490 == 0) { SetAnim(s, 0x82); s.T490 = 0x3C; return; }
                s.T490--;
                return;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
                if (s.T480 == 0)
                {
                    s.Direction ^= 3;
                    s.T480 = 0x50;
                    ApplyFacing(s); // $F808
                    s.StateLow++;
                    return;
                }
                s.T480--;
                if (s.T480 == 0x10) SetAnim(s, 0x83);
                return;
            }
            if (s.T490 == 0)
            {
                s.T490 = 0x3C;
                SetAnim(s, 0x82);
                s.StateLow--;
                return;
            }
            s.T490--;
        }

        /// <summary>$A09C behavior 26: wanderer — RNG delay ($A153 table {1E,3C,0F,3C}),
        /// anim $7B/$7C cadence, spawns behavior-0B shots (anim $7D, param 2, $A10A).</summary>
        private static void Roamer(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow++;
                s.T480 = SwimmerWait[RngE5PlusE4(false) & 0x03]; // $A153
            }
            FacePlayerApply(ctx, s); // $F81D
            if (s.AnimNumber == 0x7B)
            {
                if (s.Flags != 0x50 && s.Flags != 0x10 && s.AnimFrame == 6 && s.AnimTimer == 4)
                {
                    SpawnRoamerShot(ctx, s);
                    return;
                }
                if (s.AnimFrame == 0x0A && s.AnimTimer == 4) { SetAnim(s, 0x7C); return; }
            }
            else if (s.AnimNumber == 0x7C)
            {
                if (s.AnimTimer == 0x10) { SetAnim(s, 0x7A); return; }
            }
            else
            {
                if (s.T480 == 0)
                {
                    bool carry = s.AnimNumber >= 0x7C; // $A0B6 CMP; $FA6C preserves carry.
                    SetAnim(s, 0x7B);
                    s.T480 = SwimmerWait[RngE5PlusE4(carry) & 3];
                }
                s.T480--;                                      // $A0CA also runs on the reload frame.
            }
        }

        private static void SpawnRoamerShot(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEE) : 0x12;
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 2)); // $A131–$A13D copies the row unchanged.
            SpawnInit(ctx, y, 0x7D);
            t.Behavior = 0x0B;
            t.BehaviorParam = 0x02;
            InitChildVel(t);
        }

        /// <summary>$A164 behavior 39: steam roller — charges 0x5C px/f (0x5F left),
        /// carries the player ($A26A), pushes through walls with $ED85/$ED9D snaps.</summary>
        private static void Roller(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelInt = 0; s.XVelFrac = (byte)0x80;
                s.Direction = 1;
                s.StateLow++;
            }
            bool right = (s.Direction & 1) != 0;
            byte wall = right ? WalkRight(ctx, s, 0x5C, 2) : WalkLeft(ctx, s, 0x5F, 2);
            if (wall != 0) s.Direction ^= 3;
            var player = ctx.Player;
            int dy = DistY(ctx, s);
            if ((s.Y >> 8) != (player.Y >> 8) || dy >= 0x15 || DistX(ctx, s) >= 0x10) return;
            if (player.State == 0x0E && dy < 0x10)         // $A26A-$A283
            {
                player.State = 1;
                player.CutVelocity();
                s.BehaviorParam = 0;
                return;
            }
            if (player.YVelInt >= 0) s.BehaviorParam = 0x8E;
            if (player.State is not (0x0E or 0 or 2 or 3)) return;
            // $A1C1/$A234 carry in the direction of this move, including the turnaround frame.
            int fraction = player.XFrac + (right ? 0x80 : -0x80);
            player.XFrac = (byte)fraction;
            player.X = (ushort)(player.X + (fraction >> 8));
            if (player.ProbeSide(right) >= 3) player.SnapX(right);
        }

        /// <summary>$A28F behaviors 36/3E: grab-and-throw flinger (state machine
        /// $90D3-family states + children at X+$40/$20, Y $28/$48; behavior $15/$38
        /// children with flags $B0, param $47, HP $80, placement $80).</summary>
        internal static void Flinger(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            bool tower = s.Behavior is 0x6A or 0x6B;
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelInt = 0; s.YVelFrac = 0x80;
                s.T490 = 0x10;
                s.StateLow++;
                s.T4B0 = (byte)s.Y;
            }
            if (ctx.Player.State == 7) return;
            if (ctx.Player.State != 0x0B)
            {
                if (s.T480 == 0)
                {
                    // $A2C0–$A2D7: the flinger must be horizontally close and above the player.
                    int dy = DistY(ctx, s);
                    if (DistX(ctx, s) >= 12 || !PlayerAtOrBelowSlot(ctx, s) || dy < 12 || dy >= 20) return;
                    if (ctx.Player.YVelInt >= 0)
                    {
                        FlingerGrab(ctx, s);
                        return;
                    }
                }
                else
                {
                    if ((s.StateLow & 2) == 0)
                    {
                        if (s.T490 == 0) { FlingerSpawn(ctx, s); return; }
                        IntegrateYRideSlot(s);
                        int fraction = ctx.Player.YFrac + 0x80;
                        int low = ((byte)ctx.Player.Y + (fraction >> 8)) & 0xFF;
                        ctx.Player.YFrac = (byte)fraction;
                        // $A321–$A327 wraps only the low byte; it never writes the player's row.
                        ctx.Player.Y = (ushort)((ctx.Player.Y & 0xFF00) | (byte)(low >= 0xF0 ? low + 0x10 : low));
                        s.T490--;
                        if (tower) return;                              // bank 1 $9163
                    }
                    if (ctx.Player.State == 4 || (ctx.Player.State == 6 && !tower)) return;
                    if (ctx.Player.State <= 3 || ctx.Player.State == 6) { CarrierRelease(ctx, s); return; }
                }
            }

            // $A345 can also be entered directly from player state $0B.
            if (ctx.Player.YVelInt >= 0) { CarrierRelease(ctx, s); return; }
            int distance = DistY(ctx, s);
            if (PlayerAtOrBelowSlot(ctx, s) && distance >= 15 && distance < 20 && DistX(ctx, s) < 8)
                FlingerGrab(ctx, s);
        }

        private static void FlingerGrab(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (ctx.Player.State == 4) return;
            ctx.Player.State = 4;
            ctx.Sfx?.Invoke(0x12);
            s.T480++;
        }

        private static void FlingerSpawn(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            s.StateLow++;                                               // $A35B
            bool tower = s.Behavior is 0x6A or 0x6B;
            byte kind = tower ? (s.Behavior == 0x6A ? (byte)0x90 : (byte)0x91) : (byte)0x80;
            s.T4A0 = CountCarrierKind(ctx, kind) == 1 ? (byte)0xFF : (byte)0;
            if (s.T4A0 != 0) return;
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            var child = ctx.Objects.Slots[index];
            bool shortThrow = s.Behavior == 0x36;
            child.X = (ushort)(s.X + (tower || shortThrow ? 0x20 : 0x40));
            child.Y = (ushort)((s.Y & 0xFF00) | (tower ? 0x18 : shortThrow ? 0x48 : 0x28));
            SpawnInit(ctx, index, 0x34);
            child.Behavior = tower ? (byte)0x6C : shortThrow ? (byte)0x38 : (byte)0x15;
            child.Flags = 0xB0;
            child.BehaviorParam = tower ? (byte)0 : (byte)0x47;
            child.Health = tower ? (byte)0 : (byte)0x80;
            child.PlacementIndex = kind;
        }

        /// <summary>$965D behavior 37: Sewer dropper/ceiling crawler (bank-6 copy, state table
        /// $9670/$9677: 0 init $967E, 1 wait $96A6, 2 move/probe $96B6, 3 rise $973B,
        /// 4 fall $9771, 5 land delay $9783, 6 wall-hop patrol $9796).</summary>
        private static void QuackerjackCore6(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $967E init
                    s.YVelFrac = 0; s.XVelFrac = 0;
                    s.YVelInt = 1; s.XVelInt = 1;
                    s.StateLow = 1;
                    s.T480 = 8; s.T490 = 0x0A;
                    int sectorIdx = SectorToPlayer(ctx, s) & 31;
                    if ((SectorTable[sectorIdx] & 8) != 0) s.T4A0++;
                    break;
                case 1: // $96A6 wait |dx| >= $60
                    if (DistX(ctx, s) >= 0x60)
                    {
                        s.Health = 8;
                        s.StateLow = 2;
                    }
                    break;
                case 2: // $96B6 crawl/probe ceiling
                    if (s.T480 == 0)
                    {
                        s.T490--;
                        if (s.T490 == 0)
                        {
                            s.T480 = 0x10;
                            s.T490 = 0x0A;
                            s.T4A0 ^= 1;
                        }
                        return;
                    }
                    if (s.Health != 8)
                    {
                        FacePlayerApply(ctx, s); // $F81D
                        s.BehaviorParam = 0x42;
                        SetAnim(s, 0xA9);
                        s.Health = 0;
                        SpawnBallChild(ctx, s);
                        s.StateLow++;
                        s.YVelFrac = 0xAB; s.YVelInt = -1; // $F5FC
                        return;
                    }
                    byte yLo = (byte)s.Y;
                    if (yLo < 0x28)
                    {
                        IntegrateYRideSlot(s); // $F539
                    }
                    else
                    {
                        IntegrateYRideSlot(s); // $F2AF -> $F539 + Probe
                        byte hit = Probe(ctx, s, 0x28, 1);
                        if (hit >= 3) SnapToFloor(ctx, s);
                        if (hit != 0)
                        {
                            s.StateLow += 2; // to State 4
                            SetAnim(s, 0xA8);
                            s.BehaviorParam = 0x42;
                            s.Health = 2;
                            FacePlayerApply(ctx, s);
                            SpawnBallChild(ctx, s);
                            return;
                        }
                    }
                    s.T480--;
                    if (s.T4A0 == 0) IntegrateXNeg(s); // $96FF $F51B
                    else IntegrateXPos(s);             // $9703 $F4FD
                    break;
                case 3: // $973B rise
                    int yv = s.YVelFrac + 0x40;
                    s.YVelFrac = (byte)yv;
                    s.YVelInt += (sbyte)(yv >> 8);
                    byte yLo3 = (byte)s.Y;
                    if (yLo3 < 0x28)
                    {
                        IntegrateYRideSlot(s);
                        return;
                    }
                    IntegrateYRideSlot(s);
                    byte hit3 = Probe(ctx, s, 0x28, 1);
                    if (hit3 >= 3) SnapToFloor(ctx, s);
                    if (hit3 != 0)
                    {
                        s.StateLow++; // to State 4
                        s.YVelFrac = (byte)0xD1; s.YVelInt = 2;
                    }
                    break;
                case 4: // $9771 jump arc / fall
                    if (FallAndLand(ctx, s, 0x28, 1))
                    {
                        s.T480 = 0x0A;
                        s.StateLow++;
                    }
                    break;
                case 5: // $9783 timer
                    s.T480--;
                    if (s.T480 == 0)
                    {
                        s.StateLow++;
                        s.XVelFrac = 0; s.XVelInt = 2;
                    }
                    break;
                case 6: // $9796 wall-hop patrol
                    bool landed = FallAndLand(ctx, s, 0x28, 1);
                    byte probeWall;
                    if ((s.Direction & 1) != 0)
                        probeWall = WalkRight(ctx, s, 0x24, 1);
                    else
                        probeWall = WalkLeft(ctx, s, 0x26, 1);
                    if (!landed) return;
                    if (probeWall >= 3)
                    {
                        s.T480++;
                        if (s.T480 == 3)
                        {
                            s.Direction ^= 3;
                            s.T480 = 0;
                        }
                        else
                        {
                            s.YVelFrac = 0; s.YVelInt = 4;
                            return;
                        }
                    }
                    else
                    {
                        s.T480 = 0;
                    }
                    break;
            }
        }

        /// <summary>$A631 behavior 3B: jumper — hop arcs (F2D7 $06,$02), anim $4F/$50
        /// by rise/fall, turn+hop on walls, $0480 count-3 cadence ($04A0/$04B0).</summary>
        private static void Jumper2(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.StateLow = 1;
            }
            bool landed = FallAndLand(ctx, s, 6, 2); // $F2D7($06,$02)
            if (landed)
            {
                if (s.AnimNumber != 0x4F) SetAnim(s, 0x4F);
            }
            else
            {
                if (s.AnimNumber != 0x50) { SetAnim(s, 0x50); s.YVelFrac = 0; s.YVelInt = 4; }
            }
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0, 2);
            else WalkLeft(ctx, s, 3, 2);
            // $A688 PLP restores the landing carry. The airborne path returns at
            // $A6B3 without clearing the wall-hop counter from the previous landing.
            if (!landed) return;
            if (ctx.ProbeResult >= 3)
            {
                s.T480++;
                if (s.T480 == 3)
                {
                    s.Direction ^= 3;
                    s.T480 = 0;
                }
                else { s.YVelFrac = 0; s.YVelInt = 4; return; }
            }
            s.T480 = 0;
        }

        /// <summary>$A6B4 behavior 25: bombing frog — hop arcs, spawns behavior-0B
        /// bombs (anim $55, param $0A) at the apex via $F93F sectors ($A799 tables).</summary>
        private static void BombFrog(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 4;
                s.StateLow = 1;
            }
            if (s.T480 == 0)
            {
                if ((ctx.Player.PressedThisFrame & 0x40) != 0)       // $A6CB LDA $14 / AND #$40
                {
                    SetAnim(s, 0x52);
                    s.T480++;
                    s.T490 = 0;
                }
                FacePlayerApply(ctx, s); // $F81D
                return;
            }
            bool landed = FallAndLand(ctx, s, 0x28, 1); // $F2D7($28,$01)
            if (landed)
            {
                s.YVelFrac = 0; s.YVelInt = 4;
                ctx.Sfx?.Invoke(0x33);
                s.T480--;
                SetAnim(s, 0x51);
            }
            else if ((s.YVelInt & 0xFE) == 0xFE) // $A710: one throw attempt per jump
            {
                SetAnim(s, 0x54);
                if (s.T490 != 0) return;
                s.T490++;
                if (BombFrogSpawn(ctx, s)) return; // $A798 returns directly
            }
            else
            {
                SetAnim(s, s.YVelInt < 0 ? (byte)0x53 : (byte)0x52);
            }
            FacePlayerApply(ctx, s); // $A720: turn in place
        }

        private static bool BombFrogSpawn(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return false;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? -16 : 16; // $B2F8
            t.X = (ushort)(s.X + off);
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 2)); // SEC; ADC #1, copy high byte
            SpawnInit(ctx, y, 0x55);
            t.Behavior = 0x0B;
            t.BehaviorParam = 0x0A;
            int sector = SectorTable[SectorToPlayer(ctx, t)]; // $A770: aim from the child
            t.XVelFrac = ThrowerFrac[sector];
            t.XVelInt = ThrowerInt[sector];
            t.YVelFrac = ThrowerYF2[sector];
            t.YVelInt = (sbyte)ThrowerYI2[sector];
            t.Direction = SectorDir[sector];
            return true;
        }

        /// <summary>$A7D9 behavior 27: ceiling dropper — hang, |dx| < $58 → drop;
        /// two-tick bob, then animation $8E and a hopping patrol with wall turns.</summary>
        private static void Faller(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.YVelFrac = 0;
                s.XVelInt = 2; s.YVelInt = 2;
                s.StateLow = 1;
                return;
            }
            byte st = (byte)(s.StateLow & 0x0F);
            if (st == 2) { FallerFly(s, ctx); return; }
            if (st == 3) { FallerFlap(s, ctx); return; }
            if (DistX(ctx, s) < 0x58)
            {
                s.StateLow = 2;
                FallerFly(s, ctx); // $A806 falls through to the first $A809 movement.
            }
        }

        private static void FallerFly(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T480 == 0) IntegrateYRising(s);
            else IntegrateYRideSlot(s);
            s.T490++;
            if (s.T490 != 2) return;
            s.T480 ^= 1;
            s.T490 = 0;
            s.T4A0++;
            if (s.T4A0 == 8)
            {
                SetAnim(s, 0x8E);
                s.StateLow = 3;
                CutVelocity(s); // $A840 leaves X on the dropper.
            }
        }

        private static void FallerFlap(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.AnimNumber != 0x8F)
            {
                if (s.AnimFrame != 0x13 || s.AnimTimer != 2) return;
                SetAnim(s, 0x8F);
            }
            if ((ctx.ReadFrameParity() & 0x4F) == 0) ctx.Sfx?.Invoke(0x2F);
            bool landed = FallAndLand(ctx, s, 0x56, 2);
            byte wall = (s.Direction & 1) != 0 ? WalkRight(ctx, s, 0x50, 2) : WalkLeft(ctx, s, 0x53, 2);
            if (!landed) return;
            if (wall >= 3)
            {
                if (++s.T4B0 != 2)
                {
                    s.YVelFrac = 0xEC; s.YVelInt = 3;
                    return;
                }
                s.Direction ^= 3;
            }
            s.T4B0 = 0;
        }

        /// <summary>$A8BB behavior 28: jumper — hang (anim $89→$87 flap), T480=$B4
        /// cadence, T4A0=$5A cycles; drop + $04A0/$04B0 phase; spawns behavior-29
        /// aimed bolts (anim $8A, param $10) on the $0480 toggle ($A975).</summary>
        private static void Jumper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelInt = 0; s.YVelFrac = (byte)0x80;
                s.StateLow = 1;
                s.T480 = (byte)0xB4;
                s.T4A0 = 0x5A;
                s.T4B0 = 4;
            }
            FacePlayerApply(ctx, s); // $F81D
            if ((s.StateLow & 0x02) == 0)
            {
                if (s.AnimNumber == 0x87)
                {
                    if (s.AnimFrame == 0)
                    {
                        if (s.T490 == 0) IntegrateYRising(s);
                        else IntegrateYRideSlot(s);
                    }
                    if (s.T480 == 0)
                    {
                        s.T490 ^= 1;
                        s.T480 = (byte)0xB5;
                    }
                    s.T480--;
                    if (s.Health == s.T4B0 && DistX(ctx, s) >= 0x32) return;
                    s.T4B0 = s.Health;
                    if (s.Flags == 0x50 || s.Flags == 0x10) return;
                    JumperFire(ctx, s);
                    SetAnim(s, 0x88);
                    s.StateLow++;
                    return;
                }
                if (s.AnimNumber != 0x89)
                {
                    SetAnim(s, 0x89);
                    return;
                }
                if (s.AnimFrame == 2 && s.AnimTimer == 8) { SetAnim(s, 0x87); return; }
                return;
            }
            // fired state ($A964)
            if (s.T4A0 == 0)
            {
                s.T4A0 = 0x5B;
                s.StateLow--;
            }
            s.T4A0--;
        }

        private static void JumperFire(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? -10 : 10; // $A9BB word table
            t.X = (ushort)(s.X + off);
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 0x14)); // $A9A5 copies the page
            SpawnInit(ctx, y, 0x8A);
            t.Behavior = 0x29;
            t.BehaviorParam = 0x10;
        }

        /// <summary>$A9BF behavior 2B: warehouse chaser — anim $86 charge at |dx| < $50;
        /// rise ($0550=$80) while T480 counts ($0490 re-arm $1E), then chase via the
        /// $F93F sectors ($AA42 tables) into the $8BDA mover.</summary>
        private static void Chaser(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelInt = 0; s.YVelFrac = (byte)0x80;
                s.T480 = 0x3C;
                s.StateLow++;
            }
            if (s.AnimNumber != 0x86)
            {
                if (DistX(ctx, s) >= 0x50) return;
                SetAnim(s, 0x86);
                return;
            }
            if (s.T490 == 0)
            {
                if (s.T480 == 0) { s.T490++; s.T480 = 0x1E; return; }
                IntegrateYWrappedSubtract(s); // $F55E rise
                FacePlayerApply(ctx, s); // $F81D
                s.T480--;
                return;
            }
            if (s.T480 != 0) { s.T480--; return; }
            if ((s.StateLow & 0x02) == 0)
            {
                int angle = SectorTable[SectorToPlayer(ctx, s)];
                s.Direction = SectorDir[angle];
                ushort speedX = ChaserSpeed[angle & 7];
                ushort speedY = ChaserSpeed[(angle + 4) & 7];
                s.XVelFrac = (byte)speedX;
                s.XVelInt = (byte)(speedX >> 8);
                s.YVelFrac = (byte)speedY;
                s.YVelInt = (sbyte)(speedY >> 8);
                ApplyFacing(s);
                s.StateLow++; // $AA3C, then move on this update
            }
            EightDirMover(s, ctx);
        }

        /// <summary>$AA82 behavior 2C: accelerating bouncer — 1 px/f walk + $0C/256
        /// accel while $0540 < 4; timer $40 → reverse.</summary>
        private static void Bouncer(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.StateLow = 1;
                s.T480 = 0x40;
            }
            if ((s.Direction & 1) != 0) { IntegrateXPos(s); WalkFaceR(s); }
            else { IntegrateXNeg(s); WalkFaceL(s); }
            if (s.T480 == 0)
            {
                if (s.XVelInt < 4)
                {
                    int acc = (s.XVelInt << 8) | s.XVelFrac;
                    acc += 0x0C;
                    s.XVelInt = (byte)(acc >> 8);
                    s.XVelFrac = (byte)acc;
                }
                return;
            }
            s.T480--;
        }

        /// <summary>$AAD1 behavior 33: rainmaker — rises $40/$01 while T490 counts,
        /// then falls ($F55E) to Y >= $E8 → splash child (anim $3C, behavior $33,
        /// param $8E) + kill ($AB82); |dx| < $13 and |dy| < $19 carries the player.</summary>
        private static void Rainmaker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelInt = 0; s.T490 = 0;
                s.YVelFrac = 0x40;
                s.StateLow = 1;
                s.T480 = (byte)(s.Y & 0xFF);
            }
            if (s.T490 == 0)
            {
                IntegrateYSub(s); // $F55E rise
                if (s.Y < 0x17)
                {
                    s.T490++;
                    s.Flags = (byte)(s.Flags & ~0x20);
                    s.YVelFrac = (byte)0x80;
                }
                return;
            }
            if (DistY(ctx, s) < 0x19 && DistX(ctx, s) < 0x13)
            {
                if (ctx.Player.State == 3)
                {
                    ctx.Player.Y = (ushort)(ctx.Player.Y + 1); // $AB20 carry
                }
                else
                {
                    ctx.Player.Y = (ushort)(ctx.Player.Y + 1);
                }
            }
            IntegrateYAdd(s); // $F539 fall
            if (s.Y < 0xE8) return;
            if (ctx.Player.State == 3) ctx.Player.State = 0;
            SpawnRainSplash(ctx, s);
            KillSlot(s);
        }

        private static void SpawnRainSplash(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X;
            t.Y = 0x28;
            SpawnInit(ctx, y, 0x3C);
            t.Flags = 0xF0;
            t.Behavior = 0x33;
            t.PlacementIndex = s.PlacementIndex;
            t.BehaviorParam = 0x8E;
            t.Health = 0;
        }

        /// <summary>$ABBE behavior 2F rotates four background colors every third actor tick.</summary>
        private static void Spitter(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow = 1;
                s.T490 = 2;
            }
            if (s.T490 != 0) { s.T490--; return; }
            s.T490 = 2;
            ctx.ApplySpitterPalette?.Invoke(s.T4A0);
            s.T4A0 += 4;
            if (s.T4A0 >= 0x0A) s.T4A0 = 0;
        }

        /// <summary>$AC2C behavior 35: hopping turret — phase table $8E95/$8E55 bob
        /// (shared with 0E), T480=6 cadence; HP == 0 → anim $91 + SFX $30 + freeze.</summary>
        private static void Hopper2(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.T480 = 0; s.T490 = 0;
                s.StateLow = 1;
            }
            if (s.AnimNumber == 0x91) { Hopper2Frozen(s, ctx); return; }
            StepHoverArc(s, 6);
            if (s.Health == 0)
            {
                SetAnim(s, 0x91);
                ctx.Sfx?.Invoke(0x30);
                s.XVelFrac = 0; s.YVelFrac = 0;
                s.XVelInt = 4; s.YVelInt = 4;
            }
        }

        private static void Hopper2Frozen(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.AnimFrame != 1) return;
            s.AnimFrame = 1; s.AnimTimer = 0;
            byte st = (byte)(s.StateLow & 0x0F);
            if (st == 2) { Hopper2Walk(ctx, s); return; }
            if (st == 3) { Hopper2Dash(ctx, s); return; }
            if ((s.Direction & 1) == 0) { WalkRight(ctx, s, 0x50, 2); WalkFaceL(s); }
            else { WalkLeft(ctx, s, 0x53, 2); WalkFaceR(s); }
            if (ctx.ProbeResult != 0) s.StateLow++;
        }

        private static void Hopper2Walk(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            DescendAndProbe(ctx, s, 0x28, 1);
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0x24, 1);
            else WalkLeft(ctx, s, 0x26, 1);
            if (ctx.ProbeResult != 0) s.StateLow++;
        }

        private static void Hopper2Dash(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
            IntegrateYWrappedSubtract(s); // $AD57 → $F55E
        }

        /// <summary>$AD5B behavior 30: sliding turret — $0490=$20 slide cadence, HP
        /// toggles $80 while active; reverses at |dx| windows ($ADC1) with RNG
        /// re-arms ($ADCA table).</summary>
        private static void Slider(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.T490 = 0x20;
                s.XVelFrac = (byte)0x80; s.XVelInt = 1;
                if (ctx.Player.X >= s.X) s.T480++; // carry returned by $F928
                ApplyFacing(s); // $F808
                s.StateLow = 1;
            }
            s.Health |= 0x80;
            bool right = s.T480 != 0;
            if (right) IntegrateXPos(s); else IntegrateXNeg(s);
            bool playerToRight = ctx.Player.X >= s.X;
            if (right != playerToRight) s.Health ^= 0x80; // $ADC1 exposes the vulnerable side
            if (--s.T490 == 0) SliderTurn(ctx, s, playerToRight);
        }

        private static void SliderTurn(EnemyDispatcher ctx, ObjectSystem.Slot s, bool carry)
        {
            int i = RngE5PlusE4(carry) & 0x03; // $ADCA inherits the $F928 side test
            s.XVelFrac = DrifterFrac[i];
            s.XVelInt = DrifterInt[i];
            s.T490 = DrifterDelay[i];
            s.T480 ^= 1;
            s.Direction ^= 3;
            ApplyFacing(s); // $F808
        }

        /// <summary>$ADF2 behavior 34: dive bomber — hop arcs (F2D7 $56,$01) with
        /// T480=$3C/$3D cadence; HP == 0 → anim $95 + behavior-5 child ($AE62).</summary>
        private static void DiveBomber(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelInt = 0; s.XVelFrac = (byte)0x80;
                s.T480 = 0x3C;
                ctx.Sfx?.Invoke(0x31);
                s.StateLow = 1;
            }
            bool landed = FallAndLand(ctx, s, 0x56, 1); // $F2D7($56,$01)
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0, 1);
            else WalkLeft(ctx, s, 3, 1);
            if (landed && ctx.ProbeResult >= 3) s.Direction ^= 3;
            if (s.T480 == 0)
            {
                ctx.Sfx?.Invoke(0x3D); // $F7EE-adjacent hop cue
                s.T480 = 0x3D;
            }
            s.T480--;
            if (s.Health == 0)
            {
                if (s.AnimNumber == 0x95) return;
                SetAnim(s, 0x95);
                DiveBomberChild(ctx, s);
            }
        }

        private static void DiveBomberChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFFF) : 0x01; // $99FF
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)(s.Y - 0x0C);
            SpawnInit(ctx, y, 0x96);
            t.Behavior = 0x05;
            t.BehaviorParam = 0x0A;
            t.YVelFrac = 0x44; t.YVelInt = 3;
            t.XVelFrac = (byte)0x80; t.XVelInt = 0;
        }

        /// <summary>$AEBC behavior 3C: stalker bomber (state table $AFFF/$B003:
        /// 0 wait $AECF, 1 descend $AEE8, 2 throw $AF5E, 3 fall $AEDA).</summary>
        private static void Stalker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $AECF
                    s.XVelFrac = (byte)0x80; s.XVelInt = 1;
                    s.T480 = 0; s.YVelFrac = 0; s.YVelInt = 0;
                    s.StateLow++;
                    break;
                case 1: // $AEE8 descend to |dx| < $30
                    if (DistX(ctx, s) < 0x30)
                    {
                        s.XVelFrac = 0; s.XVelInt = 1;
                        s.YVelFrac = 0x40; s.YVelInt = 3;
                        SetAnim(s, 0x61);
                        s.T4A0 = 0x31;
                        s.T4B0++;
                        s.StateLow++;
                        return;
                    }
                    bool landed = FallAndLand(ctx, s, 0x62, 2);
                    byte wall = StalkerMove(ctx, s);
                    if (!landed) return;
                    if (wall >= 3 && ++s.T480 != 3)
                    {
                        s.YVelInt = 4; s.YVelFrac = 0;
                        return;
                    }
                    if (wall >= 3) s.Direction ^= 3;
                    s.T480 = 0;
                    break;
                case 2: // $AF5E
                    if (--s.T4A0 == 0)
                    {
                        s.T490 = 0x1E;
                        SetAnim(s, 0x60);
                        s.YVelFrac = 0; s.YVelInt = 0;
                        s.T4B0 = 0; s.StateLow++;
                        return;
                    }
                    if (s.T4A0 < 0x10 || s.T4A0 >= 0x20)
                    {
                        if (FallAndLand(ctx, s, 0x62, 2) && s.T4B0 != 0)
                        {
                            HeavySpawnPuff(ctx, s);
                            s.T4B0--;
                        }
                    }
                    s.XVelFrac = 0; s.XVelInt = 2; // $AFA6 loads zero and falls through to $AFAB
                    if (StalkerMove(ctx, s) >= 3) s.Direction ^= 3;
                    break;
                case 3: // $AFDA
                    s.T490--;
                    if (!FallAndLand(ctx, s, 0x62, 2)) return;
                    FacePlayerApply(ctx, s); // $F81D
                    if ((sbyte)s.T490 >= 0) return;
                    s.XVelFrac = (byte)0x80; s.XVelInt = 1;
                    s.StateLow -= 2;
                    break;
            }
        }

        private static byte StalkerMove(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            return (s.Direction & 1) != 0 ? WalkRight(ctx, s, 0x5C, 2) : WalkLeft(ctx, s, 0x5F, 2);
        }

        /// <summary>Bank 6 $B007: the bomber faces the player throughout the throw and recovery.</summary>
        private static void SkyBomber(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                if (DistX(ctx, s) < 0x40 && DistY(ctx, s) < 0x30)
                {
                    s.StateLow++;
                    SetAnim(s, 0x69);
                    s.Health ^= 0x80;
                    s.T480 = 0x2D;
                }
                s.AnimFrame = s.AnimTimer = 0;
                return;
            }
            FacePlayerApply(ctx, s);
            if (s.AnimNumber == 0x6B)
            {
                if (s.Flags == 0x50 || s.Flags == 0x10 || s.AnimFrame != 1) return;
                if (s.AnimTimer == 0x10)
                {
                    SetAnim(s, 0x6A);
                    s.T490 = 0;
                    s.StateLow++;
                    return;
                }
                if (s.AnimTimer != 0) return;
                ctx.Sfx?.Invoke(0x29);
                SkyBomberBomb(ctx, s);
                if (++s.T490 != 2) return;
            }
            else if ((s.StateLow & 2) == 0)
            {
                if (s.AnimFrame == 5 && s.AnimTimer == 8) SetAnim(s, 0x6B);
                return;
            }
            if (s.T480 != 0) { s.T480--; return; }
            if (s.AnimNumber != 0x72)
            {
                if (DistX(ctx, s) < 0x40)
                {
                    SetAnim(s, 0x6B);
                    s.StateLow--;
                    s.T480 = 0x2C; // $B0BF followed by $B0C2 DEC
                    return;
                }
                SetAnim(s, 0x72);
            }
            if (s.AnimFrame == 5 && s.AnimTimer == 8)
            {
                s.Health |= 0x80;
                s.StateLow = (byte)0x80;
                SetAnim(s, 0x69);
            }
        }

        private static void SkyBomberBomb(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int slot = FindFreeSlot(ctx);
            if (slot < 0) return;
            var shot = ctx.Objects.Slots[slot];
            shot.Direction = s.Direction;
            shot.X = (ushort)(s.X + ((s.Direction & 2) == 0 ? 0x26 : -0x26));
            shot.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 0x18)); // $B11C keeps the parent's page.
            SpawnInit(ctx, slot, 0x6C);
            shot.Behavior = 0x0B;
            shot.BehaviorParam = 0x13;
            int aim = SectorTable[SectorToPlayer(ctx, shot)];
            shot.Direction = SectorDir[aim];
            shot.XVelFrac = AimFrac[aim]; shot.XVelInt = AimInt[aim];
            shot.YVelFrac = AimYFrac[aim]; shot.YVelInt = (sbyte)AimYInt[aim];
        }

        /// <summary>$B1D3 behavior 3D: mini door prop (spawned child): gravity fall;
        /// mission-scene gating via $22/$32/$2F/$FC reads (no-op outside the cutscene).</summary>
        private static void MiniDoor(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 3;
                s.StateLow = 1;
                var player = ctx.Player;
                if (player.GridAt?.Invoke(player.CellIndex) == 0xB3 &&
                    player.ScrollMode == 2 && (byte)player.ScrollX < 0x40)
                {
                    KillSlot(s);
                    return;
                }
            }
            byte st = (byte)(s.StateLow & 0x0F);
            if (st == 2)
            {
                if (s.T480 == 0) s.StateLow++; else s.T480--;
                return;
            }
            if (st == 3)
            {
                if (s.T490 == 0)
                {
                    int aim = SectorTable[SectorToPlayer(ctx, s)];
                    s.Direction = SectorDir[aim];
                    s.XVelFrac = ThrowerFrac[aim]; s.XVelInt = ThrowerInt[aim];
                    s.YVelFrac = ThrowerYF2[aim]; s.YVelInt = (sbyte)ThrowerYI2[aim];
                    ApplyFacing(s);
                    s.T490++;
                }
                EightDirMover(s, ctx);
                return;
            }
            if (s.AnimNumber != 0x6E)
            {
                IntegrateYRideSlot(s);
                if ((byte)s.Y >= 0x4C) SetAnim(s, 0x6E);
                return;
            }
            if (s.Flags == 0x50 || s.Flags == 0x10 || s.AnimFrame != 1) return;
            int childIndex = FindFreeSlot(ctx); // $B27F
            if (childIndex >= 0)
            {
                var child = ctx.Objects.Slots[childIndex];
                child.X = (ushort)(s.X + ((s.Direction & 2) != 0 ? -16 : 16));
                child.Y = s.Y;
                SpawnInit(ctx, childIndex, 0x6F);
                child.Behavior = 0x0B;
                child.BehaviorParam = 0x0A;
                int aim = SectorTable[SectorToPlayer(ctx, s)];
                child.Direction = SectorDir[aim];
                child.XVelFrac = AimFrac[aim]; child.XVelInt = AimInt[aim];
                child.YVelFrac = AimYFrac[aim]; child.YVelInt = (sbyte)AimYInt[aim];
            }
            s.T480 = 0x1E;
            s.StateLow++;
            SetAnim(s, 0x6D);
        }

        /// <summary>$B2FC: fires two shots per cycle until hit below six HP, then
        /// sheds its armor, walks, and switches to aimed hops when its HP reaches zero.</summary>
        private static void HoverBomber(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 15)
            {
                case 0:
                    s.T480 = 8; s.StateLow++; s.XVelFrac = 0xE6; s.XVelInt = 0;
                    return;
                case 1:
                    if (s.Health < 6)
                    {
                        s.StateLow++; s.T480 = s.Health; s.Health = 0x80; SetAnim(s, 0x77);
                        return;
                    }
                    if (s.T490 == 2)
                    {
                        if (++s.T480 == 0x3C) s.T490 = 0;
                        return;
                    }
                    FacePlayerApply(ctx, s);
                    if (s.T480 == 0)
                    {
                        HoverBomberBomb(ctx, s); s.T490++; s.T480 = 0x14;
                    }
                    s.T480--;
                    return;
                case 2:
                    if (s.AnimFrame != 0x10 || s.AnimTimer != 2) return;
                    SetAnim(s, 0x78); s.Health = s.T480; s.StateLow++;
                    FacePlayerApply(ctx, s);
                    return;
                case 3:
                    bool landed = FallAndLand(ctx, s, 6, 2);
                    if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0, 2);
                    else WalkLeft(ctx, s, 3, 2);
                    if (landed && ctx.ProbeResult >= 3) s.Direction ^= 3;
                    if (s.Health != 0) return;
                    SetAnim(s, 0x79); s.XVelFrac = 0x80; s.XVelInt = 1;
                    s.BehaviorParam = 0x44; s.StateLow++;
                    return;
                case 4:
                    if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0x44, 2);
                    else WalkLeft(ctx, s, 0x47, 2);
                    if (!FallAndLand(ctx, s, 0x4A, 2)) { SetAnim(s, 0xA7); return; }
                    int roll = RngE5PlusE4(true) & 3; // $B403 BCC falls through with C=1
                    s.YVelFrac = BomberHopFrac[roll]; s.YVelInt = BomberHopInt[roll];
                    FacePlayer(ctx, s); SetAnim(s, 0x79);
                    return;
            }
        }

        private static readonly byte[] BomberHopFrac = { 0xDC, 0x8C, 0xEA, 0x8C };
        private static readonly sbyte[] BomberHopInt = { 3, 5, 7, 5 };

        private static void HoverBomberBomb(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFF4) : 0x0C; // $B47F
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 2)); // $B45F copies Y-high
            SpawnInit(ctx, y, 0x6F);
            t.Behavior = 0x0B;
            t.BehaviorParam = 0x0A;
            t.XVelFrac = 0; t.XVelInt = 2;
        }

        /// <summary>$B483 behavior 42: tower licker — anim $71 tongue at |dx| < $48,
        /// frame 2 → $B521 child (anim $70, behavior $43, param $40); anim $74 hop
        /// cycle ($B4D7) with RNG hops; HP = 1 latch.</summary>
        private static void Licker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.StateLow = 1;
            }
            if (s.AnimNumber == 0x71) { LickerTongue(s, ctx); return; }
            if (s.AnimNumber == 0x74) { LickerHop(s, ctx); return; }
            if (DistX(ctx, s) < 0x48) { SetAnim(s, 0x71); return; }
        }

        private static void LickerTongue(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x02) != 0)
            {
                s.Health = 1;
                SetAnim(s, 0x74);
                return;
            }
            if (s.AnimFrame == 2 && s.AnimTimer == 4)
            {
                FacePlayerApply(ctx, s); // $F81D
                LickerChild(ctx, s);
                s.StateLow++; // $B4C8
            }
        }

        private static void LickerChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = FindFreeSlot(ctx);
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            int off = (s.Direction & 2) != 0 ? unchecked((short)0xFFEE) : 0x12; // $B56C
            t.X = (ushort)((short)(s.X + off));
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 0x14)); // $B548-$B554 copies the page
            SpawnInit(ctx, y, 0x70);
            t.Behavior = 0x43;
            t.BehaviorParam = 0x40;
            t.Health = 0;
        }

        private static void LickerHop(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            bool landed = FallAndLand(ctx, s, 6, 2); // $F2D7($06,$02)
            if ((s.Direction & 1) != 0) WalkRight(ctx, s, 0, 2);
            else WalkLeft(ctx, s, 3, 2);
            if (!landed) return;
            if (ctx.ProbeResult >= 3)
            {
                if (++s.T490 != 4) { s.YVelFrac = 0xDC; s.YVelInt = 3; return; }
                s.Direction ^= 3;
            }
            s.T480 = 1; // $B51B, also reached for a landing with $10 below three
        }

        /// <summary>$B570 behavior 43: hop lobber — hops (RNG pairs $B5EB/$B5EE),
        /// SFX $34 per hop, lob arcs ($F2D7 $06,$02); state 3 = $F5C9 fall.</summary>
        private static void Lobber(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0; s.T480 = 0;
                s.XVelInt = 1;
                s.StateLow = 1;
            }
            if (s.T480 == 3)
            {
                if ((s.StateLow & 0x02) == 0)
                {
                    s.StateLow++; // $B5C1
                    s.YVelFrac = 0x44; s.YVelInt = 3;
                    s.XVelFrac = (byte)0x80; s.XVelInt = 0;
                }
                if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
                ApplyYVelocityDecay(s, ctx.Player.GravityFrac); // $B5E8 JMP $F5C9
                return;
            }
            bool landed = FallAndLand(ctx, s, 6, 2); // $F2D7($06,$02)
            if (landed)
            {
                int i = s.T480 & 3;
                s.YVelFrac = BombHopFrac[i];
                s.YVelInt = (sbyte)BombHopInt[i];
                ctx.Sfx?.Invoke(0x34);
                s.T480++;
            }
            if ((s.Direction & 1) != 0) IntegrateXPos(s); else IntegrateXNeg(s);
        }

        /// <summary>$9822 behavior 46: grab-carry controller. Unlike the other carriers,
        /// State 4 persists, and both the failed approach and grab have their own $C2F9/$18 hooks.</summary>
        private static void GrabbedCarrier(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.T480 = 0;
                s.StateLow++;                                             // $982C INC $04D0,X
            }
            if (ctx.Player.State == 7) return;                            // $9833
            if (ctx.Player.State == 0x0B)                                 // $9839 → $989F
            {
                if (ctx.Player.YVelInt < 0) Carrier46RisingGate(ctx, s);
                else s.StateLow = 0x80;
                return;
            }
            if (s.T480 != 0)                                              // $983E → $9892
            {
                if (ctx.Player.State == 0) { Carrier46Palette11(ctx); return; }
                if (ctx.Player.State == 4) return;                        // $9896 → $98A9 RTS
                if (ctx.Player.State == 1 && ctx.Player.YVelInt >= 0)
                    s.StateLow = 0x80;                                    // $98AA BPL $98A4
                return;
            }
            if (DistX(ctx, s) >= 0x0C) { Carrier46Palette11(ctx); return; } // $9845 → $988E
            if (!PlayerAtOrBelowSlot(ctx, s)) return;                     // $984A BCC ($F919 carry)
            int dy = DistY(ctx, s);
            if (dy >= 0x18) return;                                       // $984E
            if (dy < 0x0C) { Carrier46Palette11(ctx); return; }            // $9852 → $988E
            if (ctx.Player.YVelInt < 0) Carrier46RisingGate(ctx, s);       // $9857 → $9879
            else Carrier46Grab(ctx, s);                                    // $9859 fall-through
        }

        /// <summary>$9859: grab, SFX $2C, palette 4, explicit $18=$FF, then T480++.</summary>
        private static void Carrier46Grab(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (ctx.Player.State == 4) return;
            ctx.Player.State = 4;
            ctx.Sfx?.Invoke(0x2C);
            ctx.LoadBackgroundPalette?.Invoke(4);                          // $986C JSR $C2F9
            ctx.SetPaletteUploadFlag?.Invoke(0xFF);                        // $9871-$9873
            s.T480++;
        }

        /// <summary>$9879: while rising, only Y=$14..$16 and DistX<8 can reach $9859.</summary>
        private static void Carrier46RisingGate(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (!PlayerAtOrBelowSlot(ctx, s)) return;
            int dy = DistY(ctx, s);
            if (dy < 0x14 || dy >= 0x17) return;
            if (DistX(ctx, s) >= 0x08) return;
            Carrier46Grab(ctx, s);
        }

        /// <summary>$98B0: count live anim-$98/T480=1 carriers in slots 15..5;
        /// an active grab or invulnerability suppresses palette $11 and its direct STA $18.</summary>
        private static void Carrier46Palette11(EnemyDispatcher ctx)
        {
            int count = 0;
            for (int y = 0x0F; y >= 0x05; y--)
            {
                var slot = ctx.Objects.Slots[y];
                if (slot.Active && slot.AnimNumber == 0x98 && slot.T480 == 1) count++; // $98B6 tests bit 7 of $04D0
            }
            if (count != 0 && ctx.Player.State == 4) return;
            if (ctx.Player.InvulnFrames != 0) return;
            byte last = ctx.LoadBackgroundPalette?.Invoke(0x11) ?? 0;       // $98D3 JSR $C2F9
            ctx.SetPaletteUploadFlag?.Invoke(last);                         // $98D6 STA $18
        }


        /// <summary>Bank6 $A53E: proximity-armed dropper; $A5BF emits two
        /// behavior-6 children at X±$20, Ylo−2, with directions 6/5.</summary>
        private static void Dropper(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                s.StateLow++;
                s.T480 = 0x1E;
            }
            if ((s.StateLow & 0x02) == 0)
            {
                if (DistX(ctx, s) < 0x30)
                {
                    s.StateLow++;
                    s.BehaviorParam = 0x57;
                    return;
                }
                s.Flags = 0xD8;
                s.BehaviorParam = 0;
                return;
            }
            if (s.AnimNumber != 0x7F)
            {
                FacePlayerApply(ctx, s); // $A576 JSR $F81D
                if (s.Flags == 0x50 || s.Flags == 0x10) return;
                if (s.AnimFrame == 0x23 && s.AnimTimer == 4)
                {
                    for (int child = 1; child >= 0; child--)
                    {
                        int y = FindFreeSlot(ctx);
                        if (y < 0) break;
                        var t = ctx.Objects.Slots[y];
                        t.X = (ushort)(s.X + ((s.Direction & 2) == 0 ? 0x20 : -0x20));
                        // $A5E6 subtracts only from Ylo; row is copied separately.
                        t.Y = (ushort)((s.Y & 0xFF00) | (byte)((byte)s.Y - 2));
                        SpawnInit(ctx, y, 0x80);
                        t.BehaviorParam = 0x0A;
                        t.Direction = (byte)(child == 1 ? 6 : 5);
                        t.StateLow = 0x81;
                        t.Behavior = 0x06;
                        t.YVelFrac = 0x44; t.YVelInt = 3;
                        t.XVelFrac = 0x80; t.XVelInt = 0;
                    }
                    SetAnim(s, 0x7F);
                    return;
                }
            }
            else if (s.AnimFrame == 0x0A && s.AnimTimer == 2) { SetAnim(s, 0x7E); return; }
            if (s.AnimFrame == 0x1C) ctx.Sfx?.Invoke(0x2D);
        }

        // ==================================================================
        // Touch/overlap primitives (used by the dispatcher post-pass too)
        // ==================================================================

        /// <summary>$FB7B enemy→player touch test (CC = touching).</summary>
        internal static bool TouchTest(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            var p = ctx.Player;
            if (p.State == 7 || p.State == 0x0F) return false;
            if ((p.Flags & 0x80) == 0) return false;   // player inactive
            if (!s.Active || (s.Flags & 0x80) == 0) return false;
            if (s.Behavior == 7) return false;
            // $FB9F tests the WHOLE $0570 byte for zero, then masks to 5 bits: an object
            // with $0570=$40 (bit6 flash-path gate, class 0) still has a hitbox.
            if (s.BehaviorParam == 0) return false;
            int cls = s.BehaviorParam & 0x1F;
            int yHalf = TouchYHalf[cls];
            int pAnim = ctx.Objects.Slots[0].AnimNumber;
            if (pAnim == 6 || pAnim == 7) yHalf = (byte)(yHalf - 8);
            int xHalf = TouchXHalf[cls];
            // $FBCB retrieves X-low after subtracting X-high for the sign. $FBD7
            // compares just Y-low, even when the player has crossed a room row.
            int dx = DistX(ctx, s);
            int dy = DistY(ctx, s);
            return dx < xHalf && dy < yHalf;
        }
    }

    /// <summary>
    /// Boss dispatch (bank 1 $8802-$8835) + the seven boss state machines and
    /// their shared framework, ported per docs/enemies_bosses.xhtml section 1.3/1.4/2.
    /// Ids >= $47 route here from EnemyDispatcher. Boss HP accumulates in the
    /// global $EE (universal 16 damage points); $ED is the 30-frame hit
    /// invulnerability; $3B is the death-cinematic timer.
    /// </summary>
    public static class BossBehaviors
    {
        public static byte DamageAccum;   // $EE (universal HP: >= $10 = defeated)
        public static byte InvulnTimer;   // $ED
        public static byte DefeatTimer;   // $3B boss entrance countdown (shared with Player.IntroHoldFlag)
        public static int ProjectileSlot; // $EF (boss slot that owns the hit countdown)

        public static void Reset()
        {
            DamageAccum = InvulnTimer = DefeatTimer = 0;
            ProjectileSlot = 0; // RESET clears RAM $EF; no owner is read while $ED is zero
        }

        /// <summary>$B39E BossTakeProjectileHit: same 1/2/3 damage rule as enemies,
        /// accumulated in $EE; SFX $1D, hit puff, 30-frame invulnerability ($ED).</summary>
        public static bool TakeProjectileHit(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (InvulnTimer != 0) return false;
            if (!ctx.ProjectileOverlapHit(s)) return false;
            ProjectileSlot = System.Array.IndexOf(ctx.Objects.Slots, s); // $B3F2 STX $EF
            var shot = ctx.Objects.Slots[ctx.ProjSlot];
            byte dmg = ctx.ProjectileDamage(shot.AnimNumber);
            ctx.Sfx?.Invoke(0x1D);
            DamageAccum += dmg;
            InvulnTimer = 0x1E;
            if (shot.Behavior != 7 && shot.AnimNumber != 0x17 && shot.AnimNumber != 0x18)
                ctx.SpawnHitPuff(); // $B3D7-$B3EB: persistent clouds/bolts keep travelling
            return true;
        }

        /// <summary>$B36A hit-flash toggle; >= 16 damage → $B315 BossDefeat.</summary>
        public static void HitFlash(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (DamageAccum >= 0x10) { BossDefeat(ctx, s); return; }
            if (InvulnTimer == 0) { s.Flags &= 0xF7; return; }
            if ((InvulnTimer & 4) != 0) s.Flags &= 0xF7; // three LSRs leave original bit 2 in C
            else s.Flags |= 0x08;
            if (ProjectileSlot >= 0 && ctx.Objects.Slots[ProjectileSlot] == s) InvulnTimer--;
        }

        /// <summary>$B315 BossDefeat: sweep slots 15..1 (the $51/$54/$57 cores
        /// persist), retask to behavior $4F, knockback, player state $0F (unless 6/7).</summary>
        public static void BossDefeat(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            for (int i = 15; i >= 1; i--)
            {
                var t = ctx.Objects.Slots[i];
                if (!t.Active) continue;
                t.BehaviorParam = 0;
                if (t.Behavior is 0x51 or 0x54 or 0x57) continue;
                t.Active = false; t.StateLow = t.Behavior = 0; // $B330 keeps flags/animation/coordinates
            }
            s.Behavior = 0x4F;
            s.Active = true; s.StateLow = 0x80;
            ctx.Objects.Slots[0].Active = true; ctx.Objects.Slots[0].StateLow = 0x80;
            s.T480 = 0; s.T490 = 0; s.T4A0 = 0; s.T4B0 = 0;
            ctx.Player.YVelFrac = 0xAB; ctx.Player.YVelInt = -1; // $F607 knockback
            if (ctx.Player.State != 6 && ctx.Player.State != 7) ctx.Player.State = 0x0F;
        }

        /// <summary>$B4BA child-object projectile check: $FAAE finds the projectile covering
        /// the boss (CS = none), behavior $1F is left alone, weak projectiles (anim $14/$16)
        /// are destroyed, others convert to behavior $1F with velocity 3.$80/$80 and SFX $1A.
        /// The scan is the routine's own $FAAE call — a stale ProjSlot from another slot's
        /// pass converted nothing (pilot15 f175).</summary>
        public static void ConvertWeakProjectile(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            if (!ctx.ProjectileOverlapHit(s)) return;                 // $B4BA JSR $FAAE / BCS
            var t = ctx.Objects.Slots[ctx.ProjSlot];
            if (t.Behavior == 0x1F) return;                           // $B509-$B50E
            if (t.AnimNumber is 0x14 or 0x16) { EnemyBehaviors.KillSlot(t); return; } // $B4F6
            t.Direction = t.Direction switch { 1 => 0x0A, 9 => 0x0A, 5 => 0x0A, 2 => 0x09, 0x0A => 0x09, 6 => 0x09, _ => t.Direction }; // $B507
            t.XVelFrac = 0x80; t.YVelFrac = 0x80;                     // $B4D6-$B4DB
            t.XVelInt = 3; t.YVelInt = 3;                             // $B4DE-$B4E3
            t.Behavior = 0x1F;                                        // $B4E6
            t.BehaviorParam = 0;                                      // $B4EB
            ctx.Sfx?.Invoke(0x1A);
        }

        /// <summary>$F893 (ROM bytes at file 0x1F8A3): the anim $F880 hands the boss slot on the
        /// frame $3B reaches 1, indexed by $31. Measured: pilot1 $31=00 → $9A (f165), and
        /// pilot6_wolfduck $31=01 → $6B with anim frame $0A → $00, which proves the $FA6C call.</summary>
        static readonly byte[] BossFightAnims = { 0x9A, 0x6B, 0x4C, 0x4A, 0x50, 0x6F, 0x61 };

        public static void Dispatch(int slot, ObjectSystem.Slot s, byte behavior, EnemyDispatcher ctx)
        {
            // $8836/$88B6: only these seven bodies read $3B ($984E/$99AE/$9DDA/$A166/$A626/
            // $A992/$AFB6), and six of them read it behind their own $04D0&$0F init gate, so
            // the frame that first activates a boss takes the init pass and no decrement.
            if (DefeatTimer != 0 && behavior is 0x4A or 0x51 or 0x54 or 0x57 or 0x5A &&
                (s.StateLow & 0x0F) != 0)
            {
                if (DefeatTimer == 1)                                      // $F880: CMP #$01 branch only
                {
                    ctx.RestorePlayerIdle();                                // $F886 LDA #$00 / $F888 STA $50
                    EnemyBehaviors.SetAnim(s, BossFightAnims[ctx.Player.AreaId]);   // $F88A LDY $31 / $F88C / $F88F JSR $FA6C
                }
                DefeatTimer--;                                              // $9855 DEC $3B
                ctx.Player.IntroHoldFlag = DefeatTimer;
                if (behavior is 0x51 or 0x57 or 0x5A)
                { s.AnimFrame = 0; s.AnimTimer = 0; }                        // $F869: STA $0410,X / $0430,X
                return;
            }
            switch (behavior)
            {
                case 0x47: break;                                   // $8936 RTS
                case 0x48: case 0x6D: case 0x6E: case 0x6F: HopLift(s, ctx); break; // $8989
                case 0x49: Bushroot(s, ctx); break;                 // $A5F7
                case 0x4A: Moliarty(s, ctx); break;                 // $A12C
                case 0x4B: TeleportShooter(s, ctx); break;          // $A846
                case 0x4C: case 0x4D: case 0x4E: FlameThrower(s, ctx); break; // $A4BD/$A4B3
                case 0x4F: DefeatPop(s, ctx); break;                // $B3F8
                case 0x50: QuackerjackCore(s, ctx); break;          // $9736
                case 0x51: QuackerjackBall(s, ctx); break;          // $9836
                case 0x52: QuackerjackChild(s, ctx); break;         // $97E6
                case 0x53: WolfduckController(s, ctx); break;       // $9D4C
                case 0x54: Wolfduck(s, ctx); break;                 // $9971
                case 0x55: WolfduckChild(s, ctx); break;            // $9BEC
                case 0x56: case 0x65: case 0x67: MovingPlatform(s, ctx); break; // $8CE6
                case 0x57: Liquidator(s, ctx); break;               // $9DA7
                case 0x58: case 0x59: Geyser(s, ctx); break;        // $9FDE/$A05A
                case 0x5A: Megavolt(s, ctx); break;                 // $A977
                case 0x5B: MegavoltShotA(s, ctx); break;            // $AC90
                case 0x5C: MegavoltShotB(s, ctx); break;            // $ACF2
                case 0x5D: BonusTarget(s, ctx); break;              // $94E2
                case 0x5E: BonusController(s, ctx); break;          // $9350
                case 0x5F: case 0x60: SteelbeakMinion(s, ctx); break; // $AF91
                case 0x61: SteelbeakBarrier(s, ctx); break;         // $B1D4
                case 0x62: Steelbeak(s, ctx); break;                // $AD6F
                case 0x63:
                    if (EnemyBehaviors.DistX(ctx, s) < 0x18 && EnemyBehaviors.DistY(ctx, s) < 0x10)
                        ctx.Player.WallBlocked = 0xFF;              // $933D-$934F
                    break;
                case 0x64: SteelbeakFlame(s, ctx); break;           // $AD23
                case 0x66: BallChildWalker(s, ctx); break;          // $8937
                case 0x68: DescendingPlatform(s, ctx); break;       // $8E7A
                case 0x69: BonusBasket(s, ctx); break;              // $9694
                case 0x6A: case 0x6B: EnemyBehaviors.Flinger(s, ctx); break; // $90C5
                case 0x6C: SwingerChild(s, ctx); break;             // $923E
                case 0x70: case 0x71: case 0x72: case 0x73:
                case 0x74: case 0x75: case 0x76: case 0x77:
                case 0x78: case 0x79: case 0x7A: case 0x7B:
                case 0x7C: case 0x7D: BonusDoor(s, ctx); break;     // $96C9
                case 0x7E: DroidSmashChild(s, ctx); break;            // $9083
                case 0x7F: CageDroid(s, ctx); break;                // $8F71
                default: break;
            }
        }

        // ---- shared minor boss helpers ----

        /// <summary>$8989 hanging switches. Grabbing a switch pulls it down eight pixels
        /// over sixteen updates; full travel releases the associated rolling ball.</summary>
        private static void HopLift(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.YVelInt = 0; s.YVelFrac = 0x80;
                s.T490 = 0x10;
                s.StateLow++;
                s.T4B0 = (byte)s.Y;
            }
            var p = ctx.Player;
            if (s.Behavior == 0x6E || p.State == 7) return; // $8C04 / $89C7
            bool firstSwitch = s.Behavior == 0x48;
            if (p.State != 0x0B && s.T480 != 0)
            {
                if ((s.StateLow & 2) == 0)
                {
                    if (s.T490 == 0)
                    {
                        s.StateLow++;
                        ReleaseSwitchBall(ctx, s);
                        return;
                    }
                    EnemyBehaviors.IntegrateYRideSlot(s);
                    int fraction = p.YFrac + 0x80;
                    p.YFrac = (byte)fraction;
                    p.Y = (ushort)((p.Y & 0xFF00) | (byte)(p.Y + (fraction >> 8)));
                    s.T490--;
                    return;
                }
                if (p.State == 4 || (!firstSwitch && p.State == 0)) return;
                if (p.State is 0 or 1 or 2 or 6 || p.YVelInt >= 0)
                {
                    ResetHangingSwitch(s);
                    return;
                }
            }
            else if (p.State == 0x0B && p.YVelInt >= 0)
            {
                ResetHangingSwitch(s);
                return;
            }
            int dy = (byte)p.Y - (byte)s.Y; // $F919 carry requires player Y-low >= switch Y-low
            int dx = EnemyBehaviors.DistX(ctx, s);
            if (p.YVelInt < 0)
            {
                if (firstSwitch && (p.Y >> 8) != (s.Y >> 8)) return;
                if (dx >= 8 || dy < (firstSwitch ? 15 : 14) || dy >= (s.Behavior == 0x6F ? 18 : 20)) return;
            }
            else if (dx >= 12 || dy < 12 || dy >= 20) return;
            if (p.State == 4) return;
            p.State = 4;
            ctx.Sfx?.Invoke(0x12);
            s.T480++;
        }

        private static void ResetHangingSwitch(ObjectSystem.Slot s)
        {
            s.Y = (ushort)((s.Y & 0xFF00) | s.T4B0);
            s.StateLow = 0; s.T480 = 0;
        }

        private static void ReleaseSwitchBall(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            byte tag = s.Behavior == 0x48 ? (byte)0x80 : s.Behavior == 0x6D ? (byte)0x81 : (byte)0x83;
            int count = 0;
            for (int i = 15; i >= 5; i--)
                if (ctx.Objects.Slots[i].Active && ctx.Objects.Slots[i].PlacementIndex == tag) count++;
            s.T4A0 = count == 1 ? (byte)0xFF : (byte)0; // $8B07 checks for exactly one
            if (s.T4A0 != 0) return;
            int index = EnemyBehaviors.FindFreeSlot(ctx);
            if (index < 0) return;
            var ball = ctx.Objects.Slots[index];
            ball.X = tag == 0x80 ? (ushort)(s.X + 0x1C) :
                (ushort)((s.X & 0xFF00) | (byte)(s.X - (tag == 0x81 ? 0x44 : 8)));
            ball.Y = (ushort)((s.Y & 0xFF00) | (tag == 0x80 ? 0x78 : tag == 0x81 ? 0xC8 : 0xA7));
            EnemyBehaviors.SpawnInit(ctx, index, 0x33);
            ball.Flags = 0xF0; ball.Behavior = 0x66; ball.BehaviorParam = 0x8E;
            ball.XVelFrac = 0; ball.Health = 0; ball.XVelInt = 1;
            ball.PlacementIndex = tag;
        }

        /// <summary>$B3F8 defeat pop: rise $44/$03, flags $D0, SFX $1E; at Y >= $E0 →
        /// player state $15.</summary>
        private static void DefeatPop(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            ctx.Objects.Slots[0].AnimFrame = ctx.Objects.Slots[0].AnimTimer = 0;
            s.BehaviorParam = s.AnimFrame = s.AnimTimer = 0;
            if ((s.StateLow & 15) == 0)
            {
                s.XVelInt = 0; s.XVelFrac = 0x80;
                s.YVelFrac = 0x44; s.YVelInt = 3; s.Flags = 0xD0;
                ctx.Sfx?.Invoke(0x1E); s.StateLow++;
            }
            if ((s.Direction & 1) != 0) { s.Flags |= 0x40; EnemyBehaviors.IntegrateXPos(s); }
            else { s.Flags &= 0xBF; EnemyBehaviors.IntegrateXNeg(s); }
            EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac);
            if ((byte)s.Y >= 0xE0) ctx.Player.State = 0x15;
        }

        /// <summary>
        /// Bank 1 $8CE6 behaviors $56, $65, $67: moving floating sewer platform.
        /// Travels at 0.50 px/f (XVelFrac = 0x80), reverses on wall contact,
        /// and carries the player (+0.80 X subpixels/frame) when standing on it.
        /// </summary>
        private static void MovingPlatform(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $8CF9 Init
                    s.XVelInt = 0;
                    s.T480 = 0;
                    s.XVelFrac = 0x80;
                    s.Direction = (byte)(s.Behavior == 0x56 ? 2 : 1);
                    s.StateLow++;
                    break;

                case 1: // $8D1A Wait for player proximity
                    if ((s.X >> 8) == (ctx.Player.X >> 8))
                    {
                        if (EnemyBehaviors.DistY(ctx, s) < 0x15 && EnemyBehaviors.DistX(ctx, s) < 0x10)
                        {
                            s.StateLow++;
                        }
                    }
                    break;

                default: // $8D34 Active moving platform
                {
                    bool dirLeft = s.Direction == 2;
                    byte hit = dirLeft ? EnemyBehaviors.WalkLeft(ctx, s, 0x5F, 2) : EnemyBehaviors.WalkRight(ctx, s, 0x5C, 2);
                    if (hit != 0)
                    {
                        s.Direction ^= 3; // toggle direction between 1 and 2
                        if (s.T480 != 0 && s.Direction == 2)
                        {
                            ctx.Player.X++;
                        }
                    }
                    s.T480 = 0;

                    // Check player on/near platform ($8D72)
                    if ((s.Y >> 8) == (ctx.Player.Y >> 8) && EnemyBehaviors.DistY(ctx, s) < 0x15 && EnemyBehaviors.DistX(ctx, s) < 0x10)
                    {
                        if (ctx.Player.State == 0x0E && EnemyBehaviors.DistY(ctx, s) < 0x10)
                        {
                            ctx.Player.State = 1;
                            ctx.Player.CutVelocity();
                            s.BehaviorParam = 0;
                        }
                        else if (ctx.Player.YVelInt >= 0)
                        {
                            s.BehaviorParam = 0x8E;
                        }

                        // Check supported player states: 0, 2, 3, 6, 0x0E
                        byte pst = ctx.Player.State;
                        if (pst == 0 || pst == 2 || pst == 3 || pst == 6 || pst == 0x0E)
                        {
                            s.T480 = 1;
                            if (s.Direction == 2)
                            {
                                // Carry left ($8E13)
                                int xf = ctx.Player.XFrac - 0x80;
                                ctx.Player.XFrac = (byte)xf;
                                if (xf < 0) ctx.Player.X--;
                                byte pwall = ctx.Player.ProbeSide(false);
                                if (pwall >= 4 && ctx.Player.InvulnFrames == 0) ctx.Player.HurtByTile(); // $8E47
                                if (pwall >= 3) ctx.Player.SnapX(false);
                            }
                            else
                            {
                                // Carry right ($8DD0)
                                int xf = ctx.Player.XFrac + 0x80;
                                ctx.Player.XFrac = (byte)xf;
                                if (xf >= 0x100) ctx.Player.X++;
                                byte pwall = ctx.Player.ProbeSide(true);
                                if (pwall >= 4 && ctx.Player.InvulnFrames == 0) ctx.Player.HurtByTile(); // $8E04
                                if (pwall >= 3) ctx.Player.SnapX(true);
                            }
                        }
                    }
                    break;
                }
            }
        }

        /// <summary>$8937 switch ball: roll right, stop for 60 updates, then roll left at half speed.</summary>
        private static void BallChildWalker(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.T480 = 0x1E; s.T490 = 0x3C; s.StateLow++;
            }
            if ((s.StateLow & 2) != 0)
            {
                if (s.T480 == 0) { EnemyBehaviors.KillSlot(s); return; }
                EnemyBehaviors.IntegrateXNeg(s);
                s.T480--;
            }
            else if (s.T480 != 0)
            {
                EnemyBehaviors.IntegrateXPos(s);
                s.T480--;
            }
            else if (s.T490 != 0) s.T490--;
            else
            {
                s.StateLow++; s.XVelFrac = 0x80; s.XVelInt = 0; s.T480 = 0x3C;
            }
        }

        /// <summary>$8E7A: the platform waits, sinks half a pixel per update and
        /// respawns at the top of its page after crossing $E8.</summary>
        private static void DescendingPlatform(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.StateLow++;
                s.T480 = 0; s.T490 = 0x1E;
                s.YVelInt = 0; s.YVelFrac = 0x80;
            }
            if (s.T480 == 0)
            {
                if (s.T490 == 0) s.T480++;
                s.T490--;
                return;
            }
            var player = ctx.Player;
            if (EnemyBehaviors.DistY(ctx, s) < 0x19 && EnemyBehaviors.DistX(ctx, s) < 0x13)
            {
                if (player.ProbeFloor() >= 3) player.SnapFeetUpToRow();
                else
                {
                    int fraction = player.YFrac + (player.State == 3 ? 0x80 : 0);
                    player.YFrac = (byte)fraction;
                    int y = player.Y + (fraction >> 8) + (player.State == 3 ? 0 : 1);
                    if ((y & 0xFF) >= 0xF0) y += 0x10;
                    player.Y = (ushort)y;
                }
            }
            EnemyBehaviors.IntegrateYRideSlot(s);
            if ((s.Y & 0xFF) < 0xE8) return;
            if (player.State == 3) player.State = 0;
            int slot = ctx.FindFreeSlot();                             // $8F3A before removing parent
            if (slot >= 0)
            {
                var child = ctx.Objects.Slots[slot];
                child.X = s.X;
                child.Y = (ushort)((s.Y & 0xFF00) | 8);
                EnemyBehaviors.SpawnInit(ctx, slot, 0x33);
                child.Behavior = 0x68;
                child.PlacementIndex = s.PlacementIndex;
                child.BehaviorParam = 0x8E;
                child.Health = 0;
            }
            EnemyBehaviors.KillSlot(s);
        }

        private static void BonusBasket(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                if (ctx.Player.State == 0) { s.T4A0 = 0; s.StateLow++; }
                return;
            }
            byte pressed = ctx.Player.PressedThisFrame;
            if ((pressed & 2) != 0) { s.Direction = 1; EnemyBehaviors.ApplyFacing(s); }
            if ((pressed & 1) != 0) { s.Direction = 2; EnemyBehaviors.ApplyFacing(s); }
            s.X = (ushort)((s.X & 0xFF00) | (byte)ctx.Player.X);
        }

        private static void SwingerChild(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            EnemyBehaviors.Dispatch(0, s, 0x0B, ctx); // shares the 8-dir mover
        }

        /// <summary>$9083: the droid's smash child. One-pixel-per-frame X lobe at 1.$00
        /// plus the $F2D7($28,$01) arc; the first non-zero probe ($10) turns it into the
        /// impact sprite (anim $14) and hands the slot to behavior $00.</summary>
        private static void DroidSmashChild(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                              // $9083 AND #$0F / BNE $909F
            {
                s.XVelFrac = 0x00;                                     // $908A STA $0530,X (A is the 0)
                s.YVelFrac = 0x6E;   s.YVelInt = 1;                    // $908D-$9094
                s.XVelInt = 1;                                         // $9097
                s.StateLow++;                                          // $909C INC $04D0,X
            }
            if ((s.Direction & 1) != 0) EnemyBehaviors.IntegrateXPos(s); // $909F/$90A6
            else EnemyBehaviors.IntegrateXNeg(s);                        // $90AC
            EnemyBehaviors.FallAndLand(ctx, s, 0x28, 1);               // $90AF JSR $F2D7($28,$01)
            if (ctx.ProbeResult == 0) return;                          // $90B6 LDA $10 / BEQ $90C4
            EnemyBehaviors.SetAnim(s, 0x14);                           // $90BA JSR $FA6C
            s.Behavior = 0;                                            // $90BF STA $04E0,X
        }

        /// <summary>bank1 $8F71 behavior $7F: the city cage droid. Init ($0490=0, X vel
        /// 0.$92, Y vel 1.$62, $0480=$3C, state++) falls through into the mover, so the
        /// spawn frame already takes one step. Anim A4 ($8FF5) walks with the X service
        /// picked by dir bit0 and reverses Y on $0490 bit0, which flips — with the switch
        /// to the A5 attack anim — every time $0480 counts down and reloads to $3D.</summary>
        private static void CageDroid(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                              // $8F71 AND #$0F / BNE $8FA6
            {
                s.T490 = 0;      s.XVelInt = 0;                        // $8F78/$8F7B (A is the 0)
                s.YVelFrac = 0x62; s.YVelInt = 1;                      // $8F7E-$8F85
                s.XVelFrac = 0x92;                                     // $8F88 STA $0530,X
                s.StateLow++;                                          // $8F8D INC $04D0,X
                s.T480 = 0x3C;                                         // $8F90 STA $0480,X
            }
            // $8F95-$8FA3 is NOT modelled: on the init frame it despawns a placement whose
            // type byte ($32),Y with Y=$22 the spawner cursor) is $27 while $2F == 2, i.e. a
            // droid picked up on the reverse scroll pass. Modelling it needs the $22 cursor
            // read, which the port's spawner does not keep; this route spawns our droid on a
            // forward pass, where the original reaches $8FA6 exactly as the code below does.
            if ((ctx.ReadFrameParity() & 3) == 0) ctx.Sfx?.Invoke(0x2A);  // $8FA6 LDA $95 / AND #$03 / $8FAC
            if (s.AnimNumber != 0xA5 && s.AnimNumber != 0xA4) EnemyBehaviors.SetAnim(s, 0xA5); // $8FBF
            if (s.AnimNumber == 0xA5) { DroidAttack(s, ctx); return; } // $8FB6 BEQ $8FC1
            DroidHover(s, ctx);                                        // $8FBA BEQ $8FF5
        }

        /// <summary>$8FC1 attack anim. The dead/hurt flag values $50 and $10 freeze it.
        /// Frame $10 with timer $2 faces the player, throws the $7E child and restores the
        /// direction saved in $00; frame $15 goes back to the A4 hover.</summary>
        private static void DroidAttack(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.Flags == 0x50 || s.Flags == 0x10) return;            // $8FC4/$8FC8
            if (s.AnimFrame == 0x10)
            {
                if (s.AnimTimer == 0x02)
                {
                    EnemyBehaviors.FacePlayerApply(ctx, s);            // $8FDF JSR $F81D
                    SpawnDroidChild(s, ctx);                           // $8FE2 JSR $9039
                    // $8FE5/$8FE7 restore $00 into $0580,X — but $8FDA's save of the real
                    // direction was overwritten by $F808 ($810 STA $00), which leaves the
                    // bit6 value there: dir 2 → $00=00, dir 1 → $00=$40. So the droid keeps
                    // the child's facing only in that clobbered form.
                    s.Direction = (byte)((s.Direction & 1) << 6);
                    return;                                            // $8FEA
                }
                // $8FEB is reached from $8FD1 with A = $0410 but from $8FD8 with A = $0430,
                // so the CMP #$15 that decides the return to A4 tests the TIMER here.
                if (s.AnimTimer == 0x15) EnemyBehaviors.SetAnim(s, 0xA4);
                return;
            }
            if (s.AnimFrame == 0x15) EnemyBehaviors.SetAnim(s, 0xA4);  // $8FEB-$8FF1
        }

        /// <summary>$8FF5 hover path. dir bit0 selects the X service — set → $F4FD and
        /// $F24B (bit6 on), clear → $F51B and $F2A6 (bit6 off) — and $0490 bit0 then jumps
        /// to $F539 (add) or $F55E (sub). $900C still runs on the reload frame.</summary>
        private static void DroidHover(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T480 == 0)                                           // $8FF5 BNE $900C
            {
                s.T480 = 0x3D;                                         // $8FFA
                s.T490 ^= 1;                                           // $8FFF EOR #$01
                EnemyBehaviors.SetAnim(s, 0xA5);                       // $9007 JSR $FA6C
            }
            s.T480--;                                                  // $900C DEC $0480,X
            if ((s.Direction & 1) != 0)                                // $900F AND #$01 / BEQ $9029
            {
                EnemyBehaviors.IntegrateXPos(s);                       // $9016 JSR $F4FD
                s.Flags |= 0x40;                                       // $9019 JSR $F24B
            }
            else
            {
                EnemyBehaviors.IntegrateXNeg(s);                       // $9029 JSR $F51B
                s.Flags = (byte)(s.Flags & ~0x40);                     // $902C JSR $F2A6
            }
            // $901C/$902F re-read $0490 after the X move, so the reload above already
            // reversed this frame's vertical step.
            if ((s.T490 & 1) != 0) EnemyBehaviors.IntegrateYRising(s); // $9026 JMP $F55E
            else EnemyBehaviors.IntegrateYRideSlot(s);                 // $9023/$9036 JMP $F539
        }

        /// <summary>$9039: throws a smash child into a free slot ($FA4C, none → RTS).
        /// It copies the droid's direction, sits 12 px ahead of it in the direction bit1
        /// says ($907F table: dir&2 → −$0C, else +$0C) four pixels lower — the low byte
        /// add carries nothing into $0520, which is copied as is — and becomes anim $A6,
        /// behavior $7E, param $0A through the $FA84 init.</summary>
        private static void SpawnDroidChild(ObjectSystem.Slot droid, EnemyDispatcher ctx)
        {
            int y = EnemyBehaviors.FindFreeSlot(ctx);                  // $9039 JSR $FA4C / BCS $907E
            if (y < 0) return;
            var c = ctx.Objects.Slots[y];
            c.Direction = droid.Direction;                             // $9040/$9043
            c.X = (ushort)(droid.X + ((droid.Direction & 2) != 0 ? -12 : 12)); // $9049-$905D
            c.Y = (ushort)((droid.Y & 0xFF00) | (((droid.Y & 0xFF) + 4) & 0xFF)); // $9060-$906C
            EnemyBehaviors.SpawnInit(ctx, y, 0xA6);                    // $906F JSR $FA84
            c.Behavior = 0x7E;                                         // $9074 STA $04E0,Y
            c.BehaviorParam = 0x0A;                                    // $9079 STA $0570,Y
        }

        // ---- 2.1 Quackerjack (mission 0) ----

        /// <summary>$9736 Quackerjack core (bank 1): the init pass writes $0530=#$00 $0540=#$01
        /// $0480=#$2D $0490=#$78 and INC $04D0,X; every later frame is the shared $0490 countdown,
        /// which RTS-es while $0490 != 0. Only at $0490 == 0 does the core act: phase bit1 goes to
        /// $9789, otherwise $F928 (|player-core|) below #$0C throws the ball child ($9769/$97B0) and
        /// sets phase bit1, otherwise the core walks by $0580&1 through $F4FD/$F51B and $F808.</summary>
        private static void QuackerjackCore(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $9736 LDA $04D0,X / AND #$0F / BNE $9752
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0x00;   // $973D STA $0530,X (A is 0 here)
                s.XVelInt = 0x01;    // $9740 LDA #$01 / $9742 STA $0540,X
                s.T480 = 0x2D;       // $9745 LDA #$2D / $9747 STA $0480,X
                s.T490 = 0x78;       // $974A LDA #$78 / $974C STA $0490,X
                s.StateLow++;        // $974F INC $04D0,X
            }
            // $9752 LDA $0490,X / BEQ $975B / DEC $0490,X / RTS
            if (s.T490 != 0) { s.T490--; return; }
            // $975B LDA $04D0,X / AND #$02 / BNE $9789
            if ((s.StateLow & 0x02) != 0) { CoreThrowPhase(s, ctx); return; }
            // $9762 JSR $F928 / CMP #$0C / BCS $9775: within 12 px of the player the core throws.
            // Measured in tmp_boss_pilot1: the throw fires on f242 and the ROM activates slot 0D.
            if (EnemyBehaviors.DistX(ctx, s) < 0x0C)
            {
                EnemyBehaviors.SetAnim(s, 0x93);   // $9769 LDA #$93 / $976B JSR $FA6C
                ThrowBallChild(ctx, s);            // $976E JSR $97B0
                s.StateLow++;                      // $9771 INC $04D0,X → phase bit1
                return;                            // $9774 RTS
            }
            // $9775 LDA $0580,X / AND #$01: $F4FD adds ($0540.$0530), $F51B subtracts it.
            if ((s.Direction & 1) != 0) EnemyBehaviors.IntegrateXPos(s);
            else EnemyBehaviors.IntegrateXNeg(s);
            // $9785 JSR $F808: bit6 of $0400,X takes bit0 of $0580,X (the incoming carry never
            // reaches bit6 through AND #$40, so a single mask/merge reproduces it exactly).
            s.Flags = (byte)((s.Flags & ~0x40) | ((s.Direction & 1) << 6));
        }

        /// <summary>$9789 core phase 2: anim $93 with timer #$08 converts to $92, then $0480 counts
        /// a #$2E-frame cadence. On reaching 0 the core drops back to phase 1 ($97A6 DEC $04D0,X)
        /// and $F81D re-faces the player; $97AC then runs for every path, including that one, so
        /// the freshly written #$2E is decremented in the same frame.</summary>
        private static void CoreThrowPhase(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.AnimNumber == 0x93 && s.AnimTimer == 0x08)   // $9789-$9795
                EnemyBehaviors.SetAnim(s, 0x92);               // $9797/$9799 JSR $FA6C
            if (s.T480 == 0)                                   // $979C/$979F BNE $97AC
            {
                s.T480 = 0x2E;                                 // $97A1/$97A3
                s.StateLow--;                                  // $97A6 DEC $04D0,X
                EnemyBehaviors.FacePlayerApply(ctx, s);                  // $97A9 JSR $F81D
            }
            s.T480--;                                          // $97AC DEC $0480,X
        }

        /// <summary>$97B0 the core's throw service: a free slot ($FA4C, carry = none → $97E5 RTS)
        /// takes the core's $0580/$04F0/$0500, its row minus $0C in the low byte only ($0520 is
        /// copied unchanged), anim $47 through $FA84 — which also writes $04D0=#$80 and
        /// $0400=#$90 — behaviour $52 and $0570=#$0A.</summary>
        private static void ThrowBallChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = EnemyBehaviors.FindFreeSlot(ctx);              // $97B0 JSR $FA4C / $97B3 BCS $97E5
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;                             // $97B5/$97B8
            t.X = s.X;                                             // $97BB..$97C4
            t.Y = (ushort)((s.Y & 0xFF00) | (byte)((byte)s.Y - 0x0C)); // $97C7-$97CD, 8-bit only
            EnemyBehaviors.SpawnInit(ctx, y, 0x47);                // $97D6/$97D8 JSR $FA84
            t.Behavior = 0x52;                                     // $97DB/$97DD
            t.BehaviorParam = 0x0A;                                // $97E0/$97E2
        }

        /// <summary>$9836 Quackerjack ball: destroyable (HP 0); bounces with RNG
        /// pairs ($9959/$9961/$9969), jump $F2D7 vel $28, probe $56/2 + floor snap.</summary>
        private static void QuackerjackBall(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            // $9836 LDA $04D0,X / AND #$0F / BNE $984E: on the frame that takes the slot from
            // $80 to $81 only the init pass runs and $984D RTS-es, so no body and no physics.
            if ((s.StateLow & 0x0F) == 0)
            {
                s.XVelFrac = 0x80;   // $983D LDA #$80 / $983F STA $0530,X  (frac: $F51B reads $0540.$0530)
                s.XVelInt = 0x01;    // $9842 LDA #$01 / $9844 STA $0540,X  (integer) -> 1.502 px/frame
                s.StateLow++;       // $9847 INC $04D0,X
                if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges(); // $984A
                return;             // $984D RTS
            }
            // $985B JSR $B36A — the boss hit-flash service ($ED/$EE/$EF globals). In pilot1 they
            // stay 0 from f150 to f600, so the only effect the capture constrains is the $B395
            // bit3 clear, which BossBehaviors.HitFlash does not model yet (G85.1).
            EnemyBehaviors.HitFlashShared(ctx, s);
            if (s.Behavior == 0x4F) return;      // $985E CMP #$4F → $984D RTS (the defeated body)
            TakeProjectileHit(ctx, s);           // $9865 JSR $B39E — the ROM ignores the carry
            if ((s.StateLow & 0x02) != 0)        // $9868 AND #$02 / D0 → JMP $98F6
            {
                BallBounce(s, ctx);
                return;
            }

            // $9872 the patrol: $0580 bit0 is the direction, mirrored into $0400 bit6 by
            // $F24B/$F2A6, and the step is the 8.8 X velocity (1.$80 = 1.502 px/frame).
            // Measured slot 0E: X F0→EE→ED→EB… with $0470 alternating 00/80, turning at $16/$E8.
            if ((s.Direction & 1) != 0)
            {
                s.Flags |= 0x40;                            // $9879 JSR $F24B
                EnemyBehaviors.IntegrateXPos(s);            // $987C JSR $F4FD
                if ((byte)s.X >= 0xE8) s.Direction ^= 3;    // $9882 CMP #$E8 / BCC $989E, else $9896
            }
            else
            {
                s.Flags = (byte)(s.Flags & ~0x40);          // $9889 JSR $F2A6
                EnemyBehaviors.IntegrateXNeg(s);            // $988C JSR $F51B
                if ((byte)s.X < 0x18) s.Direction ^= 3;     // $9892 CMP #$18 / BCS $989E, else $9896
            }
            BallRowTrigger(s, ctx);                         // $989E, also reached by fall-through
        }

        // $9959/$9961/$9969 (prg_bank1 bytes at 0x1959/0x1961/0x1969): the three launch tables
        // indexed by ($E4+$E5)&$07 for a ball that meets the player off the $D0/$50 rows.
        static readonly byte[] BallKickFrac = { 0x8E, 0xAB, 0x8E, 0xAB, 0x8E, 0xAB, 0x8E, 0xAB };
        static readonly byte[] BallKickInt = { 0x06, 0xFF, 0x06, 0xFF, 0x06, 0xFF, 0x06, 0xFF };
        static readonly byte[] BallKickMode = { 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF };

        /// <summary>$989E: the ball leaves its patrol only when its own row + 4 equals the
        /// player's row; $04D0 then goes to phase 2, $04B0 counts 15 frames and anim $99 shows.
        /// The launch velocity is picked by row: $D0 → +6.$8E with $0480=0, $50 → the $F5FC cut
        /// with $0480=$FF, anything else → the three tables above. pilot1 never matches
        /// ($051E=$D0 vs $0510=$54), so this block is transcription and is not covered by the
        /// f150..f600 comparison.</summary>
        private static void BallRowTrigger(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((byte)((byte)s.Y + 4) != (byte)ctx.Player.Y) return;   // $989E-$98A7 BNE $98F5
            s.StateLow++;                                              // $98A9 INC $04D0,X
            s.T4B0 = 0x0F;                                             // $98AC STA $04B0,X
            EnemyBehaviors.SetAnim(s, 0x99);                           // $98B1 JSR $FA6C
            byte row = (byte)s.Y;                                      // $98B6 LDA $0510,X
            if (row == 0xD0)
            {
                s.YVelFrac = 0x8E; s.YVelInt = 0x06; s.T480 = 0x00;    // $98BD-$98C9
                return;
            }
            if (row == 0x50)
            {
                EnemyBehaviors.CutVelocity(s);                         // $98CD JSR $F5FC
                s.T480 = 0xFF;                                         // $98D6
                return;
            }
            int i = EnemyBehaviors.RngE5Mask7(row >= 0x50);           // $98DA ADC keeps carry from CMP #$50
            s.YVelFrac = BallKickFrac[i];                              // $98E3/$98E6 ← $9959
            s.YVelInt = (sbyte)BallKickInt[i];                         // $98E9/$98EC ← $9961
            s.T480 = BallKickMode[i];                                  // $98EF/$98F2 ← $9969
        }

        /// <summary>$98F6 phase 2: $04B0 counts down first, then anim $AB and the vertical arc.
        /// $0480 selects the branch: 0 → $F5C9 integrate+decay, landing once the velocity turns
        /// negative; non-zero → $F5A4+$F5DA until the integer part drops below $FC. Both tails
        /// probe $EB52 at ($56,$02), snap with $EDD2, show anim $9A and DEC $04D0 back into the
        /// patrol (only the $992C tail clears $0480). Unexecuted in pilot1.</summary>
        private static void BallBounce(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T4B0 != 0) { s.T4B0--; return; }                       // $98F6-$98FE
            EnemyBehaviors.SetAnim(s, 0xAB);                             // $98FF/$9901 JSR $FA6C
            if (s.T480 != 0)                                             // $9904 BNE $992C
            {
                EnemyBehaviors.IntegrateYSub(s);                         // $992C JSR $F5A4
                EnemyBehaviors.ApplyGravity(s, ctx.Player.GravityFrac);  // $992E JSR $F5DA
                if ((byte)s.YVelInt >= 0xFC) return;                     // $9935 CMP #$FC / BCS $98F5
                if (EnemyBehaviors.Probe(ctx, s, 0x56, 2) == 0) return;  // $9939-$9946 JSR $EB52
                EnemyBehaviors.SnapToFloor(ctx, s);                      // $9948 JSR $EDD2
                EnemyBehaviors.SetAnim(s, 0x9A);                         // $994B JSR $FA6C
                s.StateLow--;                                            // $9950 DEC $04D0,X
                s.T480 = 0;                                              // $9953 STA $0480,X
                return;
            }
            EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac); // $9909 JSR $F5C9
            if (s.YVelInt >= 0) return;                                  // $990F BPL $98F5
            if (EnemyBehaviors.Probe(ctx, s, 0x56, 2) == 0) return;      // $9911-$991E JSR $EB52
            EnemyBehaviors.SnapToFloor(ctx, s);                          // $9920 JSR $EDD2
            EnemyBehaviors.SetAnim(s, 0x9A);                             // $9923 JSR $FA6C
            s.StateLow--;                                                // $9928 DEC $04D0,X
        }

        /// <summary>$97E6 Quackerjack ball child: on its first frame it takes the arc velocity
        /// ($0560.$0550 = $01.2E rising, $0540.$0530 = $01.00), then walks horizontally by
        /// $0580&1 through $F4FD/$F51B while $F5C9 integrates and decays the arc. Once the integer
        /// velocity turns negative and equals $FC it flips to phase bit1, which routes every later
        /// frame to $F539.</summary>
        private static void QuackerjackChild(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                        // $97E6-$97EB
            {
                s.XVelFrac = 0x00;                               // $97ED (A = 0 from the AND #$0F)
                s.YVelFrac = 0x2E;                               // $97F0/$97F2
                s.YVelInt = 0x01;                                // $97F5/$97F7
                s.XVelInt = 0x01;                                // $97FA/$97FC
                s.StateLow++;                                    // $97FF INC $04D0,X, falls through
            }
            if ((s.StateLow & 0x02) != 0)                        // $9802/$9807 BNE $9833
            {
                EnemyBehaviors.IntegrateYRideSlot(s);            // $9833 JMP $F539
                return;
            }
            if ((s.Direction & 1) != 0) EnemyBehaviors.IntegrateXPos(s); // $9809-$9810
            else EnemyBehaviors.IntegrateXNeg(s);                        // $9816 JSR $F51B
            EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac); // $9819 JSR $F5C9
            if (s.YVelInt >= 0) return;                          // $981C BPL $9832
            if ((byte)s.YVelInt != 0xFC) return;                 // $9821 CMP #$FC / BNE $9832
            s.StateLow++;                                        // $9825 INC $04D0,X
            s.YVelFrac = 0x00;                                   // $9828/$982A
            s.YVelInt = 0x02;                                    // $982D/$982F
        }

        // ---- 2.2 Wolfduck (mission 1 arena + boss) ----

        /// <summary>$9A1F / $9A2F: the frame-$0D RNG picks throw ($82, anim $68) or
        /// charge ($84, anim $6C) with the same $82/$84 ↔ $68/$6C pairing.</summary>
        static readonly byte[] WolfNextState =   // $9A1F
        {
            0x82,0x82,0x84,0x84,0x82,0x82,0x84,0x84,
            0x82,0x82,0x84,0x84,0x82,0x82,0x84,0x84
        };
        static readonly byte[] WolfNextAnim =    // $9A2F
        {
            0x68,0x68,0x6C,0x6C,0x68,0x68,0x6C,0x6C,
            0x68,0x68,0x6C,0x6C,0x68,0x68,0x6C,0x6C
        };

        /// <summary>$9D4C Wolfduck controller: init ($0530=0 $0540=1 $0480=$B4 $0490=$78),
        /// then $0490 freezes the slot for 120 frames; state 1 slides the LOW byte of X down
        /// by $0540.$0530 (only $04F0 is written, $0500 never changes) until Xlo = $28,
        /// state 2 holds for $0480 and steps back to state 1 on the $B5 re-arm.</summary>
        private static void WolfduckController(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                              // $9D4E BNE $9D68
            {
                s.XVelFrac = 0x00; s.XVelInt = 0x01;                   // $9D53-$9D58
                s.T480 = 0xB4; s.T490 = 0x78;                          // $9D5B-$9D62
                s.StateLow++;                                          // $9D65 INC $04D0,X
            }
            if (s.T490 != 0) { s.T490--; return; }                     // $9D68-$9D70
            if ((s.StateLow & 0x02) == 0)                              // $9D71-$9D76
            {
                int f = s.XFrac - s.XVelFrac;                          // $9D78-$9D7F (SEC/SBC)
                s.XFrac = (byte)f;
                s.X = (ushort)((s.X & 0xFF00) | (byte)(s.X - s.XVelInt - (f < 0 ? 1 : 0))); // $9D82-$9D88
                if ((s.X & 0xFF) == 0x28) s.StateLow++;                // $9D8B-$9D92
                return;
            }
            if (s.T480 == 0) { s.T480 = 0xB5; s.StateLow--; }          // $9D96-$9DA0
            s.T480--;                                                  // $9DA3
        }

        /// <summary>$9971 Wolfduck body: $04D0&$0F dispatches to $998E/$99AE/$9A3F/$9AA2/$9B4C.
        /// States are entered by `INC $04D0,X` (init→1, throw→fly) or by storing $81/$82/$84,
        /// so the phase lives in the low nibble and bit7 marks the slot active.</summary>
        private static void Wolfduck(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)                                 // $9971-$9981
            {
                case 0: WolfduckInit(s, ctx); break;                   // $998E
                case 1: WolfduckWait(s, ctx); break;                   // $99AE
                case 2: WolfduckThrow(s, ctx); break;                  // $9A3F
                case 3: WolfduckFly(s, ctx); break;                    // $9AA2
                case 4: WolfduckCharge(s, ctx); break;                 // $9B4C
            }
        }

        /// <summary>$998E init: speed 3.$E6, hop velocity 6.$8E up, $0480=$14, state→1.</summary>
        private static void WolfduckInit(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            s.XVelFrac = 0xE6; s.XVelInt = 3;
            s.YVelFrac = 0x8E; s.YVelInt = 6;
            s.T480 = 0x14;
            s.StateLow++;                                              // $99A7
            if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges();  // $99AA
        }

        /// <summary>$99AE state 1 — stands still and waits. The $3B death cinematic is taken
        /// by BossBehaviors.Dispatch before the handler runs. The helper duck (slot 15) parks
        /// at Xlo=$28; while its low byte is under 4 the body is handed the $67 wind-up anim.</summary>
        private static void WolfduckWait(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);                                          // $B36A
            ConvertWeakProjectile(ctx, s);                             // $B4BA
            if (s.Behavior == 0x4F) return;                            // $99C1
            if (s.AnimNumber != 0x67 && (ctx.Objects.Slots[15].X & 0xFF) < 4)
            {
                EnemyBehaviors.SetAnim(s, 0x67);                       // $99D3
                ctx.Sfx?.Invoke(0x35);                                 // $99DA
                return;
            }
            if (s.AnimFrame == 8)                                      // $99E1
            {
                ctx.Player.ChrLatch0 = 0x8A;                           // $1A, published by the next NMI
                return;
            }
            if (s.AnimFrame != 0x0D) return;                           // $99EA
            int i = EnemyBehaviors.RngWolfWaitRoll() & 0x0F;           // $99EE-$99F6
            s.StateLow = WolfNextState[i];                             // $99F7
            EnemyBehaviors.SetAnim(s, WolfNextAnim[i]);                // $99FD
            if (s.AnimNumber != 0x6C) return;                          // $9A08
            s.XVelFrac = 0xE6; s.XVelInt = 3;                          // $9A0A-$9A1B
            s.YVelFrac = 0x8E; s.YVelInt = 6;
        }

        /// <summary>$9A3F state 2 (anim $68): the runner child leaves at frame 1 / timer 2,
        /// the anim becomes $6B at frame 2 / timer 8, and while it is $6B the slot freezes on
        /// frame 1 counting $0480 from $15; the re-arm with the helper still parked at $28
        /// advances $82→$83 and cues the $67 wind-up.</summary>
        private static void WolfduckThrow(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);                                          // $9A3F
            ConvertWeakProjectile(ctx, s);                             // $9A42
            if (s.Behavior == 0x4F) return;                            // $9A48
            if (s.AnimNumber == 0x6B)                                  // $9A4F
            {
                s.AnimFrame = 1; s.AnimTimer = 0;                     // $9A7B-$9A82
                if (s.T480 == 0)
                {
                    s.T480 = 0x15;                                     // $9A8A
                    if ((ctx.Objects.Slots[15].X & 0xFF) != 0x28)
                        return;                                        // $9A94 BNE $9AA1: no decrement
                    s.StateLow++;                                      // $9A96 $82→$83
                    EnemyBehaviors.SetAnim(s, 0x67);                   // $9A99
                }
                s.T480--;                                              // $9A9E
                return;
            }
            if (s.AnimFrame == 1 && s.AnimTimer == 2)                  // $9A53-$9A5F
            {
                EnemyBehaviors.FacePlayerApply(ctx, s);                // $9A61
                WolfduckSpawnChild(ctx, s);                            // $9A64
            }
            if (s.AnimFrame == 2 && s.AnimTimer == 8)                  // $9A67-$9A73
                EnemyBehaviors.SetAnim(s, 0x6B);                       // $9A75
        }

        /// <summary>$9AA2 state 3: $67 frame $0D hands the slot the $6A flight anim with
        /// speed 2.$80 and the $F5FC cut velocity, then every frame runs $F2D7 (fall/land)
        /// plus the slide. Facing is bit0 of $0490 here, not $0580; the arena edges are
        /// Xlo $E8/$18 and the turn hands the slot back to state 1 with anim $6B.</summary>
        private static void WolfduckFly(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);                                          // $9AA2
            if (s.Behavior == 0x4F) return;                            // $9AAA
            TakeProjectileHit(ctx, s);                                 // $9AAC (carry unused here)
            if (s.AnimNumber == 0x67)                                  // $9AB2
            {
                if (s.AnimFrame != 0x0D) return;                       // $9ABB
                ctx.Player.ChrLatch0 = 0x8B;                           // $9ABF STA $1A
                EnemyBehaviors.SetAnim(s, 0x6A);                       // $9AC1
                s.XVelFrac = 0x80; s.XVelInt = 2;                      // $9AC6-$9ACD
                EnemyBehaviors.CutVelocity(s);                         // $9AD0 = $F5FC
                return;
            }
            bool landed = ctx.FallLand(s, 0x56, 2);                    // $9AD8, kept by PHP at $9ADB
            if ((s.T490 & 1) != 0)                                     // $9AE1
            {
                ctx.WalkRight(s, 0, 2);                                // $9AE7 $F200
                if ((s.X & 0xFF) >= 0xE8)                              // $9AED BCC $9B0D
                {
                    s.T490 = (byte)(s.T490 ^ 1);                       // $9AF1-$9AF6
                    s.Flags &= 0xBF;                                   // $9AF9 $F2A6
                    if ((ctx.Objects.Slots[15].X & 0xFF) != 0x28)
                    {
                        EnemyBehaviors.SetAnim(s, 0x6B);               // $9B03
                        s.StateLow = 0x81;                             // $9B0A
                    }
                }
            }
            else
            {
                ctx.WalkLeft(s, 3, 2);                                 // $9B12 $F254
                if ((s.X & 0xFF) < 0x18)                               // $9B1A BCS $9B38
                {
                    s.Flags |= 0x40;                                   // $9B1C $F24B
                    s.T490 = (byte)(s.T490 ^ 1);                       // $9B1F-$9B24
                    if ((ctx.Objects.Slots[15].X & 0xFF) != 0x28)
                    {
                        EnemyBehaviors.SetAnim(s, 0x6B);               // $9B2E
                        s.StateLow = 0x81;                             // $9B35
                    }
                }
            }
            if (!landed || ctx.ProbeResult < 3) return;                // $9B39 PLP / $9B3B
            s.YVelFrac = 0x00; s.YVelInt = 4;                           // $9B41-$9B48 bounce
        }

        /// <summary>$9B4C state 4 (charge): slides by $F4FD/$F51B on bit0 of $0490, runs
        /// $F2D7 for gravity, and on a type>=$03 probe flips round onto anim $68 and state
        /// $82 — i.e. the charge always ends as a throw.</summary>
        private static void WolfduckCharge(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);                                          // $9B4C
            ConvertWeakProjectile(ctx, s);                             // $9B4F
            if (s.Behavior == 0x4F) return;                            // $9B57
            if (s.AnimNumber == 0x68) return;                          // $9B5E
            if ((s.T490 & 1) != 0) EnemyBehaviors.IntegrateXPos(s);    // $9B67 $F4FD
            else EnemyBehaviors.IntegrateXNeg(s);                      // $9B6D $F51B
            ctx.FallLand(s, 0x56, 2);                                  // $9B74
            if (ctx.ProbeResult < 3) return;                           // $9B7B
            s.T490 = (byte)(s.T490 ^ 1);                               // $9B7D-$9B82
            EnemyBehaviors.SetAnim(s, 0x68);                           // $9B85
            EnemyBehaviors.FacePlayerApply(ctx, s);                    // $9B8A
            s.StateLow = 0x82;                                         // $9B8D
        }

        /// <summary>$9B93 throw a runner child into a free slot ($FA4C): facing copied from
        /// $0580, X = parent ± $0026 chosen by bit1 of $0580, Ylo pinned to $C8 with the
        /// parent's Yhi, anim $6E via $FA84 plus flags bit5, behavior $55 and velocity 3.$00.</summary>
        private static void WolfduckSpawnChild(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = ctx.FindFreeSlot();                                // $FA4C
            if (y < 0) return;                                         // $9B96 BCS
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;                                 // $9B9A-$9B9D
            int dx = (s.Direction & 0x02) == 0 ? 0x26 : -0x26;         // $9BE8/$9BE9
            t.X = (ushort)(s.X + dx);                                  // $9BA3-$9BB7
            t.Y = (ushort)((s.Y & 0xFF00) | 0xC8);                      // $9BB9-$9BC2
            EnemyBehaviors.SpawnInit(ctx, y, 0x6E);                    // $9BC5
            t.Flags |= 0x20;                                           // $9BCA-$9BCF
            t.Behavior = 0x55;                                         // $9BD2
            t.BehaviorParam = 0x00;                                    // $9BD7
            t.YVelFrac = 0x00;                                         // $9BDC
            t.Health = 0x00;                                           // $9BDF
            t.YVelInt = 3;                                             // $9BE4
        }

        /// <summary>$9BEC wolf runner child. State 1 drops to the floor ($F55E below Ylo
        /// $B8) and counts $0480 to 7: SFX $36, the 16-sector aim at the player ($F93F →
        /// $F9A2 → $A967 direction + the $9CAC/$9CBC/$9CCC/$9CDC velocity quadruples),
        /// then state 2 runs 8-way by the direction byte. A projectile while anim != $5D
        /// bursts 4 behavior-$0B shards ($9CEC) and kills the slot ($FA9A).</summary>
        private static readonly byte[] WolfChildDir =      // $A967
        {
            0x08,0x09,0x09,0x09, 0x01,0x05,0x05,0x05,
            0x04,0x06,0x06,0x06, 0x02,0x0A,0x0A,0x0A
        };
        private static readonly byte[] WolfChildXVelFrac = // $9CAC
        {
            0x00,0x48,0x2E,0x28, 0x80,0x28,0x2E,0x48,
            0x00,0x48,0x2E,0x28, 0x80,0x28,0x2E,0x48
        };
        private static readonly byte[] WolfChildXVelInt =  // $9CBC
        {
            0x00,0x01,0x03,0x04, 0x04,0x04,0x03,0x01,
            0x00,0x01,0x03,0x04, 0x04,0x04,0x03,0x01
        };
        private static readonly byte[] WolfChildYVelFrac = // $9CCC
        {
            0x80,0x28,0x2E,0x48, 0x00,0x48,0x2E,0x28,
            0x80,0x28,0x2E,0x48, 0x00,0x48,0x2E,0x28
        };
        private static readonly byte[] WolfChildYVelInt =  // $9CDC
        {
            0x04,0x04,0x03,0x01, 0x00,0x01,0x03,0x04,
            0x04,0x04,0x03,0x01, 0x00,0x01,0x03,0x04
        };
        private static readonly byte[] WolfShardVelFrac = { 0xE2,0xE2,0xE2,0xE2 };  // $9D40
        private static readonly byte[] WolfShardVelInt  = { 0x03,0x03,0x03,0x03 };  // $9D44
        private static readonly byte[] WolfShardDir     = { 0x0A,0x06,0x09,0x05 };  // $9D48

        private static void WolfduckChild(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)                              // $9BEC
            {
                s.T480 = 0;                                            // $9BF3
                s.Flags &= 0xDF;                                       // $9BF6-$9BFB
                s.StateLow++;                                          // $9BFE
            }
            if ((s.StateLow & 0x02) == 0)                              // $9C01
            {
                if ((s.Y & 0xFF) >= 0xB8) EnemyBehaviors.IntegrateYSub(s);  // $9C08-$9C0F $F55E
                s.T480++;                                              // $9C12
                if (s.T480 < 7) return;                                // $9C15-$9C1A
                ctx.Sfx?.Invoke(0x36);                                 // $9C1C
                int sector = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, s) & 31];  // $9C21-$9C24
                s.Direction = WolfChildDir[sector];                    // $9C25-$9C28
                s.XVelFrac = WolfChildXVelFrac[sector];                // $9C2B-$9C34
                s.XVelInt = WolfChildXVelInt[sector];
                s.YVelFrac = WolfChildYVelFrac[sector];
                s.YVelInt = (sbyte)WolfChildYVelInt[sector];
                s.StateLow++;                                          // $9C43
                return;
            }
            if (s.AnimNumber != 0x5D)                                  // $9C47-$9C4C
            {
                s.BehaviorParam = 6;                                   // $9C4E
                if (ctx.ProjectileOverlapHit(s))                       // $9C53
                {
                    WolfduckChildBurst(ctx, s);                        // $9CEC
                    EnemyBehaviors.KillSlot(s);                        // $9C61 → $FA9A
                    return;
                }
            }
            switch (s.Direction)                                       // $9C64-$9CA9
            {
                case 0x01: EnemyBehaviors.IntegrateXPos(s); break;                    // $9C88 $F4FD
                case 0x02: EnemyBehaviors.IntegrateXNeg(s); break;                    // $9C8B $F51B
                case 0x08: EnemyBehaviors.IntegrateYSub(s); break;                    // $9C8E $F55E
                case 0x04: EnemyBehaviors.IntegrateYRideSlot(s); break;               // $9C91 $F539
                case 0x09: EnemyBehaviors.IntegrateXPos(s); EnemyBehaviors.IntegrateYSub(s); break;      // $9C94
                case 0x05: EnemyBehaviors.IntegrateXPos(s); EnemyBehaviors.IntegrateYRideSlot(s); break; // $9C9A
                case 0x0A: EnemyBehaviors.IntegrateXNeg(s); EnemyBehaviors.IntegrateYSub(s); break;      // $9CA0
                case 0x06: EnemyBehaviors.IntegrateXNeg(s); EnemyBehaviors.IntegrateYRideSlot(s); break; // $9CA6
            }
        }

        /// <summary>$9CEC: the shot child bursts up to 4 behavior-$0B shards at its own
        /// position ($FA4C slots, anim $69 via $FA84, velocity $9D40/$9D44/$9D48[X] with
        /// X = 3..0, param $0A) and returns to the caller's $FA9A kill.</summary>
        private static void WolfduckChildBurst(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            for (int x = 3; x >= 0; x--)                               // $01 = 3…0
            {
                int y = ctx.FindFreeSlot();                            // $FA4C
                if (y < 0) return;                                     // $9CEF BCS
                var t = ctx.Objects.Slots[y];
                t.XVelFrac = WolfShardVelFrac[x];                      // $9CF3-$9CF9
                t.YVelFrac = WolfShardVelFrac[x];
                t.XVelInt = WolfShardVelInt[x];                        // $9CFC-$9D02
                t.YVelInt = (sbyte)WolfShardVelInt[x];
                t.Direction = WolfShardDir[x];                         // $9D05-$9D08
                EnemyBehaviors.SpawnInit(ctx, y, 0x69);                // $9D0B $FA84
                t.Behavior = 0x0B;                                     // $9D12-$9D14
                t.X = s.X; t.Y = s.Y;                                  // $9D17-$9D2C
                t.Health = 0;                                          // $9D2F-$9D31
                t.BehaviorParam = 0x0A;                                // $9D34-$9D36
            }
        }

        // ---- 2.3 Liquidator (mission 3 / world 2) ----

        private static readonly byte[] LiquidatorT490 = { 0x00,0x30,0x00,0x30,0x00,0x30,0x00,0x30,0x30,0x00,0x30,0x00,0x30,0x00,0x30,0x00 }; // $9F5F
        private static readonly byte[] LiquidatorAnim = { 0x41,0x42,0x41,0x42,0x41,0x42,0x41,0x42,0x42,0x41,0x42,0x41,0x42,0x41,0x42,0x41 }; // $9F6F
        private static readonly byte[] LiquidatorT480 = { 0x00,0x01,0x00,0x00,0x00,0x01,0x00,0x00,0x01,0x00,0x00,0x00,0x01,0x00,0x00,0x00 }; // $9F7F
        private static readonly byte[] GeyserYVelInt = { 7, 8, 9, 7 };                                                                           // $A056
        private static readonly byte[] GeyserPeakY = { 0x28, 0x48, 0x38, 0x58, 0x78, 0x58, 0x38, 0x48 };                                       // $A0FA
        internal static byte GeyserPeakAt(int roll) => GeyserPeakY[roll & 7];

        /// <summary>$9DA7 Liquidator: 5-state boss state machine ($9DBA jump table).
        /// State 0 ($9DC4): init $0530=0, $0540=1, $0480=$0F, StateLow=1.
        /// State 1 ($9DDA): intro wait on $0480, then anim $43; on frame 2 timer 8 -> anim $41, StateLow=2.
        /// State 2 ($9E19): walking loop. If anim $41: projectile reflection ($B4BA); else TakeProjectileHit ($B39E).
        ///   Turns at arena edges X=$18 and X=$E8. At marks X=$C0/$80/$40 picks RNG attack cadence.
        ///   When $0490 != 0 and anim frame 2 timer 8 -> anim $44, param $06, StateLow=3.
        /// State 3 ($9EA0): attack howling (SFX $37 at frame 3 timer 4), spawns geysers ($9F8F) on frames 5, 8, 11 timer 4.
        ///   Sets $04A0=1 at frame 12 timer 4, waits for $0490 countdown, then anim $43, param $10, StateLow=4.
        /// State 4 ($9F10): transition back to puddle. Frame 2 timer 8 -> anim $41, resets $04A0/$0490=0, StateLow=0x82 (State 2).
        /// </summary>
        private static void Liquidator(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            switch (s.StateLow & 0x0F)
            {
                case 0: // $9DC4
                    s.XVelFrac = 0; s.XVelInt = 1;
                    s.StateLow++;
                    if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges(); // $9DD1
                    s.T480 = 0x0F;
                    return;

                case 1: // $9DDA
                    if (s.AnimNumber != 0x43)
                    {
                        if (s.T480 != 0) { s.T480--; return; }
                        s.T480 = 0;
                        EnemyBehaviors.SetAnim(s, 0x43);
                        return;
                    }
                    if (s.AnimFrame == 2 && s.AnimTimer == 8)
                    {
                        EnemyBehaviors.SetAnim(s, 0x41);
                        s.StateLow++;
                    }
                    return;

                case 2: // $9E19
                    EnemyBehaviors.HitFlashShared(ctx, s);
                    if (s.AnimNumber == 0x41)
                    {
                        ConvertWeakProjectile(ctx, s);
                        if (s.Behavior == 0x4F) return;
                    }
                    else
                    {
                        if (s.Behavior == 0x4F) return;
                        TakeProjectileHit(ctx, s);
                    }
                    if (s.T490 != 0)
                    {
                        if (s.AnimFrame == 2 && s.AnimTimer == 8)
                        {
                            EnemyBehaviors.SetAnim(s, 0x44);
                            s.BehaviorParam = 6;
                            s.StateLow++;
                        }
                        return;
                    }
                    if ((s.Direction & 1) != 0)
                    {
                        s.Flags |= 0x40;                              // $F24B only faces right
                        EnemyBehaviors.IntegrateXPos(s);
                        if ((byte)s.X >= 0xE8) s.Direction ^= 3;
                    }
                    else
                    {
                        s.Flags &= 0xBF;                              // $F2A6 only faces left
                        EnemyBehaviors.IntegrateXNeg(s);
                        if ((byte)s.X < 0x18) s.Direction ^= 3;
                    }
                    byte lx = (byte)s.X;
                    if (lx == 0xC0 || lx == 0x80 || lx == 0x40)
                    {
                        int i = EnemyBehaviors.RngLiquidatorTurnRoll() & 0x0F;
                        s.T490 = LiquidatorT490[i];
                        EnemyBehaviors.SetAnim(s, LiquidatorAnim[i]);
                        s.T480 = LiquidatorT480[i];
                    }
                    return;

                case 3: // $9EA0
                    if (s.AnimFrame == 3 && s.AnimTimer == 4)
                        ctx.Sfx?.Invoke(0x37);
                    EnemyBehaviors.HitFlashShared(ctx, s);
                    if (s.Behavior == 0x4F) return;
                    TakeProjectileHit(ctx, s);
                    if (s.T4A0 == 0)
                    {
                        if ((s.AnimFrame is 5 or 8 or 0x0B) && s.AnimTimer == 4)
                            SpawnGeyser(ctx, s);
                        if (s.AnimFrame == 0x0C && s.AnimTimer == 4)
                            s.T4A0++;
                        return;
                    }
                    s.AnimFrame = 0; s.AnimTimer = 0;
                    if (s.T490 == 0)
                    {
                        EnemyBehaviors.SetAnim(s, 0x43);
                        s.BehaviorParam = 0x10;
                        s.StateLow++;
                    }
                    s.T490--;                                      // $9F0C also runs on the state change
                    return;

                case 4: // $9F10
                    EnemyBehaviors.HitFlashShared(ctx, s);
                    if (s.Behavior != 0x4F) TakeProjectileHit(ctx, s);
                    if (s.AnimFrame == 2 && s.AnimTimer == 8)
                    {
                        EnemyBehaviors.SetAnim(s, 0x41);
                        s.T4A0 = 0; s.T490 = 0;
                        s.StateLow = 0x82;
                    }
                    s.BehaviorParam = 0x10;
                    return;
            }
        }

        private static void SpawnGeyser(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = ctx.FindFreeSlot();
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.Direction = s.Direction;
            t.X = ctx.Player.X;
            t.Y = (ushort)((ctx.Player.Y & 0xFF00) | 0xF0);           // $9FAD inherits player row
            t.BehaviorParam = 0x44;
            if (s.T480 == 0)
            {
                EnemyBehaviors.SpawnInit(ctx, y, 0x45);
                t.Behavior = 0x59;
            }
            else
            {
                EnemyBehaviors.SpawnInit(ctx, y, 0x46);
                t.Behavior = 0x58;
            }
            t.BehaviorParam = 0x44;
            t.Health = 1;
        }

        /// <summary>$9FDE/$A05A water geysers:
        /// $58 ($9FDE): vertical geyser erupts upward (YSub) until Y &lt; $D0, waits $14 frames at peak,
        /// then retracts downward (YAdd) with random velocity from $A052/$A056 and splash SFX $38 on descent.
        /// $59 ($A05A): arcing geyser rises upward with horizontal velocity, then falls toward floor.</summary>
        private static void Geyser(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.Behavior == 0x58)
            {
                // $9FDE
                if ((s.StateLow & 0x0F) == 0)
                {
                    s.T480 = 0;
                    s.T4A0 = 0;
                    s.YVelFrac = 0;
                    s.YVelInt = 1;
                    s.Health = 1;
                    s.T490 = 0x14;
                    s.StateLow++;
                }
                if (s.T480 == 0)
                {
                    EnemyBehaviors.IntegrateYRising(s);                 // $A005 JSR $F55E
                    if ((byte)s.Y < 0xD0)
                    {
                        s.T480 = 0xFF;
                        int r = EnemyBehaviors.RngE5Mask7() & 0x03;
                        s.YVelFrac = 0xEA;
                        s.YVelInt = (sbyte)GeyserYVelInt[r];
                    }
                    return;
                }
                if (s.T490 != 0)
                {
                    s.T490--;
                    return;
                }
                EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac); // $A01D JSR $F5C9
                if (s.T4A0 == 0 && (byte)s.Y < 0xB0)
                {
                    s.T4A0 = 1;
                    SpawnGeyserSplash(ctx, s);                         // $A02F
                    ctx.Sfx?.Invoke(0x38);
                }
            }
            else
            {
                // 0x59: $A05A
                if ((s.StateLow & 0x0F) == 0)
                {
                    s.T480 = 0;
                    s.YVelFrac = 0;
                    s.XVelFrac = 0;
                    s.YVelInt = 1;
                    s.XVelInt = 3;
                    s.Health = 1;
                    int r = EnemyBehaviors.RngGeyserPeakRoll();          // $A0ED writes E4, not E5
                    s.T4A0 = GeyserPeakAt(r);
                    s.T490 = 0x14;
                    s.StateLow++;
                }
                if ((s.StateLow & 0x02) == 0)
                {
                    s.AnimFrame = 0; s.AnimTimer = 0;
                    EnemyBehaviors.FacePlayerApply(ctx, s);
                    EnemyBehaviors.IntegrateYRising(s);                 // $A099 JSR $F55E
                    if (s.T480 == 0 && (byte)s.Y < 0xB0)
                    {
                        s.T480 = 1;
                        SpawnGeyserSplash(ctx, s);                     // $A0A8
                        ctx.Sfx?.Invoke(0x38);
                    }
                    if ((byte)s.Y < s.T4A0)
                    {
                        s.StateLow++;                                  // $A0BB INC, state 1 -> 2
                        EnemyBehaviors.FacePlayerApply(ctx, s);
                        s.YVelFrac = 0xD4; s.XVelFrac = 0xD4;
                        s.YVelInt = 2; s.XVelInt = 2;
                    }
                    return;
                }
                s.AnimFrame = 1; s.AnimTimer = 1;                      // $A0D2 writes 1 to both
                if ((s.Direction & 1) != 0)
                    EnemyBehaviors.IntegrateXPos(s);
                else
                    EnemyBehaviors.IntegrateXNeg(s);
                EnemyBehaviors.IntegrateYRideSlot(s);                  // $A0EA JMP $F539
            }
        }

        private static void SpawnGeyserSplash(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int y = ctx.FindFreeSlot();                                // $A102
            if (y < 0) return;
            var t = ctx.Objects.Slots[y];
            t.X = s.X;
            t.Y = (ushort)((s.Y & 0xFF00) | 0xB0);
            t.BehaviorParam = 0;
            t.Behavior = 0;
            EnemyBehaviors.SpawnInit(ctx, y, 0x47);                    // $A126-$A128
        }

        // ---- Moliarty, bank 1 $A12C-$A5F6 ----

        private static readonly byte[] MoliartyPostX = { 0xE0, 0x88, 0x20 };
        private static readonly byte[] MoliartyPostFloor = { 1, 0, 1 };

        private static void Moliarty(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);
            if (s.Behavior == 0x4F) return;
            TakeProjectileHit(ctx, s);
            var slots = ctx.Objects.Slots;
            int phase = s.StateLow & 15;
            switch (phase)
            {
                case 0:
                    if (ctx.Tiles is LevelTileMap tiles) tiles.ClearArenaEdges(oddPage: true);
                    slots[12].T4B0 = 1; slots[13].T4B0 = 14; slots[12].T4A0 = 8;
                    s.StateLow++;
                    MoliartyWalkSpeed(s, false);
                    return;
                case 1:
                    int target = ctx.FindLitFlamethrower();
                    if (target >= 0) { slots[14].T4A0 = (byte)target; s.StateLow = 0x88; }
                    bool right = (s.Direction & 1) != 0;
                    if (right) EnemyBehaviors.IntegrateXPos(s); else EnemyBehaviors.IntegrateXNeg(s);
                    bool turn = right ? (byte)s.X >= 0xF0 : (byte)s.X < 0x18;
                    if (turn) { s.Direction ^= 3; EnemyBehaviors.ApplyFacing(s); }
                    if (s.T4A0 == 0)
                    {
                        byte playerY = (byte)ctx.Player.Y;
                        s.T490 = playerY == 0xB4 ? (byte)0 : playerY == 0x44 ? (byte)1 : (byte)2;
                        if (s.T490 == s.T480)
                        {
                            EnemyBehaviors.FacePlayerApply(ctx, s);
                            MoliartyBomb(s, ctx);
                            MoliartyChangeFloor(s, (byte)s.Y >= 0x80, false);
                        }
                    }
                    if (turn) s.T4A0 = 0;
                    return;
                case 2:
                case 4:
                    if (s.YVelInt >= 0) { EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac); return; }
                    if (!EnemyBehaviors.FallAndLand(ctx, s, 6, 2)) return;
                    s.T480++;
                    break;
                case 3:
                case 5:
                    int velocity = ((byte)s.YVelInt << 8) + s.YVelFrac + 0x40;
                    s.YVelFrac = (byte)velocity; s.YVelInt = (sbyte)(velocity >> 8);
                    bool checkFloor = (byte)s.Y >= 0x80;
                    EnemyBehaviors.IntegrateYRideSlot(s);
                    if (!checkFloor) return;
                    byte floor = EnemyBehaviors.Probe(ctx, s, 6, 2);
                    if (floor >= 3) EnemyBehaviors.SnapToFloor(ctx, s);
                    if (floor == 0) return;
                    s.T480--;
                    break;
                case 6:
                case 8:
                    int post = slots[14].T4A0 - 12;
                    if (phase == 8 && s.T480 != MoliartyPostFloor[post])
                    {
                        MoliartyChangeFloor(s, MoliartyPostFloor[post] != 0, true);
                        return;
                    }
                    byte targetX = MoliartyPostX[post];
                    if ((byte)s.X != targetX && (byte)s.X != targetX - 1)
                    {
                        if (phase == 8)
                        {
                            s.StateLow = 0x86;
                            MoliartyWalkSpeed(s, true);
                            EnemyBehaviors.SetAnim(s, 0x4A);
                            return;
                        }
                        s.Direction = (byte)((byte)s.X < targetX ? 1 : 2);
                        EnemyBehaviors.ApplyFacing(s);
                        if (s.Direction == 1) EnemyBehaviors.IntegrateXPos(s); else EnemyBehaviors.IntegrateXNeg(s);
                        return;
                    }
                    s.StateLow = 0x87; s.T4B0 = 0x78;
                    EnemyBehaviors.SetAnim(s, 0x4B);
                    if (phase == 6)
                    {
                        s.Direction = (byte)(post == 2 ? 1 : 2);
                        EnemyBehaviors.ApplyFacing(s);
                    }
                    return;
                case 7:
                    if (--s.T4B0 != 0)
                    {
                        if (s.T4B0 is 0x28 or 0x50 or 0x77) ctx.Sfx?.Invoke(0x39);
                        return;
                    }
                    s.YVelFrac = 0; s.YVelInt = 4; s.StateLow = 0x89;
                    EnemyBehaviors.SetAnim(s, 0x49);
                    return;
                case 9:
                    EnemyBehaviors.SetAnim(s, 0x49);
                    EnemyBehaviors.FallAndLand(ctx, s, 6, 2);
                    if (ctx.ProbeResult == 0)
                    {
                        if (s.YVelInt is 0 or -1) EnemyBehaviors.SetAnim(s, 0x55);
                        if (s.YVelInt != 0) return;
                        var postSlot = slots[slots[14].T4A0];
                        if (postSlot.T480 == 0) return;
                        postSlot.T480 = 0; postSlot.Health = 0x0D; postSlot.StateLow--;
                        EnemyBehaviors.SetAnim(postSlot, 0x56);
                        ctx.Sfx?.Invoke(0x2C);
                        return;
                    }
                    EnemyBehaviors.FacePlayerApply(ctx, s);
                    break;
                default: return;
            }
            bool approachPost = phase is 4 or 5;
            s.StateLow = (byte)(approachPost ? 0x86 : 0x81);
            MoliartyWalkSpeed(s, approachPost);
            EnemyBehaviors.SetAnim(s, 0x4A);
            if (!approachPost) s.T4A0 = 1;
        }

        private static void MoliartyWalkSpeed(ObjectSystem.Slot s, bool approachPost)
        {
            s.XVelFrac = (byte)(approachPost ? 0 : 0x80);
            s.XVelInt = (byte)(approachPost ? 2 : 1);
            s.YVelFrac = 0; s.YVelInt = 0;
        }

        private static void MoliartyChangeFloor(ObjectSystem.Slot s, bool up, bool approachPost)
        {
            s.StateLow = (byte)((approachPost ? 0x84 : 0x82) + (up ? 0 : 1));
            if (up) { s.XVelFrac = s.XVelInt = s.YVelFrac = 0; s.YVelInt = 8; }
            else EnemyBehaviors.CutVelocity(s);
            EnemyBehaviors.SetAnim(s, 0x49);
        }

        private static void MoliartyBomb(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            var bomb = ctx.Objects.Slots[index];
            bomb.Direction = s.Direction;
            bomb.X = (ushort)(s.X + ((s.Direction & 2) == 0 ? 16 : -16)); bomb.Y = s.Y;
            EnemyBehaviors.SpawnInit(ctx, index, 0x40);
            bomb.Behavior = 1; bomb.BehaviorParam = 0x0A;
            bomb.XVelFrac = 0; bomb.XVelInt = 3;
        }

        private static void FlameThrower(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (DefeatTimer != 0) return;
            var slots = ctx.Objects.Slots;
            if (s.Behavior == 0x4E) // $A4B3 is the single round-robin clock for all three posts
            {
                var timer = slots[12];
                var selector = slots[13];
                slots[14].T4B0 = (byte)Array.IndexOf(slots, s);
                if (selector.T4B0 != 0 && --timer.T4B0 == 0)
                {
                    if (++selector.T4B0 == 15) selector.T4B0 = 12;
                    var shooter = slots[selector.T4B0];
                    if (shooter.T480 == 0) MoliartyFlame(shooter, ctx);
                    timer.T4B0 = 100;
                }
            }
            switch (s.StateLow & 15)
            {
                case 0:
                    if (s != slots[13]) { s.Health = 0x0D; s.StateLow++; return; }
                    s.Direction = 1;
                    EnemyBehaviors.ApplyFacing(s);
                    break;
                case 1:
                    if ((sbyte)(s.Health - 10) >= 0) return;
                    break;
                default: return;
            }
            EnemyBehaviors.SetAnim(s, 0);
            s.T480 = 1; s.Health = 0x80; s.StateLow = 0x82;
        }

        // $A5B7/$A5C7, a quarter turn apart from $A5D7/$A5E7.
        private static readonly ushort[] MoliartyFlameSpeed = { 0,0x0080,0x0100,0x014C,0x0180,0x014C,0x0100,0x0080 };

        private static void MoliartyFlame(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            ctx.Sfx?.Invoke(0x29);
            var shot = ctx.Objects.Slots[index];
            shot.X = s.X; shot.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 12));
            EnemyBehaviors.SpawnInit(ctx, index, 0x4D);
            shot.Behavior = 0x0B; shot.BehaviorParam = 0x13;
            int sector = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, shot)];
            ushort vx = MoliartyFlameSpeed[sector & 7], vy = MoliartyFlameSpeed[(sector + 4) & 7];
            shot.XVelFrac = (byte)vx; shot.XVelInt = (byte)(vx >> 8);
            shot.YVelFrac = (byte)vy; shot.YVelInt = (sbyte)(vy >> 8);
            shot.Direction = EnemyBehaviors.DirToSector(ctx, shot);
        }

        // ---- 2.5 Bushroot (mission 4) ----

        // Bank 1 $A5F7. $04AE is the neighboring shooter's scratch byte, shared by both slots.
        private static void Bushroot(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            HitFlash(ctx, s);
            if (s.Behavior == 0x4F) { s.T4B0 = 0xFF; return; }
            if (TakeProjectileHit(ctx, s) && s.T4A0 != 2) s.T4B0 = 1;
            if (s.T4B0 == 0xFF) return;
            if (s.T480 != 0 && s.T4B0 != 0)
            {
                s.StateLow = 0x84;
                SetBushrootSpeed(s, 0, 6, 0x80);
                EnemyBehaviors.SetAnim(s, 0x50);
            }
            var plant = ctx.Objects.Slots[14];
            switch (s.StateLow & 15)
            {
                case 0: // $A617
                    s.StateLow++;
                    if (ctx.Tiles is LevelTileMap tiles) tiles.ClearArenaEdges();
                    SetBushrootSpeed(s, 1, 4, 0);
                    s.T490 = 7;
                    return;
                case 1: // $A626
                    if (DefeatTimer != 0)
                    {
                        if (DefeatTimer == 1)
                        {
                            ctx.RestorePlayerIdle();
                            EnemyBehaviors.SetAnim(s, BossFightAnims[ctx.Player.AreaId]);
                        }
                        ctx.Player.IntroHoldFlag = --DefeatTimer;
                        return;
                    }
                    EnemyBehaviors.SetAnim(s, 0x50);
                    if ((sbyte)--plant.T4A0 >= 0) { EnemyBehaviors.SetAnim(s, 0x4F); return; }
                    s.T480 = 0;
                    if (BushrootLanded(s, ctx))
                    {
                        if (--s.T490 == 0) { s.T490 = 8; return; }
                        plant.T4A0 = 8;
                        SetBushrootSpeed(s, 1, 4, 0);
                        if (s.T490 is 6 or 4 or 2)
                        {
                            if ((EnemyBehaviors.RngBushroot(s.T490) & 1) == 0) return;
                            if (s.T4A0 == 0)
                            {
                                s.StateLow++;
                                SetBushrootSpeed(s, 0, 6, 0x80);
                            }
                            else
                            {
                                s.StateLow += 2;
                                SetBushrootSpeed(s, 0, 0, 0);
                            }
                        }
                        else
                        {
                            s.T480 = 0x80;
                            EnemyBehaviors.SetAnim(s, 0x4F);
                        }
                        return;
                    }
                    if ((s.Direction & 1) != 0)
                    {
                        EnemyBehaviors.IntegrateXPos(s);
                        if ((byte)s.X < 0xF0) return;
                    }
                    else
                    {
                        EnemyBehaviors.IntegrateXNeg(s);
                        if ((byte)s.X >= 0x10) return;
                    }
                    s.Direction ^= 3;
                    EnemyBehaviors.ApplyFacing(s);
                    return;
                case 2: // $A6BB
                    s.T480 = 0;
                    if (!BushrootLanded(s, ctx)) return;
                    s.T4A0++; s.StateLow--;
                    SetBushrootSpeed(s, 1, 4, 0);
                    s.T480 = 0x80;
                    return;
                case 3: // $A6E1
                    s.T480 = 0;
                    int velocity = s.YVelFrac + 0x40;
                    s.YVelFrac = (byte)velocity;
                    s.YVelInt += (sbyte)(velocity >> 8);
                    int height = s.T4A0 == 2 ? 0x50 : s.T4A0 == 1 ? 0xA0 : 0;
                    bool probe = (byte)s.Y >= height;
                    EnemyBehaviors.IntegrateYRideSlot(s);
                    if (!probe) return;
                    int tile = ctx.Probe(s, 0x56, 2);
                    if (tile == 0) return;
                    if (tile >= 3) EnemyBehaviors.SnapToFloor(ctx, s);
                    s.StateLow -= 2; s.T4A0--;
                    SetBushrootSpeed(s, 1, 4, 0);
                    s.T480 = 0x80;
                    return;
                case 4: // $A72D
                    s.T480 = 0;
                    if (!BushrootLanded(s, ctx)) return;
                    if (++s.T4A0 != 2) { s.T480 = 0x80; return; }
                    s.StateLow++; s.T4B0 = 0x80;
                    EnemyBehaviors.SetAnim(s, 0x51);
                    SetBushrootSpeed(s, 0, 0, 0);
                    plant.T480 = 0x88;
                    EnemyBehaviors.SetAnim(plant, 0x52);
                    return;
                case 5: // $A777
                    if (--s.T4B0 != 0) return;
                    s.StateLow++;
                    EnemyBehaviors.SetAnim(s, 0x50);
                    return;
                case 6: // $A785
                    s.StateLow = 0x83;
                    SetBushrootSpeed(s, 0, 0, 0);
                    s.T4B0 = 0;
                    return;
            }
        }

        private static bool BushrootLanded(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.YVelInt < 0) return ctx.FallLand(s, 0x56, 2);
            EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac);
            return false;
        }

        private static void SetBushrootSpeed(ObjectSystem.Slot s, byte x, sbyte y, byte yFraction)
        {
            s.XVelInt = x; s.XVelFrac = 0;
            s.YVelInt = y; s.YVelFrac = yFraction;
        }

        // $A846. The plant relocates while idle and fires on three ticks of the boss's $88 countdown.
        private static void TeleportShooter(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if (s.T480 == 0)
            {
                EnemyBehaviors.SetAnim(s, 0);
                int index = EnemyBehaviors.RngE5Mask15(true) & 3; // $8810 CPY #$47, $A90B repeats 0..3
                s.T4B0 = (byte)index;
                s.Direction = index < 2 ? (byte)1 : (byte)2;
                EnemyBehaviors.ApplyFacing(s);
                s.X = (ushort)((s.X & 0xFF00) | (index < 2 ? 0x20 : 0xE0));
                s.Y = (ushort)((s.Y & 0xFF00) | ((index & 1) == 0 ? 0x50 : 0x98));
                return;
            }
            byte timer = s.T480--;
            if (timer is not (0x6F or 0x41 or 0x15)) return;
            int slot = ctx.FindFreeSlot();
            if (slot < 0) return;
            ctx.Sfx?.Invoke(0x3A);
            var shot = ctx.Objects.Slots[slot];
            shot.X = (ushort)(s.X + ((s.Direction & 2) != 0 ? -20 : 20));
            shot.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y + 6));
            EnemyBehaviors.SpawnInit(ctx, slot, 0x4E);
            shot.Behavior = 0x0B; shot.BehaviorParam = 0x0A;
            int sector = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, shot) & 31];
            shot.XVelFrac = EnemyBehaviors.AimFracShared(sector);
            shot.XVelInt = EnemyBehaviors.AimIntShared(sector);
            shot.YVelFrac = EnemyBehaviors.AimYFracShared(sector);
            shot.YVelInt = EnemyBehaviors.AimYIntShared(sector);
            shot.Direction = EnemyBehaviors.DirToSector(ctx, shot);
        }

        // $94E2-$960D. A cape deflection turns a moving target into a falling prize.
        private static void BonusTarget(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            var basket = ctx.Objects.Slots[15];
            int phase = s.StateLow & 15;
            if (phase == 2)
            {
                EnemyBehaviors.IntegrateYRideSlot(s);
                if ((byte)s.Y == 0xE8) { RemoveBonusTarget(s, basket); return; }
                s.T490 = (byte)ctx.Player.Y;
                if (Math.Abs((byte)(basket.Y + 0x10) - (byte)s.Y) >= 8) return;
                s.T480 = (byte)ctx.Player.X;
                int offset = (basket.Direction & 1) != 0 ? -12 : 12;
                int catchX = (ctx.Player.X & 0xFF00) | (byte)(basket.X + offset);
                if ((Math.Abs((short)(catchX - s.X)) & 255) >= 0x18) return;
                basket.T4A0--;
                s.Behavior = (byte)(s.AnimNumber is 0x1C or 0x1D or 0x1E ? 0x3F : 0x31);
                return;
            }
            if (phase != 0)
            {
                EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac);
                if ((sbyte)((byte)s.Y - s.T4B0) >= 0)
                {
                    s.YVelInt = 1; s.XVelFrac = s.XVelInt = s.YVelFrac = 0;
                    s.StateLow++;
                    return;
                }
            }
            else s.T4B0 = 0;
            bool right = (s.Direction & 1) != 0;
            if (right) EnemyBehaviors.IntegrateXPos(s);
            else EnemyBehaviors.IntegrateXNeg(s);
            if (phase != 0) return;
            if ((byte)s.X == (right ? 0xF8 : 0x08)) { RemoveBonusTarget(s, basket); return; }
            s.T490 = s.Direction;
            if (ctx.Objects.Slots[0].AnimNumber != 0x0D || !ctx.TouchTest(s)) return;
            s.T4B0 = s.XVelFrac = (byte)s.Y;
            s.YVelFrac = 0x6E; s.YVelInt = 1;
            s.Direction ^= 3;
            int free = ctx.FindFreeSlot();
            if (free >= 0)
            {
                var puff = ctx.Objects.Slots[free];
                puff.X = s.X; puff.Y = s.Y;
                puff.BehaviorParam = puff.XVelInt = puff.XVelFrac = puff.YVelFrac = puff.Behavior = 0;
                puff.YVelInt = 0;
                EnemyBehaviors.SpawnInit(ctx, free, 0x14);
            }
            s.StateLow++;
            // $960E ADC/SBC: the outgoing carry from $FA4C is still live.
            int sum = EnemyBehaviors.RngE4 + EnemyBehaviors.RngE5 + (free < 0 ? 1 : 0);
            EnemyBehaviors.RngE4 = (byte)(sum - EnemyBehaviors.RngE6 - (sum < 256 ? 1 : 0));
            byte roll = EnemyBehaviors.RngE6 = (byte)(EnemyBehaviors.RngE4 ^ EnemyBehaviors.RngE7);
            s.T480 = (byte)(roll < 0x34 ? 0 : roll < 0x60 ? 1 : roll < 0x80 ? 2 :
                            roll < 0x9A ? 3 : roll < 0x9E ? 4 : 5);
            if (roll >= 0xC4) RemoveBonusTarget(s, basket);
            else s.AnimNumber = ArenaByte(ctx, 0x9654, s.T480);
        }

        private static void RemoveBonusTarget(ObjectSystem.Slot s, ObjectSystem.Slot basket)
        {
            basket.T4A0--;
            EnemyBehaviors.KillSlot(s);
        }

        // Bank 1 $9350. The timer is displayed directly from the slot-5 part table.
        private static void BonusController(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.T4A0 = 0;
                if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges(ctx.Player.WorldId == 2);
                s.T480 = s.T490 = 60;
                s.StateLow++;
            }
            if (s.T490 == 0)
            {
                s.T490 = 60;
                SpawnBonusItem(ctx);
            }
            s.T490--;
            if (s.T480 == 0)
            {
                s.T480 = 60;
                byte[] hud = ctx.Player.BonusHudParts;
                if ((s.StateLow & 2) == 0)
                {
                    if (s.T4A0 != 0)
                    {
                        ctx.Player.PendingEvent = ctx.Player.BonusReturnSection;
                        ctx.Player.PendingMissionFlag = 0;
                        return;
                    }
                    hud[12] = 0x79;
                    if (--hud[10] == 0x70) s.T4A0++;
                    s.StateLow++;
                    return; // $93BB skips the decrement on the borrow
                }
                if (--hud[12] == 0x70) s.StateLow--;
            }
            s.T480--;
        }

        private static void SpawnBonusItem(EnemyDispatcher ctx)
        {
            var basket = ctx.Objects.Slots[15];
            bool falling = ctx.Player.PendingMissionFlag == 0xFF;
            int position = 0;
            if (!falling)
            {
                if (basket.T4A0 == 5) return;
                int roll = EnemyBehaviors.RngOrbVolley(ctx.Player.X, basket.T4A0 > 5) & 7;
                position = ArenaByte(ctx, 0x946E, roll);
                if (position == basket.T490)
                    position = ArenaByte(ctx, 0x946E, roll + 1 < 6 ? roll + 1 : 0);
                basket.T490 = (byte)position;
            }
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            var item = ctx.Objects.Slots[index];
            if (falling) // $93D6-$941F
            {
                EnemyBehaviors.SpawnInit(ctx, index, 0x38);
                EnemyBehaviors.RngE5 += EnemyBehaviors.RngE6;
                item.X = (ushort)((ctx.Player.X & 0xFF00) | ArenaByte(ctx, 0x9420, EnemyBehaviors.RngE5 & 31));
                item.Y = (ushort)(ctx.Player.Y & 0xFF00);
                item.YVelFrac = item.Health = 0; // $93F3/$93F6, even when reusing a former enemy slot
                item.YVelInt = 1;
                item.Direction = 4;
                item.Behavior = 0x0B;
                item.BehaviorParam = 0x50;
            }
            else // $9476-$94D5 uses $FA6C, retaining the reused slot's flags
            {
                EnemyBehaviors.SetAnim(item, 0x3D);
                item.Active = true;
                item.StateLow = 0x80;
                item.Behavior = 0x5D;
                item.BehaviorParam = 0x10;
                byte x = ArenaByte(ctx, 0x94D6, position);
                item.X = (ushort)((basket.X & 0xFF00) | x);
                item.Y = (ushort)((basket.Y & 0xFF00) | ArenaByte(ctx, 0x94DC, position));
                item.XVelFrac = 0; item.XVelInt = 1;
                item.Direction = (byte)(x == 0xE8 ? 2 : 1);
                basket.T4A0++;
            }
        }

        // ---- 2.6 Megavolt (mission 5) ----

        // Bank 1 $A977-$AC8F. $3B and the intro animation reset are shared by Dispatch.
        private static void Megavolt(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int phase = s.StateLow & 15;
            if (phase == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 1;
                s.StateLow++; s.T490 = 0x1E;
                if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges();
                return;
            }
            HitFlash(ctx, s);
            if (s.Behavior == 0x4F) return;
            bool missed = !TakeProjectileHit(ctx, s); // $B3F4/$B3F6 supplies carry to $AAB7
            switch (phase)
            {
                case 1:
                    if (s.AnimFrame == 9 && s.AnimTimer == 2)
                    {
                        EnemyBehaviors.SetAnim(s, 0x59);
                        s.StateLow++;
                    }
                    break;
                case 2:
                    MegavoltPatrol(s);
                    if ((byte)s.X is 0xDC or 0x24)
                    {
                        s.StateLow++;
                        EnemyBehaviors.FacePlayerApply(ctx, s);
                        EnemyBehaviors.SetAnim(s, 0x58);
                        s.YVelFrac = 0x8E; s.YVelInt = 6;
                    }
                    break;
                case 3:
                    if (!MegavoltJumpLands(s, ctx, out bool carry)) return;
                    bool attack = (EnemyBehaviors.RngE7PlusE6(carry) & 1) != 0;
                    s.T4A0 = (byte)(attack ? 0xFF : 0);
                    if (attack) ctx.Sfx?.Invoke(0x3B);
                    EnemyBehaviors.SetAnim(s, (byte)(attack ? 0x5A : 0x58));
                    s.YVelFrac = 0x8E; s.YVelInt = 6;
                    s.StateLow++;
                    break;
                case 4:
                case 5:
                    if (phase == 5 || s.T4A0 == 0)
                    {
                        if (MegavoltJumpLands(s, ctx, out _))
                        {
                            EnemyBehaviors.SetAnim(s, 0x5A);
                            ctx.Sfx?.Invoke(0x3B);
                            s.T4A0 = 0xFF;
                        }
                        else if (s.YVelInt == 5) EnemyBehaviors.SetAnim(s, 0x58);
                        return;
                    }
                    if (s.T490 != 0) { s.T490--; return; }
                    s.T490 = 0x1E;
                    int pattern = EnemyBehaviors.RngE7PlusE6(missed) & 3;
                    bool aimed = pattern is 1 or 2; // $AAEC
                    EnemyBehaviors.FacePlayerApply(ctx, s);
                    if (!aimed) ctx.Sfx?.Invoke(0x3C);
                    MegavoltFire(s, ctx, aimed);
                    if (aimed) ctx.Sfx?.Invoke(0x3C);
                    EnemyBehaviors.SetAnim(s, (byte)(aimed ? 0x5B : 0x5C));
                    s.StateLow = 0x86;
                    break;
                case 6:
                    if (s.AnimTimer != 12) return;
                    EnemyBehaviors.SetAnim(s, 0x59);
                    s.StateLow++;
                    EnemyBehaviors.CutVelocity(s);
                    break;
                case 7:
                    MegavoltPatrol(s);
                    ctx.FallLand(s, 0x56, 2);
                    if (ctx.ProbeResult == 0)
                    {
                        s.StateLow++;
                        EnemyBehaviors.CutVelocity(s);
                    }
                    break;
                case 8: // $F4D7, including the type-1 velocity gate
                    EnemyBehaviors.IntegrateYSub(s);
                    EnemyBehaviors.ApplyGravity(s, ctx.Player.GravityFrac);
                    int floor = ctx.Probe(s, 0x56, 2);
                    if (floor == 0 || (floor == 1 && (byte)s.YVelInt >= 0xFC)) return;
                    EnemyBehaviors.SnapToFloor(ctx, s);
                    EnemyBehaviors.CutVelocity(s);
                    s.StateLow = 0x82;
                    break;
            }
        }

        private static void MegavoltPatrol(ObjectSystem.Slot s)
        {
            if ((s.T480 & 1) != 0)
            {
                EnemyBehaviors.WalkFaceR(s);
                EnemyBehaviors.IntegrateXPos(s);
                if ((byte)s.X >= 0xF0) s.T480 ^= 1;
            }
            else
            {
                EnemyBehaviors.WalkFaceL(s);
                EnemyBehaviors.IntegrateXNeg(s);
                if ((byte)s.X < 0x10) s.T480 ^= 1;
            }
        }

        private static bool MegavoltJumpLands(ObjectSystem.Slot s, EnemyDispatcher ctx, out bool snapCarry)
        {
            snapCarry = false;
            EnemyBehaviors.ApplyYVelocityDecay(s, ctx.Player.GravityFrac);
            if (s.YVelInt >= 0 || ctx.Probe(s, 0x56, 2) == 0) return false;
            snapCarry = (byte)s.Y >= (ctx.ProbePointY & 15) || (s.Y >> 8) != 0;
            EnemyBehaviors.SnapToFloor(ctx, s);
            return true;
        }

        // $AC50/$AC60 are one 8.8 component, $AC70/$AC80 the same component a quarter turn later.
        private static readonly ushort[] MegavoltShotSpeed = { 0,0x00C3,0x016A,0x01D9,0x0200,0x01D9,0x016A,0x00C3 };

        private static void MegavoltFire(ObjectSystem.Slot s, EnemyDispatcher ctx, bool aimed)
        {
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            var shot = ctx.Objects.Slots[index];
            shot.X = aimed ? (ushort)(s.X + ((s.Direction & 2) == 0 ? 16 : -16)) : s.X;
            shot.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - (aimed ? 2 : 8)));
            EnemyBehaviors.SpawnInit(ctx, index, 0x5D);
            shot.Behavior = (byte)(aimed ? 0x55 : 0x5B);
            shot.BehaviorParam = (byte)(aimed ? 2 : 15);
            if (!aimed) return;
            shot.StateLow = 0x82;
            int sector = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, s)];
            shot.Direction = EnemyBehaviors.DirToSector(ctx, s);
            ushort xSpeed = MegavoltShotSpeed[sector & 7], ySpeed = MegavoltShotSpeed[(sector + 4) & 7];
            shot.XVelFrac = (byte)xSpeed; shot.XVelInt = (byte)(xSpeed >> 8);
            shot.YVelFrac = (byte)ySpeed; shot.YVelInt = (sbyte)(ySpeed >> 8);
        }

        private static void MegavoltShotA(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 4;
                s.T490 = 0; s.T480 = 0x3C; s.StateLow++;
            }
            EnemyBehaviors.IntegrateYWrappedSubtract(s);
            if ((s.StateLow & 2) != 0 || (byte)s.Y != 0) return;
            int index = ctx.FindFreeSlot();
            if (index < 0) return;
            var child = ctx.Objects.Slots[index];
            child.X = ctx.Player.X;
            child.Y = (ushort)(s.Y & 0xFF00);
            EnemyBehaviors.SpawnInit(ctx, index, 0x5D);
            child.Behavior = 0x5C; child.BehaviorParam = 0; child.Flags = 0xD8;
            s.StateLow++; s.T480--;
        }

        private static void MegavoltShotB(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 7;
                s.StateLow++; s.T480 = 0x1E;
            }
            if (s.T480 != 0) { s.T480--; return; }
            s.BehaviorParam = 2; s.Flags = 0xD0;
            EnemyBehaviors.IntegrateYRideSlot(s);
        }

        // ---- 2.7 Steelbeak (mission 6) ----

        // Bank 1 contains the boss and drone motion and attack tables for this arena.
        private static byte ArenaByte(EnemyDispatcher ctx, int address, int index)
            => ((LevelTileMap)ctx.Tiles).ArenaData[address - 0x8000 + index];

        private static void Steelbeak(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int phase = s.StateLow & 15;
            if (phase == 0) // $AD8E: the barrier controller starts the descent.
            {
                s.YVelInt = 0; s.YVelFrac = 0x70;
                s.XVelInt = 2; s.XVelFrac = 0x80;
                if (ctx.Player.SteelbeakReleased == 0) return;
                EnemyBehaviors.IntegrateYRideSlot(s);
                if ((byte)s.Y == 0x70) s.Flags &= 0xDF;
                if ((byte)s.Y != 0xB0) return;
                EnemyBehaviors.SetAnim(s, 0x5F);
                ctx.Player.ChrLatch0 = 0x8B;
                s.T490 = 0x1E; s.T4A0 = 0x3C;
                s.StateLow++;
                return;
            }

            HitFlash(ctx, s);
            if (phase == 3) ConvertWeakProjectile(ctx, s);
            if (s.Behavior == 0x4F) return;
            if (phase != 3) TakeProjectileHit(ctx, s);
            switch (phase)
            {
                case 1:
                case 3:
                    bool right = (s.T480 & 1) != 0;
                    if (right) { s.Flags |= 0x40; EnemyBehaviors.IntegrateXPos(s); }
                    else { s.Flags &= 0xBF; EnemyBehaviors.IntegrateXNeg(s); }
                    if (right ? (byte)s.X >= 0xE0 : (byte)s.X < 0x20)
                    {
                        s.T480 ^= 1;
                        if (phase == 1 && ArenaByte(ctx, 0xAF81, EnemyBehaviors.RngE5Mask15(right) & 15) == 0)
                        {
                            ctx.Sfx?.Invoke(0x3E);
                            EnemyBehaviors.SetAnim(s, 0x65);
                            s.StateLow++;
                        }
                    }
                    if (phase == 3 && (byte)ctx.Player.Y == 0xB4) s.StateLow++;
                    break;
                case 2:
                    if (s.AnimTimer != 8) return;
                    EnemyBehaviors.SetAnim(s, 0x63);
                    s.XVelInt = 1; s.XVelFrac = 0;
                    s.StateLow++;
                    break;
                case 4:
                    if (s.AnimNumber != 0x66)
                    {
                        if (s.T490 == 0)
                        {
                            ctx.Sfx?.Invoke(0x3D);
                            EnemyBehaviors.SetAnim(s, 0x66);
                            EnemyBehaviors.FacePlayerApply(ctx, s);
                        }
                        s.T490--;
                    }
                    else if (s.AnimFrame == 1 && s.AnimTimer == 8) SteelbeakThrow(ctx, s);
                    break;
                case 5:
                    s.AnimFrame = s.AnimTimer = 0;
                    if (s.T4A0 == 0)
                    {
                        s.StateLow = 0x81;
                        s.XVelInt = 2; s.XVelFrac = 0x80;
                        s.T490 = 0x1E; s.T4A0 = 0x3D;
                    }
                    s.T4A0--;
                    break;
            }
        }

        private static void SteelbeakThrow(EnemyDispatcher ctx, ObjectSystem.Slot s)
        {
            int slot = ctx.FindFreeSlot();
            if (slot < 0) return;
            var shot = ctx.Objects.Slots[slot];
            shot.Direction = s.Direction;
            int offset = s.Direction & 2;
            int dx = ArenaByte(ctx, 0xAF29, offset) | ArenaByte(ctx, 0xAF2A, offset) << 8;
            shot.X = (ushort)(s.X + dx);
            shot.Y = (ushort)((s.Y & 0xFF00) | (byte)(s.Y - 2));
            EnemyBehaviors.SpawnInit(ctx, slot, 0x64);
            shot.Behavior = 0x0B; shot.BehaviorParam = 0x10; shot.XVelFrac = 0;
            int index = EnemyBehaviors.RngE6PlusE4((byte)s.Y >= 2) & 15;
            shot.XVelInt = ArenaByte(ctx, 0xAF2D, index);
            EnemyBehaviors.SetAnim(s, 0x5F);
            s.StateLow++;
        }

        private static void SteelbeakMinion(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.YVelFrac = 0; s.YVelInt = 2;
                s.StateLow++;
                if (ctx.Tiles is LevelTileMap map) map.ClearArenaEdges(oddPage: true);
                s.T480 = 0x1E; s.Health = 0;
                s.T4B0 = ArenaByte(ctx, 0xB126, EnemyBehaviors.RngE5Mask15(true) & 3);
            }
            if (DefeatTimer != 0)
            {
                if (DefeatTimer == 1)
                {
                    ctx.RestorePlayerIdle();
                    EnemyBehaviors.SetAnim(s, 0x61);
                }
                ctx.Player.IntroHoldFlag = --DefeatTimer;
                s.AnimFrame = s.AnimTimer = 0;
                return;
            }
            switch (s.StateLow & 15)
            {
                case 1:
                    EnemyBehaviors.IntegrateYRideSlot(s);
                    if ((byte)s.Y >= 0x48) s.StateLow++;
                    return;
                case 2:
                    if (s.T480 != 0) { s.T480--; return; }
                    s.StateLow++;
                    s.Direction = s.XVelFrac = s.XVelInt = s.YVelFrac = s.T4A0 = 0;
                    s.YVelInt = -2;
                    s.T480 = (byte)(s.Behavior == 0x60 ? 7 : 9);
                    s.T490 = (byte)(s.Behavior == 0x60 ? 7 : 4);
                    return;
            }

            if (s.T4B0 == 0)
            {
                bool noSlot = !SteelbeakMinionFire(s, ctx);
                s.T4B0 = ArenaByte(ctx, 0xB126, EnemyBehaviors.RngE5Mask15(noSlot) & 3);
            }
            s.T4B0--;
            if (s.T480 == 0)
            {
                if (ctx.Player.SteelbeakReleased == 0)
                {
                    int target = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, s)];
                    int difference = ((s.Direction + 8 - target) & 15) - 8;
                    s.Direction = (byte)((s.Direction - System.Math.Sign(difference)) & 15);
                }
                int index = s.Direction + s.T4A0;
                s.YVelFrac = ArenaByte(ctx, 0xB0C9, index);
                s.YVelInt = (sbyte)ArenaByte(ctx, 0xB0D9, index);
                s.XVelFrac = ArenaByte(ctx, 0xB0E9, index);
                s.XVelInt = ArenaByte(ctx, 0xB0F9, index);
                s.Flags = (byte)((s.Flags & 0xBF) | ArenaByte(ctx, 0xB109, index));
                s.T480 = s.T490;
            }
            s.T480--;
            int fx = s.XFrac + s.XVelFrac;
            s.XFrac = (byte)fx;
            s.X = (ushort)(s.X + (sbyte)s.XVelInt + (fx >> 8));
            int fy = s.YFrac + s.YVelFrac;
            s.YFrac = (byte)fy;
            int y = (byte)(s.Y + s.YVelInt + (fy >> 8));
            int page = s.Y & 0xFF00;
            s.Y = (ushort)(y == 0 ? page - 0x100 + 0xF0 : y == 255 ? page + 0x110 : page + y);
        }

        private static bool SteelbeakMinionFire(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            int slot = ctx.FindFreeSlot();
            if (slot < 0) return false;
            var shot = ctx.Objects.Slots[slot];
            shot.X = s.X; shot.Y = s.Y;
            EnemyBehaviors.SpawnInit(ctx, slot, 0x62);
            shot.Behavior = 0x0B; shot.BehaviorParam = 0x0F; shot.Health = 0;
            int sector = EnemyBehaviors.SectorTable[EnemyBehaviors.SectorToPlayer(ctx, s)];
            shot.Direction = ArenaByte(ctx, 0xA967, sector);
            shot.XVelFrac = ArenaByte(ctx, 0xB194, sector);
            shot.XVelInt = ArenaByte(ctx, 0xB1A4, sector);
            shot.YVelFrac = ArenaByte(ctx, 0xB1B4, sector);
            shot.YVelInt = (sbyte)ArenaByte(ctx, 0xB1C4, sector);
            return true;
        }

        private static void SteelbeakBarrier(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.T480 = 0x2D; s.T4A0 = 0x78; s.StateLow++;
            }
            if (s.T4A0 != 0) { s.T4A0--; return; }
            if (s.HitFlash == 0 && ctx.ProjectileOverlapHit(s))
            {
                s.HitFlash = 0x1E;
                ctx.Sfx?.Invoke(0x1D);
                if (ctx.Player.WeaponSelected == 2)
                    for (int i = 2; i <= 3; i++)
                        if (ctx.Objects.Slots[i].Active) ctx.Objects.Slots[i].StateLow = 0x83;
                if (++s.T490 == 8)
                {
                    ((LevelTileMap)ctx.Tiles).OpenSteelbeakArena();
                    ctx.Player.SteelbeakReleased++;
                    SteelbeakBarrierSpawn(ctx, s, true);
                    EnemyBehaviors.KillSlot(s);
                    return;
                }
            }
            if (s.HitFlash != 0) s.HitFlash--;
            if (s.T480 != 0) { s.T480--; return; }
            s.T480 = 0x2D;
            int count = 0;
            for (int i = 15; i > 6; i--)
                if (ctx.Objects.Slots[i].Active && ctx.Objects.Slots[i].AnimNumber == 0x61) count++;
            if (count != 2) SteelbeakBarrierSpawn(ctx, s, false);
        }

        private static void SteelbeakBarrierSpawn(EnemyDispatcher ctx, ObjectSystem.Slot parent, bool heal)
        {
            int slot = ctx.FindFreeSlot();
            if (slot < 0) return;
            var child = ctx.Objects.Slots[slot];
            child.X = (ushort)((parent.X & 0xFF00) | (heal ? 0xE0 : 0x78));
            child.Y = (ushort)((parent.Y & 0xFF00) | (heal ? 0x37 : 0));
            EnemyBehaviors.SpawnInit(ctx, slot, (byte)(heal ? 0x22 : 0x61));
            child.Behavior = (byte)(heal ? 8 : 0x5F);
            child.BehaviorParam = (byte)(heal ? 2 : 0x49);
            if (heal) child.Health = 0;
        }

        private static void SteelbeakFlame(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 15) == 0)
            {
                s.XVelFrac = 0; s.XVelInt = 4; s.T480 = 0x95; s.StateLow++;
            }
            if (s.T480 != 0) { s.T480--; return; }
            s.Flags = 0xD0;
            if ((s.Direction & 1) != 0)
            {
                EnemyBehaviors.IntegrateXPos(s);
                if ((byte)s.X >= 0xF0) s.Direction ^= 3;
            }
            else
            {
                EnemyBehaviors.IntegrateXNeg(s);
                if ((byte)s.X < 0x10) s.Direction ^= 3;
            }
        }

        // ---- Hidden bonus entrances ($70-$7D → $96C9) ----

        private static readonly byte[] DoorScript5B =
            { 0x0F,0x11,0x13,0x15,0x17,0x19,0x1B,0x1D,0x1F,0x21,0x23,0x25,0x27,0x29 }; // $970C
        private static readonly byte[] DoorScript9C =
            { 0x10,0x12,0x14,0x16,0x18,0x1A,0x1C,0x1E,0x20,0x22,0x24,0x26,0x28,0x2A }; // $971A
        private static readonly byte[] DoorFlag66 =
            { 0xFF,0xF0,0xFF,0xF0,0xFF,0xF0,0xFF,0xF0,0xFF,0xF0,0xFF,0xF0,0xFF,0xF0 }; // $9728

        /// <summary>$96C9: a shot reveals the door. Touching it starts the bonus instructions.</summary>
        private static void BonusDoor(ObjectSystem.Slot s, EnemyDispatcher ctx)
        {
            if ((s.StateLow & 0x0F) == 0)
            {
                if (!ctx.ProjectileOverlapHit(s)) return;
                s.Flags = 0x90;
                ctx.Sfx?.Invoke(0x1C);
                s.StateLow++;
                return;
            }
            if (!ctx.TouchTest(s)) return;
            ctx.Sfx?.Invoke(0x23);
            ctx.Player.State = 0x14;
            int idx = s.Behavior & 0x0F;
            ctx.Player.PendingEvent = DoorScript5B[idx];
            ctx.Player.BonusReturnSection = DoorScript9C[idx];
            ctx.Player.PendingMissionFlag = DoorFlag66[idx];
            EnemyBehaviors.MarkPlacement(ctx, s);
            EnemyBehaviors.KillSlot(s);
        }
    }
}
