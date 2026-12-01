using System;

namespace Darkwing.Core
{
    public sealed class ActorEventTiming
    {
        public Func<int, int> PeekSfxEnqueueCycles;
        public Func<byte> ReadHookLatch;

        public int Enqueue(int sound)
        {
            if (PeekSfxEnqueueCycles == null) throw new NotSupportedException("F850 actual queue owner absent");
            int cycles = PeekSfxEnqueueCycles(sound);
            if (cycles != 42 && cycles != 27) throw new NotSupportedException("F850 queue owner unsupported");
            return cycles;
        }

        public int ProjectileDamageTail(ObjectSystem objects, PlayerCore player, ObjectSystem.Slot target, int projectileIndex)
        {
            var projectile = objects.Slots[projectileIndex];
            int cycles = 2 + 4 + 2; // $8069 BCS not taken, LDA $04E0,X / CMP #$34
            bool gated = target.Behavior is 0x34 or 0x1E;
            cycles += target.Behavior == 0x34 ? 3 : 2 + 2 + (gated ? 3 : 2 + 3);
            bool deflect = false;
            if (gated)
            {
                int delta = (byte)projectile.Y - (byte)target.Y;
                cycles += 3 + 4 + 4 + (delta >= 0 ? 3 : 2);
                if (delta < 0) cycles += 2 + 4 + 2 + ((byte)delta >= 0xFC ? 3 : 2);
                deflect = delta >= 0 || (byte)delta >= 0xFC;
            }
            if (!deflect) cycles += 4 + (target.Health >= 128 ? 2 : 3); // $808B/$808E
            if (deflect || target.Health >= 128)
                return cycles + 6 + SpecialDeath(projectile, target) + 3 + ContactTail(objects, player, target, this);
            bool bolt = projectile.Behavior == 3 && projectile.AnimNumber == 0x17;
            if ((!bolt && (projectile.AnimNumber != 0x13 || projectile.Behavior != 1)) || target.Behavior == 5)
                throw new NotSupportedException("806B projectile damage variant");
            cycles += 4; // $8096 LDA $05A0,X
            int deathSound;
            if (bolt && target.Health != 0)
            {
                // $809B..$80D1. Anim $17 reaches all three DECs; BMI goes to the death handler.
                int hitSound = Enqueue(0x1D);
                cycles += 2 + 2 + 6 + hitSound + 3 + 4 + 6 * (2 + 2) + 2 + 3 + 3 * 7 + 4;
                if (target.Health >= 3)
                    return cycles + 2 + 2 + 5 + 3 + 4 + 2 + 2 + 4 + 2 + 4 + ContactTail(objects, player, target);
                cycles += 3;
                if (hitSound == 42 && player.TimingNextAudioSlotEmpty == null)
                    throw new NotSupportedException("8138 second sound ring slot unavailable");
                deathSound = hitSound == 42 && player.TimingNextAudioSlotEmpty() ? 42 : 27;
            }
            else if (target.Health != 0)
            {
                cycles += 2 + 2 + 6 + Enqueue(0x1D) + 3 + 4 + 2 + 3 + 7 + 4 + 2
                    + 2 + 5 + 3 + 4 + 2 + 2 + 4 + 2 + 2 + 2 + 2 + 6 + 63 + 3;
                return cycles;
            }
            else { cycles += 3; deathSound = Enqueue(0x1E); }
            cycles += 4 + 2 + 2 + 3 + 4 + 2 + 2 + 4 + 2;
            cycles += bolt ? 3 : 2 + 2 + 2 + 6 + 63;
            cycles += 2 + 5 + 2 + 5 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 6 + deathSound;
            var dead = new ObjectSystem.Slot { Active = true, Flags = target.Flags, Behavior = 5, BehaviorParam = 0 };
            return cycles + ContactTail(objects, player, dead);
        }

        private static readonly byte[] SpecialDeathBehaviors = { 0x0F, 0x17, 0x1D, 0x2A, 0x34, 0x30, 0x32, 0x42 };
        private static readonly byte[] PopDirections = { 0x01, 0x02, 0x09, 0x05, 0x0A, 0x06 };

        /// <summary>$81C0: only eight behaviours react. A gas/bolt shot ($14/$16) is removed ($821D);
        /// any other live shot turns into a friendly pop ($822E mirror, $81FD speeds, SFX $1A).</summary>
        private int SpecialDeath(ObjectSystem.Slot projectile, ObjectSystem.Slot target)
        {
            int index = Array.IndexOf(SpecialDeathBehaviors, target.Behavior);
            int cycles = 4;
            if (index < 0) return cycles + SpecialDeathBehaviors.Length * (2 + 2) + 3 + 6;
            cycles += index * (2 + 2) + 2 + 3 + 3 + 4 + 2;
            if (projectile.Behavior == 0x1F) return cycles + 3 + 6;
            cycles += 2 + 4 + 2;
            if (projectile.AnimNumber == 0x14) return cycles + 4 + 30;
            cycles += 2 + 2;
            if (projectile.AnimNumber == 0x16) return cycles + 4 + 30;
            cycles += 2 + 6 + 3 + 4 + 2 + 2 + 4;               // JSR $822E: LDY / LDA / CMP #$1F / BEQ / LDA $0580,Y
            int turn = Array.IndexOf(PopDirections, projectile.Direction);
            cycles += turn < 0 ? PopDirections.Length * (2 + 2) + 6 : turn * (2 + 2) + 2 + 3 + 2 + 5 + 6;
            return cycles + 2 + 5 + 5 + 2 + 5 + 5 + 2 + 5 + 2 + 5 + 2 + 6 + Enqueue(0x1A) + 6;
        }

        public static int ContactTail(ObjectSystem objects, PlayerCore player, ObjectSystem.Slot target, ActorEventTiming events = null)
        {
            int cycles = 3;
            if (player.InvulnFrames != 0) return cycles + 3 + 3;
            cycles += 2 + 6 + ActorBank6Timing.TouchNoHit(objects, player, target, out bool hit);
            if (!hit) return cycles + 3 + 3;
            byte animation = objects.Slots[0].AnimNumber;
            if (animation == 4 || animation == 0x0D)
                throw new NotSupportedException("816F cape contact");
            cycles += 2 + 4 + 2 + 2 + 2 + 2 + 4 + 2;
            if (target.AnimNumber < 0x3F) return cycles + 3 + 3;
            cycles += 2 + 3 + 2;
            if (player.State == 7) return cycles + 3 + 3;
            cycles += 2 + 2;
            if (player.State == 0x12) return cycles + 3 + 3;
            if (events == null) throw new NotSupportedException("8162 damage sound queue owner unavailable");
            return cycles + 2 + 2 + 6 + events.Enqueue(0x15) + 2 + 3 + 6
                + HurtPlayerCycles(player, target.AnimNumber, player.State) + 3;
        }

        // $F9C2 entered with $7C=$3C. The attacker's animation and the current heart tiles
        // select the hurt pose and the rung of the health ladder read by the original routine.
        internal static int HurtPlayerCycles(PlayerCore player, byte hazardAnimation, byte state)
        {
            int cycles = 3 + 2 + 2 + 2 + 2 + 3 + 3;
            if (state == 4) cycles += 2 + 3;
            else if (state == 0x0E) cycles += 2 + 2 + 2 + 3;
            else if (state == 0x0D) cycles += 2 + 2 + 2 + 2 + 2 + 3;
            else
            {
                cycles += 3 * (2 + 2) + 6 + 3 + 2; // $F9DC JSR $FA29
                if (player.CheckpointId == 8)
                    cycles += 2 + 4 + 2 + (hazardAnimation == 0x4D ? 2 + 2 + 3 : 3 + 2);
                else if (player.CheckpointId == 0x0C)
                    cycles += 3 + 2 + 2 + 4 + 2 + (hazardAnimation == 0x5D ? 2 + 2 + 3 : 3 + 2);
                else cycles += 3 + 2 + 3 + 2;
                cycles += 6 + 6 + 20; // $FA4B RTS; JSR $FA78 and its pose writes
            }
            cycles += 3 + 3 + 2 + 3 + 4 + 2;
            if (player.HitLadder == 0) return cycles + 2 + 2 + 4 + 6;
            cycles += 3 + 4 + 2;
            if (player.HitLadder == 1) return cycles + 2 + 2 + 4 + 6;
            cycles += 4 + 4 + 2; // taken $F9FC crosses the page
            if (player.HitLadder == 2) return cycles + 2 + 2 + 4 + 6;
            return cycles + 3 + 2 + 4 + 2 + 3 + 2 + 3 + 2 + 4 + 2 + 6 + 20 + 6;
        }

        public static int DeathDebris(ObjectSystem objects, ObjectSystem.Slot target)
        {
            int free = -1;
            int scan = 2;
            for (int slot = 15; slot >= 5; slot--)
            {
                scan += 4;
                if (!objects.Slots[slot].Active) { scan += 3 + 2 + 6; free = slot; break; }
                scan += 2 + 2 + 2 + (slot == 5 ? 2 : 3);
            }
            if (free < 0) return 6 + scan + 2 + 6 + 3 + 6;
            if (target.AnimNumber == 0x38) throw new NotSupportedException("8741 debris alternate table");
            int cycles = 6 + scan + 2 + 3 + 4 * (4 + 5) + 2 + 5 + 2 + 5 + 4 + 2 + 3;
            int next = (EnemyBehaviors.RngE5 + EnemyBehaviors.RngE6 + (target.AnimNumber >= 0x38 ? 1 : 0)) & 255;
            cycles += 3 + 3 + 3 + 2;
            if (next < 0x7F) return cycles + 3 + 6;
            cycles += 2 + 2 + 2 + 3 + 4 + 3 + 6 + 37 + 2 + 5 + 2 + 5 + 2 + 5;
            int second = (EnemyBehaviors.RngE7 + next + 1) & 255;
            cycles += 3 + 3 + 3;
            foreach (int match in new[] { 0x30, 0x50, 0x80, 0xA0 })
            {
                cycles += 2;
                if (second == match) return cycles + 3 + 2 + 6 + 37 + 6;
                cycles += 2;
            }
            return cycles + 6;
        }
    }
}
