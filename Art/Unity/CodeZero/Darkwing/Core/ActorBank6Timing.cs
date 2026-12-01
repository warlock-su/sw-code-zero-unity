using System;

namespace Darkwing.Core
{
    public static class ActorBank6Timing
    {
        private static readonly byte[] CorpseSwapAnims = { 0xA0, 0x7E, 0x7F, 0x69, 0x6B, 0x6A, 0x72 };
        private static readonly byte[] BayonetPhases = { 9,10,11,12,13,14,15,1,2,3,4,5,6,7 };
        private static readonly byte[] BayonetX = { 0,0,0x61,0,0xB5,0,0xEC,0,0,1,0xEC,0,0xB5,0,0x61,0,0,0,0x9F,0xFF,0x4B,0xFF,0x14,0xFF,0,0xFF,0x14,0xFF,0x4B,0xFF,0x9F,0xFF };
        public static int DispatchEnvelope(ObjectSystem.Slot slot)
        {
            if (!slot.Active) return 4 + 3;
            if (slot.Behavior >= 0x47) return 4 + 2 + 4 + 2 + 3;
            return 4 + 2 + 4 + 2 + 2 + 4 + PageCross(0x825F, slot.Behavior) + 3
                + 4 + PageCross(0x82A7, slot.Behavior) + 3 + 2 + 3 + 2 + 3 + 5;
        }

        public static int PostProcessNoHit(ObjectSystem objects, PlayerCore player, ObjectSystem.Slot target, ActorEventTiming events = null)
        {
            int cycles = 4 + 2;
            if ((target.BehaviorParam & 0x40) == 0) cycles += 2 + 3;
            else
            {
                cycles += 3 + 4;
                if (target.HitFlash != 0)
                {
                    cycles += 2 + 2 + 2 + 2;
                    cycles += (target.HitFlash & 4) != 0 ? 3 + 4 + 2 + 5 : 2 + 4 + 2 + 5 + 3;
                    cycles += 7 + 3 + 3;
                }
                else
                {
                    cycles += 3 + 4 + 2 + 5 + 6;
                    bool projectileHit = false;
                    int projectileIndex = -1;
                    if (!target.Active || target.Behavior <= 4)
                        cycles += ProjectileTargetEarlyNoHit(objects, target);
                    else
                        cycles += ActorTailTiming.ProjectileNoHit(objects, target, out projectileHit, out projectileIndex);
                    if (projectileHit)
                    {
                        if (events == null) throw new NotSupportedException("8069 projectile hit context");
                        return cycles + events.ProjectileDamageTail(objects, player, target, projectileIndex);
                    }
                    cycles += 3 + 3;
                }
            }
            return cycles + ActorEventTiming.ContactTail(objects, player, target, events);
        }

        public static int ProjectileTargetEarlyNoHit(ObjectSystem objects, ObjectSystem.Slot target)
        {
            if (target.Active || (target.StateLow & 127) != 0)
                throw new NotSupportedException("FAAE nonzero-target early gate");
            int cycles = 2 + 3;
            for (int slotIndex = 4; slotIndex >= 2; slotIndex--)
            {
                var projectile = objects.Slots[slotIndex];
                cycles += 3 + 4;
                if (!projectile.Active) cycles += 3;
                else
                {
                    cycles += 2 + 4;
                    if ((projectile.Flags & 0x80) == 0) cycles += 3;
                    else
                    {
                        cycles += 2 + 4 + 2;
                        cycles += projectile.Behavior == 0x1F ? 3 : 2 + 4 + 3;
                    }
                }
                cycles += 5 + 3 + 2 + (slotIndex == 2 ? 2 : 4);
            }
            return cycles + 2 + 6;
        }

        public static int Behavior(ObjectSystem.Slot target, int slotIndex, PlayerCore player, ITileMap tiles, ActorEventTiming events = null)
        {
            if (target.Behavior == 0x10) return RailHandle(target, player, tiles, events);
            if (target.Behavior == 3) return ThunderBoltCycles(target, slotIndex, player, tiles);
            if (target.Behavior == 0x26) return RoamerCycles(target, player);
            if (target.Behavior is 0x36 or 0x3E) return FlingerApproach(target, player);
            if (target.Behavior == 0x39) return RollerCycles(target, player, tiles);
            if (target.Behavior == 0x3D) return MiniDoorCycles(target);
            if (target.Behavior == 0x0F && (target.StateLow & 2) != 0 && target.AnimNumber == 0x5E)
                return HeavyChargeJump(target, player, tiles);
            if (target.Behavior == 0 || target.Behavior == 0x44 || target.Behavior == 0x45) return 6;
            if (target.Behavior == 0x0F && (target.StateLow & 2) == 0)
            {
                int cycles = 4 + 2;
                bool initialize = (target.StateLow & 15) == 0;
                cycles += initialize ? 2 + 5 + 2 + 5 + 2 + 5 + 7 : 3;
                cycles += 4 + 2 + 2 + 4;
                int timer = initialize ? 0x3C : target.T480;
                if (timer != 0)
                {
                    cycles += 3 + 7 + 6 + DistanceX(target, player) + 2;
                    int delta = player.X - target.X;
                    int distance = delta >= 0 ? (byte)delta : (byte)-delta;
                    if (distance >= 0x48) return cycles + 2 + 6;
                    return cycles + 3 + 2 + 6 + 23 + 2 + 5 + 6;
                }
                cycles += 2 + 4 + 2;
                if (target.AnimNumber == 0x5C)
                {
                    cycles += 3 + 4 + 2;
                    if (target.AnimFrame != 1) return cycles + 3 + 6;
                    cycles += 2 + 4 + 2;
                    return cycles + (target.AnimTimer != 0x10 ? 3 : 2 + 2 + 6 + 23) + 6;
                }
                cycles += 2 + 2;
                if (target.AnimNumber != 0x5D) return cycles + 2 + 2 + 6 + 23 + 2 + 5 + 6;
                cycles += 3 + 4;
                int low = (byte)target.X;
                if (target.T490 == 0)
                {
                    cycles += 2 + 4 + 2 + 2 + 5;
                    low = (byte)(low - 2);
                    cycles += low != 0 ? 3 : 2 + 4 + 2 + 3;
                    cycles += 7;
                }
                else
                {
                    cycles += 3 + 4 + 2;
                    if (target.T490 != 4) cycles += 3 + 7;
                    else
                    {
                        cycles += 2 + 2 + 5 + 4 + 2 + 2 + 5;
                        low = (byte)(low + 2);
                        cycles += low != 0 ? 3 : 2 + 7;
                    }
                }
                cycles += 4 + 2;
                if (target.AnimFrame != 3) return cycles + 3 + 6;
                cycles += 2 + 4 + 2;
                if (target.AnimTimer != 0x10) return cycles + 3 + 6;
                throw new NotSupportedException("8F33 heavy charge spawn");
            }
            if (target.Behavior == 0x01)
            {
                if (slotIndex < 2 || player.State == 0x0C) throw new NotSupportedException("gas player slot or state0C");
                int cycles = 4 + 2;
                bool initialize = (target.StateLow & 15) == 0;
                byte velocity = initialize ? (byte)(target.AnimNumber == 0x18 ? 6 : 4) : target.XVelInt;
                byte fraction = initialize ? (byte)0 : target.XVelFrac;
                if (initialize)
                    cycles += 2 + 5 + 4 + 2 + (target.AnimNumber == 0x18 ? 4 + 2 : 2 + 2 + 3) + 5 + 7;
                else cycles += 4;
                cycles += 4 + 2;
                if (target.AnimNumber == 0x14) return cycles + 3 + 6;
                cycles += 2 + 2 + 4 + 2;
                bool left = (target.Direction & 1) == 0;
                cycles += left ? 3 : 2;
                cycles += 3 + 2;
                if (player.ScrollState == 4)
                {
                    cycles += 2 + 4 + 2;
                    bool edge = left ? (byte)target.X < 0x10 : (byte)target.X >= 0xF0;
                    cycles += edge ? 2 : 3;
                    if (edge) return cycles + 3 + IntegrateXValues(target, left, velocity, fraction);
                }
                else cycles += 3;
                int screenX = (target.X - player.ScrollX) & 255;
                cycles += 4 + 2 + 3 + 2;
                if (!left)
                {
                    if (screenX >= 0xFC) return cycles + 2 + 3 + 35;
                    cycles += 3 + 2 + 6;
                }
                else
                {
                    if (screenX < 8)
                    {
                        cycles += 2 + 4 + 2;
                        if ((byte)player.X >= 4) return cycles + 2 + 3 + 35;
                        return cycles + 3 + 3 + IntegrateXValues(target, true, velocity, fraction);
                    }
                    cycles += 3 + 2 + 6;
                }
                var motion = ActorMotion.From(target);
                cycles += ActorMotionTiming.MoveX(ref motion, velocity, fraction, left, left ? 15 : 12, 1, player, tiles);
                if (!left) cycles += 3;                                    // JMP $836B
                // $836B: a wall class ≥3 bursts the shot ($FA6C anim $14) or clears a gas cloud ($18).
                cycles += 3 + 2;
                byte wall = motion.ProbeClass;
                if (wall < 3) return cycles + 3 + 6;
                cycles += 2 + 2;
                if (wall == 7) return cycles + 3 + 6;
                cycles += 2 + 4 + 2;
                if (target.AnimNumber == 0x18) return cycles + 3 + 3 + ClearSlotCycles;
                return cycles + 2 + 2 + 6 + 23 + 6;
            }
            if (target.Behavior == 0x05)
            {
                // $86A2 corpse: state 0 spawns debris unless the anim is one of five; $86C9 swaps
                // seven anims for their falling pose ($FA6C) before the common $86F8 tail.
                int cycles = 4 + 2;
                if ((target.StateLow & 15) != 0) cycles += 3;
                else
                {
                    cycles += 2 + 7 + 4;
                    bool skipDebris = false;
                    foreach (int animation in new[] { 0x96,0x61,0x45,0x46,0x56 })
                    {
                        cycles += 2;
                        if (target.AnimNumber == animation) { cycles += 3; skipDebris = true; break; }
                        cycles += 2;
                    }
                    if (!skipDebris) cycles += 6 + ActorEventTiming.DeathDebris(player.Objects, target);
                }
                cycles += 6 + 18 + 4;
                int swap = Array.IndexOf(CorpseSwapAnims, target.AnimNumber);
                byte animationAfter = target.AnimNumber;
                if (swap < 0) cycles += CorpseSwapAnims.Length * (2 + 2) + 3;
                else
                {
                    cycles += swap * (2 + 2) + 2 + 3 + 2 + (swap <= 2 ? 3 : 0) + 6 + 23;
                    animationAfter = swap == 0 ? (byte)0xA2 : swap <= 2 ? (byte)0x44 : (byte)0xBA;
                }
                if (animationAfter == 0x5F || (target.StateLow & 2) != 0) throw new NotSupportedException("86F8 corpse turn");
                cycles += 4 + 2 + 2 + 4 + 2 + 3 + 3 + 4 + 2;
                bool left = (target.Direction & 1) != 0;
                cycles += left ? 2 + 6 + IntegrateX(target, true) + 3 : 3 + 6 + IntegrateX(target, false);
                return cycles + 6 + IntegrateAndDecayY(target, player.GravityFrac) + 6;
            }
            if (target.Behavior == 0x08 || target.Behavior == 0x09)
                return PickupTest(target, slotIndex, player, events, target.Behavior == 0x09);
            if (target.Behavior == 0x2A) return Behavior2A(target, player, events);
            if (target.Behavior == 0x0B) return Behavior0B(target);
            if (target.Behavior is 0x40 or 0x41) return HoverBomber(target, player, tiles);
            if (target.Behavior == 0x42) return Licker(target, player, tiles);
            if (target.Behavior == 0x43) return Lobber(target, player, tiles, events);
            if (target.Behavior == 0x21 || target.Behavior == 0x22) return Behavior21(target, player, tiles);
            if (target.Behavior == 0x25) return BombFrogCycles(target, player, tiles, events);
            if (target.Behavior == 0x2E) return ZipperCycles(target);
            if (target.Behavior == 0x3A)
            {
                // $9FCB: state 0 arms the walk-in velocities and flips $0580, then every state tests
                // $FB7B; a miss returns through BCS $A009, which crosses the $9F/$A0 page.
                int cycles = 4 + 2;
                cycles += (target.StateLow & 15) == 0 ? 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 4 + 2 + 5 + 7 : 3;
                int touch = TouchNoHit(player.Objects, player, target, out bool hit);
                // Contact: behaviour 5, $50=$13, $FA78 anim 9 (20), $51=$78, $F607 jump cut (18).
                if (hit) return cycles + 6 + touch + 2 + 2 + 5 + 2 + 3 + 2 + 6 + 20 + 2 + 3 + 6 + 18 + 6;
                return cycles + 6 + touch + 4 + 6;
            }
            if (target.Behavior == 0x1F)
            {
                bool left = target.Direction == 0x0A;
                int own = 4 + 2;
                if (target.Direction == 9) own += 3 + 6 + 3 + 3;
                else own += 2 + 2 + (left ? 3 + 6 + 3 : 2 + 3 + 6 + 3 + 3);
                return own + IntegrateX(target, left) + IntegrateYSubtract(target);
            }
            if (target.Behavior == 0x0A) return Behavior0A(target, slotIndex, player, tiles, events);
            if (target.Behavior == 0x0E && (target.StateLow & 15) == 0)
            {
                int deltaY = (byte)player.Y - (byte)target.Y;
                int magnitudeY = deltaY >= 0 ? deltaY : -deltaY;
                int distanceCycles = 4 + 2 + 4 + (deltaY >= 0 ? 3 : 2 + 2 + 2 + 2) + 6;
                if (magnitudeY < 8)
                {
                    int faceDirection = 2 + 5 + 4 + 2 + 4 + 4 + 4 + (target.X < player.X ? 3 : 2 + 2 + 5) + 6;
                    int faceFlags = 4 + 2 + 2 + 2 + 2 + 3 + 4 + 2 + 3 + 5 + 6;
                    int face = 6 + faceDirection + 6 + faceFlags + 6;
                    return 4 + 2 + 2 + 6 + distanceCycles + 2 + 2 + 2 + 6 + 23 + 2 + 5 + 6 + face + 7 + 6;
                }
                return 4 + 2 + 2 + 6 + distanceCycles + 2 + 3 + 6;
            }
            if (target.Behavior == 0x0E && (target.StateLow & 15) != 0)
            {
                int cycles = 4 + 2 + 3 + 4;
                byte velocity = target.XVelInt, fraction = target.XVelFrac;
                if (target.T480 != 0) cycles += 4;
                else
                {
                    if (target.T490 >= BayonetPhases.Length) throw new NotSupportedException("8DD3 phase outside table");
                    cycles += 2 + 4 + 4 + 2 + 2 + 4 + 5 + 4 + 5 + 4 + 5 + 4 + 5 + 4;
                    int tableIndex = BayonetPhases[target.T490] * 2;
                    short tableVelocity = (short)(BayonetX[tableIndex] | BayonetX[tableIndex + 1] << 8);
                    cycles += tableVelocity >= 0 ? 3 : 2 + 4 + 2 + 2 + 2 + 5 + 4 + 2 + 2 + 5;
                    int magnitude = Math.Abs((int)tableVelocity);
                    velocity = (byte)(magnitude >> 8); fraction = (byte)magnitude;
                    cycles += 7 + 4 + 2 + (target.T490 == 13 ? 2 + 2 + 5 : 3);
                    cycles += 3 + 2 + (player.AreaId == 5 ? 2 + 2 + 3 : 3 + 2 + 3) + 5;
                }
                cycles += 7 + 4 + 2 + 4 + 5 + 4 + 4 + 5 + 4 + 2;
                bool left = (target.Direction & 2) != 0;
                if (left) cycles += 3 + 6 + IntegrateXValues(target, true, velocity, fraction);
                else
                {
                    cycles += 2 + 6 + IntegrateXValues(target, false, velocity, fraction);
                    bool carry = target.X + velocity + ((target.XFrac + fraction) >> 8) > 65535;
                    cycles += carry ? 3 : 2 + 3;
                }
                return cycles + 6;
            }
            if (target.Behavior == 0x0C && (target.StateLow & 2) == 0
                && (target.T480 != 0 || (target.StateLow & 15) == 0) && target.AnimNumber != 0x43 && target.Health != 0)
            {
                if (slotIndex < 2 || player.State == 0x0C) throw new NotSupportedException("F200 push or EB52 state0C");
                bool initialize = (target.StateLow & 15) == 0;
                int velocityFraction = initialize ? 0 : target.XVelFrac;
                int velocity = initialize ? 1 : target.XVelInt;
                bool left = (target.Direction & 1) == 0;
                int fraction = left ? target.XFrac - velocityFraction : target.XFrac + velocityFraction;
                int nextX = (target.X + (left ? -velocity - (fraction < 0 ? 1 : 0) : velocity + (fraction >> 8))) & 65535;
                int integrate = IntegrateXValues(target, left, (byte)velocity, (byte)velocityFraction);
                int probe = new ActorProbeTiming(player, tiles).MeasureEmptyProbe(nextX, target.Y, left ? 3 : 0);
                int walk = 3 + 3 + 6 + integrate + 2 + 3 + 6 + probe + 3 + 2 + 3 + 4 + 2 + 5 + 6;
                int deltaX = player.X - nextX;
                int magnitudeX = deltaX >= 0 ? (byte)deltaX : (byte)-deltaX;
                if (magnitudeX < 0x32) throw new NotSupportedException("8C89 thug distance activation");
                int distance = 4 + 2 + 4 + 3 + 4 + 4 + 4 + (deltaX >= 0 ? 3 : 2 + 2 + 2 + 2) + 6;
                int own = 4 + 2 + (initialize ? 2 + 5 + 2 + 5 + 7 + 2 + 5 + 6 + 23 + 5 : 3)
                    + 4 + 2 + 2 + 4 + 2 + 4 + 2 + 2 + 7 + 2 + 4 + 2 + 2
                    + 2 + 6 + 3 + 4 + 2 + 6 + 2 + 3 + 6;
                return own + walk + distance - (left ? 2 : 0);
            }
            if (target.Behavior == 0x0C && (target.StateLow & 2) == 0 && (target.StateLow & 15) != 0)
            {
                int cycles = 4 + 2 + 3 + 4 + 2 + 2 + 4 + (target.T480 == 0 ? 3 : 2);
                cycles += 4 + 2 + (target.AnimNumber == 0x43 ? 3 : 2);
                if (target.AnimNumber != 0x43)
                {
                    if (target.T480 != 0) throw new NotSupportedException("8C64 unpriced moving thug");
                    return cycles + 2 + 6 + 23 + 2 + 5 + 6;
                }
                cycles += 7 + 4;
                if (target.T480 == 1) return cycles + 2 + 2 + 6 + 23 + 2 + 5 + 4 + 2 + 5 + 6;
                cycles += 3 + 4;
                if (target.Health == 0) return cycles + 3 + 6 + FaceApply(target, player) + 7 + 6;
                cycles += 2 + 6 + DistanceX(target, player) + 2;
                int delta = player.X - target.X;
                int magnitude = delta >= 0 ? (byte)delta : (byte)-delta;
                if (magnitude >= 0x32) return cycles + 3 + 6;
                return cycles + 2 + 6 + FaceApply(target, player) + 7 + 6;
            }
            if (target.Behavior == 0x0C && (target.StateLow & 2) != 0)
            {
                if (slotIndex < 2 || target.YVelInt >= 0 || player.State == 0x0C)
                    throw new NotSupportedException("8CBD falling thug slot or vertical branch");
                if (events?.ReadHookLatch == null || events.ReadHookLatch() != 0)
                    throw new NotSupportedException("F322 falling thug hook latch");
                int fractionY = target.YFrac - target.YVelFrac;
                int lowY = (byte)((byte)target.Y - (byte)target.YVelInt - (fractionY < 0 ? 1 : 0));
                int pageY = target.Y >> 8;
                if (lowY >= 0xF0) { lowY = (lowY + 16) & 255; pageY++; }
                int nextY = ((pageY & 255) << 8) | lowY;
                int floorCycles = 3 + 3 + 4 + 3 + 4 + 3 + 4 + 3 + 6 + IntegrateFallingY(target)
                    + 2 + 4 + 6 + DecayY(target, player.GravityFrac) + 3 + 2 + 6;
                var floorProbe = new ActorProbeTiming(player, tiles);
                floorCycles += floorProbe.MeasureProbe(target.X, nextY, 6, 3, out byte floor);
                floorCycles += 2 + 3 + 2;
                bool landed = floor != 0 && (floor != 1 || (floorProbe.LastPointY & 15) < 8);
                if (floor == 0) floorCycles += 3 + 6;
                else
                {
                    floorCycles += 2 + (floor != 1 ? 3 : 2 + 3 + 2 + 2 + (landed ? 2 : 3));
                    if (!landed) floorCycles += 2 + 6;
                    else
                    {
                        int snap = 3 + 2 + 3 + 4 + 2 + 3 + 5
                            + (lowY >= (floorProbe.LastPointY & 15) ? 3 : 2 + 2 + 5 + 4 + 2 + 5) + 6;
                        floorCycles += 2 + 3 + 6 + snap + 6 + 20 + 2 + 6;
                        lowY -= floorProbe.LastPointY & 15;
                        if (lowY < 0) { lowY += 240; pageY--; }
                        nextY = ((pageY & 255) << 8) | lowY;
                    }
                }
                int cycles = 4 + 2 + 3 + 4 + 2 + 3 + 2 + 2 + 6 + floorCycles + 3;
                if (landed)
                    cycles += 2 + 4 + 2 + (target.AnimNumber == 0x41 ? 3 : 2 + 2 + 6 + 23 + 3);
                else cycles += 3 + 2 + 6 + 23;
                bool left = (target.Direction & 1) == 0;
                int fractionX = left ? target.XFrac - target.XVelFrac : target.XFrac + target.XVelFrac;
                int nextX = (target.X + (left ? -target.XVelInt - (fractionX < 0 ? 1 : 0)
                    : target.XVelInt + (fractionX >> 8))) & 65535;
                int wallCycles = new ActorProbeTiming(player, tiles).MeasureEmptyProbe(nextX, nextY, left ? 3 : 0);
                int walk = 3 + 3 + 6 + IntegrateXValues(target, left, target.XVelInt, target.XVelFrac)
                    + 2 + 3 + 6 + wallCycles + 3 + 2 + 3 + 4 + 2 + 5 + 6;
                cycles += 2 + 4 + 2 + (left ? 3 + 2 + 6 : 2 + 2 + 6 + 3) + walk;
                cycles += 4 + (landed ? 2 + 3 + 2 + 4 : 4);
                return cycles + 4 + 2 + 3 + 6;
            }
            if (target.Behavior == 0x1D) return Behavior1D(target, player, events);
            if (target.Behavior == 0x1E) return Behavior1E(target, player);
            if (target.Behavior == 0x20) return Behavior20(target, player);
            throw new NotSupportedException("bank6 behavior " + target.Behavior.ToString("X2") + " state " + target.StateLow.ToString("X2"));
        }

        private const int SetAnimCycles = 6 + 23;                    // JSR $FA6C

        // $8982 and $890B with A=$FD. The saved meter uses zero page and the active meter uses absolute addresses.
        private static int BoltMeterDrain(byte low, byte high, bool saved)
        {
            int access = saved ? 3 : 4;
            int cycles = 2 + 2 + 3 + 2 + 2 + 3 + 2 + 2 + access + 2 + 3 + 2;
            int reduced = (byte)(low - 3);
            bool inDigit = (sbyte)(reduced - 0x70) >= 0;
            cycles += inDigit ? 3 : 2;
            if (!inDigit)
            {
                int wrapped = (byte)(reduced + 10 + (reduced >= 0x70 ? 1 : 0));
                cycles += 2 + 2;
                if (wrapped == 0x6F) cycles += 3 + 2 + 3;
                else
                {
                    cycles += 2 + 3 + access + 2;
                    cycles += high == 0x70 ? 3 + 2 + 3 : 2 + (saved ? 5 : 6) + 3 + 3;
                }
            }
            return cycles + access + 6;
        }

        private static int ThunderBoltCycles(ObjectSystem.Slot s, int slotIndex, PlayerCore player, ITileMap tiles)
        {
            int state = s.StateLow & 15;
            byte velocity = s.XVelInt, fraction = s.XVelFrac;
            int cycles = 4 + 2;
            if (state == 0)
            {
                cycles += 2 + 5 + 5 + 5 + 2 + 5 + 2 + 6 + BoltMeterDrain(player.ActiveGasEnergyLo, player.ActiveGasEnergyHi, false)
                    + 2 + 6 + BoltMeterDrain(player.GasEnergyLo, player.GasEnergyHi, true) + 7 + 2 + 5;
                velocity = fraction = 0;
                state = 1;
            }
            else cycles += 3;
            cycles += 4 + 2;
            if (s.AnimNumber == 0x14)
            {
                cycles += 2 + 4 + 2;
                if (s.AnimFrame != 4)
                {
                    bool left = (s.Direction & 1) == 0;
                    var motion = ActorMotion.From(s);
                    cycles += 2 + 3 + 2 + 4 + 2 + Branch(0x84F9, 0x8503, left) + 2 + 6
                        + ActorMotionTiming.MoveX(ref motion, velocity, fraction, left, left ? 15 : 12, 1, player, tiles, streamedCollision: true);
                    if (!left) cycles += 3;
                    cycles += 3 + 2 + Branch(0x850C, 0x84F1, motion.ProbeClass != 3);
                    if (motion.ProbeClass == 3) cycles += 2 + SetAnimCycles + 2 + 5 + 2 + 5;
                    return cycles + 6;
                }
                cycles += 3 + 2 + SetAnimCycles + 2 + 5 + 2 + 5;
                velocity = 3;
                fraction = 0x99;
            }
            else cycles += 3;
            cycles += 4 + 2;
            if ((state & 2) == 0) return cycles + 3 + TravelingBolt(s, player, tiles, velocity, fraction);
            cycles += 2 + 3 + 4 + 2 + 2;
            if (state == 3) return cycles + 2 + 3 + 2 + 5 + 6 + IntegrateAndDecayY(s, player.GravityFrac) + 6;
            return cycles + 3 + AttachedBoltCycles(s, slotIndex, player);
        }

        // $852A..$85B2. The pair test reads slots 2 and 3 by absolute address.
        private static int AttachedBoltCycles(ObjectSystem.Slot s, int slotIndex, PlayerCore player)
        {
            int xDistanceCycles = DistanceXBody(s, player, out byte dx);
            int cycles = 6 + xDistanceCycles + 2 + (dx >= 12 ? 3 : 2);
            if (dx < 12)
            {
                cycles += 6 + DistanceYBody(s, player, out byte dy) + 2 + (dy >= 14 ? 3 : 2);
                if (dy < 14)
                {
                    cycles += 3;
                    if (player.State == 0) return cycles + 3 + 7 + 6;
                    cycles += 2 + 3;
                }
            }
            cycles += 2 + (slotIndex == 2 ? 3 : 2);
            if (slotIndex != 2)
            {
                var second = player.Objects.Slots[2];
                cycles += 4 + (second.Active ? 2 : 3);
                if (second.Active)
                {
                    var third = player.Objects.Slots[3];
                    int pairX = third.X - second.X;
                    bool nearX = (byte)Math.Abs(pairX) < 0x18;
                    cycles += 4 + 2 + 4 + 3 + 4 + 4 + 4 + (pairX >= 0 ? 3 : 2 + 2 + 2 + 2) + 2 + (nearX ? 2 : 3);
                    if (nearX)
                    {
                        int pairY = (byte)second.Y - (byte)third.Y;
                        cycles += 4 + 2 + 4 + (pairY >= 0 ? 3 : 2 + 2 + 2 + 2) + 2
                            + (Math.Abs(pairY) < 8 ? 2 + 2 + 4 : 3);
                    }
                }
            }
            cycles += 4 + 2 + 2 + 2 + 4;
            if (s.T480 == 0) return cycles + 2 + 7 + 6;
            cycles += 3 + 6 + xDistanceCycles + 2 + (dx >= 16 ? 3 : 2);
            if (dx < 16)
            {
                cycles += 4 + 2 + ((byte)s.Y >= 16 ? 3 : 2);
                if ((byte)s.Y < 16)
                {
                    cycles += 4 + 2;
                    if ((byte)player.Y >= 0xEC) return cycles + 3 + 7 + 6;
                    cycles += 2;
                }
            }
            return cycles + 7 + 4 + 2 + (s.T480 == 0x79 ? 2 + 2 + SetAnimCycles : 3) + 6;
        }

        // $846D through $84F1 for a launched Thunder bolt.
        private static int TravelingBolt(ObjectSystem.Slot s, PlayerCore player, ITileMap tiles, byte velocity, byte fraction)
        {
            bool left = (s.Direction & 1) == 0;
            int cycles = 2 + 4 + 2 + Branch(0x8474, 0x849B, left);
            bool freeEdge = player.ScrollState == 4;
            cycles += 3 + 2 + Branch(left ? 0x849F : 0x847A, left ? 0x84AB : 0x8486, !freeEdge);
            if (freeEdge)
            {
                bool integrateOnly = left ? (byte)s.X < 0x10 : (byte)s.X >= 0xF0;
                cycles += 4 + 2 + Branch(left ? 0x84A6 : 0x8481, left ? 0x84AB : 0x8486, !integrateOnly);
                if (integrateOnly) return cycles + 3 + IntegrateXValues(s, left, velocity, fraction);
            }
            byte screenX = (byte)(s.X - player.ScrollX);
            bool inside = left ? screenX >= 0x10 : screenX < 0xF4;
            cycles += 4 + 2 + 3 + 2 + Branch(left ? 0x84B3 : 0x848E, left ? 0x84BF : 0x8493, inside);
            if (!inside)
            {
                if (left)
                {
                    bool keep = (byte)player.X < 0x2A;
                    cycles += 4 + 2 + Branch(0x84BA, 0x84A8, keep);
                    if (keep) return cycles + 3 + IntegrateXValues(s, true, velocity, fraction);
                }
                return cycles + 3 + ClearSlotCycles;
            }
            var motion = ActorMotion.From(s);
            cycles += 2 + 6 + ActorMotionTiming.MoveX(ref motion, velocity, fraction, left,
                left ? 0x1B : 0x18, 2, player, tiles, streamedCollision: true);
            if (!left) cycles += 3;
            bool zoneAllows = (player.PendingMissionFlag & 0x80) == 0;
            cycles += 3 + Branch(0x84C6, 0x84DF, zoneAllows);
            if (!zoneAllows)
            {
                cycles += 4 + 2 + Branch(0x84CD, 0x84D8, left) + 4 + 2;
                bool keep = left ? (byte)motion.X < 0x10 : (byte)motion.X >= 0xF0;
                cycles += Branch(left ? 0x84DD : 0x84D4, 0x84F1, keep);
                if (keep) return cycles + 6;
                if (!left) cycles += 3;
            }
            cycles += 3 + 2 + Branch(0x84E3, 0x84F1, motion.ProbeClass < 3);
            if (motion.ProbeClass < 3) return cycles + 6;
            cycles += 2 + Branch(0x84E7, 0x84F1, motion.ProbeClass == 7);
            return cycles + (motion.ProbeClass == 7 ? 0 : 2 + 5 + 7) + 6;
        }

        // $8EA3, $8F3F: the airborne $5E animation performs both probes before checking for a wall.
        private static int HeavyChargeJump(ObjectSystem.Slot s, PlayerCore player, ITileMap tiles)
        {
            int cycles = 4 + 2 + 3 + 4 + 2 + Branch(0x8EBF, 0x8F3F, true)
                + 4 + 2 + 2 + 2 + 2 + 2 + 3;
            var motion = ActorMotion.From(s);
            cycles += 2 + 2 + 6 + ActorMotionTiming.MoveY(ref motion, player.GravityFrac, 0x28, 1, player, tiles, out bool landed);
            bool left = (s.Direction & 1) == 0;
            cycles += 3 + 2 + 4 + 2 + Branch(0x8F63, 0x8F6D, left) + 2 + 6
                + ActorMotionTiming.MoveX(ref motion, s.XVelInt, s.XVelFrac, left, left ? 3 : 0, 1, player, tiles);
            if (!left) cycles += 3;
            cycles += 4 + Branch(0x8F73, 0x8F90, !landed);
            if (!landed) return cycles + 6;
            cycles += 3 + 2 + Branch(0x8F79, 0x8F90, motion.ProbeClass < 3);
            if (motion.ProbeClass >= 3) cycles += 4 + 5 + 2 + 5 + 2 + SetAnimCycles + 2 + 5;
            return cycles + 6;
        }

        private static int RailHandle(ObjectSystem.Slot s, PlayerCore player, ITileMap tiles, ActorEventTiming events)
        {
            int cycles = 4 + 2 + 2 + 4 + 3 + 4 + 3 + 5; // $906A indexed dispatch
            int state = s.StateLow & 15;
            if (state == 0) return cycles + 2 + 5 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 7 + 6;
            if (state == 1)
            {
                cycles += 6 + AnimRestartCycles + 6 + RailGrab(s, player, s.X, out bool carrying);
                return cycles + 4 + Branch(0x933A, 0x933D, carrying) + (carrying ? 7 : 0) + 6;
            }
            if (state != 2) throw new NotSupportedException("906A rail dispatch state");
            cycles += 6 + 4 + Branch(0x9408, 0x9414, s.T4A0 != 0);
            if (s.T4A0 == 0)
            {
                if (events == null) throw new NotSupportedException("940C rail sound queue owner absent");
                cycles += 2 + 6 + events.Enqueue(0x27) + 2 + 5;
            }
            bool left = s.Direction == 2;
            var motion = ActorMotion.From(s);
            cycles += 7 + 6 + 2 + 4 + 2 + Branch(0x90A7, 0x90B1, left) + 2 + 6
                + ActorMotionTiming.MoveX(ref motion, s.XVelInt, s.XVelFrac, left, left ? 0x2E : 0x2C, 1, player, tiles);
            if (!left) cycles += 3;
            cycles += 3 + Branch(0x90B8, 0x90BE, motion.ProbeClass != 0);
            if (motion.ProbeClass != 0) cycles += 4 + 2 + 5 + FacingFromDirectionCycles;
            return cycles + 6 + RailGrab(s, player, motion.X, out _) + 6;
        }

        // $9379 returns the post-handler carry flag stored in the rail object's $0490.
        private static int RailGrab(ObjectSystem.Slot s, PlayerCore player, int x, out bool carrying)
        {
            carrying = s.T490 != 0;
            int cycles = 7 + Branch(0x937C, 0x9381, s.T480 == 1);
            if (s.T480 != 1) return cycles + 3 + 6;
            const int resetTimer = 2 + 5 + 6;
            cycles += 4 + Branch(0x9384, 0x938E, carrying);
            if (!carrying)
            {
                bool differentPage = (x >> 8) != (player.X >> 8);
                cycles += 4 + 4 + Branch(0x938C, 0x93F0, differentPage);
                if (differentPage) return cycles + resetTimer;
            }
            cycles += 4 + Branch(0x9391, 0x93A3, !carrying);
            if (carrying)
            {
                cycles += 4 + Branch(0x9396, 0x93F0, player.YVelInt >= 0);
                if (player.YVelInt >= 0) return cycles + resetTimer;
                carrying = false;
                bool release = player.PressedThisFrame == 4;
                cycles += 2 + 5 + 3 + 2 + Branch(0x93A1, 0x93F6, release);
                if (release) return cycles + 2 + 5 + 2 + 5 + 2 + 3 + 6;
            }
            cycles += 3 + 2 + Branch(0x93A7, 0x93F0, player.State == 7);
            if (player.State == 7) return cycles + resetTimer;
            int deltaX = player.X - x;
            int dx = Math.Abs(deltaX) & 255;
            cycles += 6 + 4 + 2 + 4 + 3 + 4 + 4 + 4 + (deltaX >= 0 ? 3 : 2 + 2 + 2 + 2) + 6
                + 2 + Branch(0x93AE, 0x93F0, dx >= 8);
            if (dx >= 8) return cycles + resetTimer;
            int dy = (byte)(player.Y - 0x12) - (byte)s.Y;
            cycles += 4 + 3 + 2 + 2 + 4 + 6 + 4 + 2 + 4 + (dy >= 0 ? 3 : 2 + 2 + 2 + 2) + 6
                + 3 + 4 + 2 + Branch(0x93C5, 0x93F0, Math.Abs(dy) >= 5);
            if (Math.Abs(dy) < 5)
            {
                carrying = true;
                cycles += 2 + 3 + 2 + 4 + 2 + 5 + 4 + 4 + 4 + 2 + 2 + 4 + 4 + 4 + 4 + 4;
            }
            return cycles + resetTimer;
        }
        private const int FacingWriteCycles = 6 + 4 + 2 + 5 + 6;      // JSR $F24B / $F2A6
        private const int FacingFromDirectionCycles = 6 + 4 + 2 + 2 + 2 + 2 + 3 + 4 + 2 + 3 + 5 + 6; // JSR $F808

        /// <summary>The X a $F4FD/$F51B step leaves, for the reads that follow it in the same handler.</summary>
        private static ushort MovedX(ObjectSystem.Slot target, bool left)
        {
            int fraction = left ? target.XFrac - target.XVelFrac : target.XFrac + target.XVelFrac;
            int carry = left ? (fraction < 0 ? 1 : 0) : fraction >> 8;
            int x = left ? target.X - target.XVelInt - carry : target.X + target.XVelInt + carry;
            return (ushort)x;
        }

        /// <summary>Run a measurement against the slot with X already moved, then restore it.</summary>
        private static int AtX(ObjectSystem.Slot target, ushort x, Func<int> measure)
        {
            ushort saved = target.X;
            target.X = x;
            try { return measure(); }
            finally { target.X = saved; }
        }

        /// <summary>$98EE heavy ceiling charger: init, the $4B hang ($999D), the $4A drop ($995E)
        /// and the walk with its $F928 aggro test. The frame-9 throw returns at $9982.</summary>
        private static int Behavior1D(ObjectSystem.Slot target, PlayerCore player, ActorEventTiming events)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x98F3, 0x990F, !initial);
            byte t480 = target.T480, t4a0 = target.T4A0;
            if (initial) { cycles += 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 7; t480 = 0x41; t4a0 = 0x30; }
            byte anim = target.AnimNumber;
            cycles += 4 + 2 + Branch(0x9914, 0x995E, anim == 0x4A);
            if (anim == 0x4A)
            {
                cycles += 4 + 2 + Branch(0x9963, 0x995D, target.Flags == 0x50);
                if (target.Flags == 0x50) return cycles + 6;
                cycles += 2 + Branch(0x9967, 0x995D, target.Flags == 0x10);
                if (target.Flags == 0x10) return cycles + 6;
                cycles += 4 + 2 + Branch(0x996E, 0x9983, target.AnimFrame != 9);
                if (target.AnimFrame == 9)
                {
                    cycles += 4 + 2 + Branch(0x9975, 0x9983, target.AnimTimer != 8);
                    if (target.AnimTimer == 8)
                    {
                        if (events == null) throw new NotSupportedException("9979 charger throw sound");
                        cycles += 2 + 6 + events.Enqueue(0x2B) + 6 + FaceApply(target, player) + 6;
                        cycles += 6 + FindFreeSlot(player.Objects, out int free);
                        if (free < 0) return cycles + 3 + 6 + 6;
                        // $99D0 ADC $99FF,Y crosses into $9A01 for the left-facing child.
                        int facingIndex = (short)(target.X - player.X) >= 0 ? 2 : 0;
                        cycles += 2 + 3 + 4 + 5 + 2 + 2 + 4 + 2 + 4 + PageCross(0x99FF, facingIndex);
                        cycles += 3 + 4 + 4 + 3 + 5 + 4 + 5 + 4 + 5 + 4 + 5;
                        return cycles + 2 + 6 + AnimSeedSlotYCycles + 2 + 5 + 2 + 5 + 6 + 6;
                    }
                }
                cycles += 4 + 2 + Branch(0x9988, 0x9948, target.AnimFrame != 0x0A);
                if (target.AnimFrame == 0x0A)
                {
                    cycles += 4 + 2 + Branch(0x998F, 0x9948, target.AnimTimer != 8);
                    if (target.AnimTimer == 8) return cycles + 2 + SetAnimCycles + 4 + 5 + 6;
                }
                return cycles + PatrolTimer1D(t4a0);
            }
            cycles += 2 + Branch(0x9918, 0x991D, anim != 0x4B);
            if (anim == 0x4B)
            {
                cycles += 3 + 4 + Branch(0x99A0, 0x99B8, t480 != 0);
                if (t480 != 0) return cycles + 7 + 6;
                return cycles + 2 + SetAnimCycles + 4 + 5 + 2 + 5 + 2 + 5 + 6;
            }
            bool walk = player.AreaId != 3;
            cycles += 3 + 2 + Branch(0x9921, 0x9939, !walk);
            ushort x = target.X;
            if (walk)
            {
                bool right = (target.T4B0 & 1) != 0;
                cycles += 4 + 2 + Branch(0x9928, 0x9933, !right);
                cycles += 6 + IntegrateX(target, !right) + FacingWriteCycles + (right ? 3 : 0);
                x = MovedX(target, !right);
            }
            cycles += 6 + AtX(target, x, () => DistanceXBody(target, player, out _));
            int delta = player.X - x;
            byte distance = delta >= 0 ? (byte)delta : (byte)-(byte)delta;
            cycles += 2 + Branch(0x993E, 0x9948, distance >= 0x30);
            if (distance < 0x30) cycles += 6 + AtX(target, x, () => FaceApply(target, player)) + 2 + SetAnimCycles;
            return cycles + PatrolTimer1D(t4a0);
        }

        /// <summary>$9948-$995D, entered with the $04A0 the handler reached it with.</summary>
        private static int PatrolTimer1D(byte t4a0)
        {
            int cycles = 4 + Branch(0x994B, 0x995A, t4a0 != 0);
            if (t4a0 == 0) cycles += 4 + 2 + 5 + 2 + 5;
            return cycles + 7 + 6;
        }

        /// <summary>$9ABE falling spike: init with its $8D2A roll, the phase-1 patrol (turn every
        /// $31 frames via $F808), both $9B6E drip-spawn branches and their unconditional delay
        /// re-roll, the $FAAE projectile test, and the phase-2 anim swap.</summary>
        private static int Behavior1E(ObjectSystem.Slot target, PlayerCore player)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x9AC3, 0x9ADB, !initial);
            byte low = initial ? (byte)1 : target.StateLow;
            byte t480 = target.T480, t490 = target.T490;
            if (initial)
            {
                cycles += 5 + 2 + 5 + 7 + 2 + 5 + 6 + (3 + 3 + 3 + 2 + 2 + 4 + 6) + 5;
                t480 = 0x18; t490 = 0x1E;                                 // every $8D37 entry is non-zero
            }
            bool phase2 = (low & 2) != 0;
            cycles += 4 + 2 + Branch(0x9AE0, 0x9B2B, phase2);
            if (!phase2)
            {
                bool right = (target.Direction & 1) != 0;
                cycles += 4 + 2 + Branch(0x9AE7, 0x9AEF, !right);
                cycles += 6 + IntegrateX(target, !right) + (right ? 3 : 0);
                ushort x = MovedX(target, !right);
                cycles += 4 + Branch(0x9AF5, 0x9B07, t480 != 0);
                if (t480 == 0) cycles += 2 + 5 + 4 + 2 + 5 + FacingFromDirectionCycles;
                cycles += 7 + 4 + 2 + Branch(0x9B0F, 0x9B2A, target.Flags == 0x50);
                if (target.Flags == 0x50) return cycles + 6;
                cycles += 2 + Branch(0x9B13, 0x9B2A, target.Flags == 0x10);
                if (target.Flags == 0x10) return cycles + 6;
                cycles += 4 + Branch(0x9B18, 0x9B6E, t490 == 0);
                if (t490 == 0)
                {
                    cycles += 6 + FindFreeSlot(player.Objects, out int slot)
                        + Branch(0x9B71, 0x9BC2, slot < 0);
                    if (slot >= 0)
                    {
                        // $9B73-$9BBF: copy direction, add the signed X offset, subtract two
                        // from Y without propagating the borrow, then seed the drip through
                        // $FA84 and initialize its behavior/state/velocities.
                        cycles += 3 + 4 + 5 + 2 + 2 + 4 + 2 + 4 + 3 + 4 + 4 + 3 + 5 + 4 + 5
                            + 4 + 2 + 2 + 5 + 4 + 5 + 2 + 6 + AnimSeedSlotYCycles
                            + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5;
                    }
                    // $9BC2-$9BC8 always re-roll the delay, including the no-free-slot branch.
                    return cycles + 6 + (3 + 3 + 3 + 2 + 2 + 4 + 6) + 5 + 6;
                }
                bool hit = false;
                cycles += 7 + 6 + AtX(target, x, () => ActorTailTiming.ProjectileNoHit(player.Objects, target, out hit));
                cycles += Branch(0x9B20, 0x9B2A, !hit);
                if (!hit) return cycles + 6;
                return cycles + 2 + SetAnimCycles + 7 + 6;
            }
            byte t4a0 = target.T4A0;
            cycles += 4 + Branch(0x9B2E, 0x9B46, t4a0 != 0);
            if (t4a0 == 0)
            {
                cycles += 4 + 2 + Branch(0x9B35, 0x9B2A, target.AnimFrame != 4);
                if (target.AnimFrame != 4) return cycles + 6;
                cycles += 4 + 2 + Branch(0x9B3C, 0x9B2A, target.AnimTimer != 8);
                if (target.AnimTimer != 8) return cycles + 6;
                cycles += 2 + 5 + 7;
            }
            cycles += 4 + 2 + Branch(0x9B4B, 0x9B53, target.AnimNumber == 0x65);
            if (target.AnimNumber != 0x65) return cycles + 2 + SetAnimCycles + 6;
            bool same = target.AnimFrame == target.AnimTimer;
            cycles += 4 + 4 + Branch(0x9B59, 0x9B6D, !same);
            if (!same) return cycles + 6;
            return cycles + 2 + SetAnimCycles + 7 + 2 + 5 + 2 + 5 + 6;
        }

        /// <summary>$9A03 patroller: init, the state-2 hold, the state-3 slide, and the state-1
        /// walk whose timer either turns ($9A4C) or runs the $9A88 partner count.</summary>
        private static int Behavior20(ObjectSystem.Slot target, PlayerCore player)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x9A08, 0x9A22, !initial);
            int state = target.StateLow & 15;
            byte t480 = target.T480, t490 = target.T490, t4a0 = target.T4A0;
            if (initial) { cycles += 5 + 5 + 2 + 5 + 7 + 2 + 5 + 2 + 5; state = 1; t480 = 0x1E; t490 = 0; t4a0 = 0x10; }
            cycles += 4 + 2 + 2 + Branch(0x9A29, 0x9A6F, state == 2);
            if (state == 2)
            {
                byte next = (byte)(t4a0 - 1);
                cycles += 7 + 4 + Branch(0x9A75, 0x9A5F, next != 0);
                return cycles + (next != 0 ? 6 : 7 + 6);
            }
            bool right = (target.Direction & 1) != 0;
            cycles += 2 + Branch(0x9A2D, 0x9A7B, state == 3);
            if (state == 3)
                return cycles + 4 + 2 + Branch(0x9A80, 0x9A85, !right) + 3 + IntegrateX(target, !right);
            cycles += 4 + 2 + Branch(0x9A34, 0x9A3C, !right) + 6 + IntegrateX(target, !right) + (right ? 3 : 0);
            cycles += 4 + Branch(0x9A42, 0x9A5C, t480 != 0);
            if (t480 != 0) return cycles + 7 + 6;
            cycles += 7 + 4 + Branch(0x9A4A, 0x9A60, t490 != 0);
            if (t490 == 0) return cycles + 4 + 2 + 5 + 2 + 5 + 7 + 7 + 6;
            int count = 0;
            int scan = 2 + 3 + 2;
            for (int slot = 15; slot >= 5; slot--)
            {
                var other = player.Objects.Slots[slot];
                scan += 4 + Branch(0x9A91, 0x9AAA, other.Active);
                if (other.Active)
                {
                    bool partner = other.Behavior == 0x1D;
                    scan += 2 + 4 + Branch(0x9AAF, 0x9A93, !partner);
                    if (partner)
                    {
                        bool sameY = (byte)target.Y == (byte)other.Y;
                        scan += 4 + 4 + Branch(0x9AB7, 0x9A93, !sameY);
                        if (sameY) { scan += 5 + 3; count++; }
                    }
                }
                scan += 2 + 2 + Branch(0x9A96, 0x9A8E, slot != 5);
            }
            scan += 3 + 2 + Branch(0x9A9C, 0x9AA4, count == 1) + 2 + 5 + 6;
            cycles += 6 + scan + 4 + Branch(0x9A66, 0x9A6C, count == 1);
            return cycles + (count == 1 ? 3 + ClearSlotCycles : 7 + 6);
        }

        // $A09C: face the player, run the wait timer, then fire on the animation cue.
        private static int RoamerCycles(ObjectSystem.Slot target, PlayerCore player)
        {
            const int PickWait = 6 + 3 + 3 + 3 + 2 + 2 + 4 + 6; // JSR $A153
            bool initialize = (target.StateLow & 15) == 0;
            int cycles = 4 + 2 + (initialize ? 2 + 7 + PickWait + 5 : 3);
            cycles += 6 + FaceApply(target, player) + 4 + 2;
            if (target.AnimNumber != 0x7B)
            {
                cycles += 2 + 2;
                if (target.AnimNumber == 0x7C)
                {
                    cycles += 3 + 4 + 2;
                    if (target.AnimTimer != 0x10) return cycles + Branch(0xA102, 0xA0CD, true) + 6;
                    return cycles + 2 + 2 + SetAnimCycles + 6;
                }
                cycles += 2 + 4;
                // All four initial waits at $A160 are nonzero.
                bool reload = !initialize && target.T480 == 0;
                return cycles + (reload ? 2 + 2 + SetAnimCycles + PickWait + 5 : 3) + 7 + 6;
            }

            cycles += 3 + 4 + 2;
            int flags = (target.Flags & ~0x40) | (target.X < player.X ? 0x40 : 0);
            if (flags == 0x50) cycles += 3;
            else
            {
                cycles += 2 + 2;
                if (flags == 0x10) cycles += 3;
                else
                {
                    cycles += 2 + 4 + 2;
                    if (target.AnimFrame == 6)
                    {
                        cycles += 2 + 4 + 2;
                        if (target.AnimTimer != 4) return cycles + 3 + 6;
                        return cycles + 2 + 6 + HorizontalShotSpawnCycles(player.Objects) + 6;
                    }
                    cycles += 3;
                }
            }
            cycles += 4 + 2; // $A0EB
            if (target.AnimFrame != 0x0A) return cycles + 3 + 6;
            cycles += 2 + 4 + 2;
            if (target.AnimTimer != 4) return cycles + 3 + 6;
            return cycles + 2 + 2 + Branch(0xA0FB, 0xA106, true) + SetAnimCycles + 6;
        }

        // $B1D3: the door descends, releases a shot, waits, then moves toward the player.
        private static int MiniDoorCycles(ObjectSystem.Slot target)
        {
            int state = target.StateLow & 15;
            if (state == 0) throw new NotSupportedException("B1DA mini-door initialization");
            int cycles = 4 + 2 + 3 + 4 + 2 + 2;
            if (state == 2)
                return cycles + 3 + 4 + (target.T480 == 0 ? 2 : 3) + 7 + 6; // $B242
            cycles += 2 + 2;
            if (state == 3)
            {
                if (target.T490 == 0) throw new NotSupportedException("B254 mini-door aim");
                return cycles + 3 + 4 + 3 + 3 + Behavior0B(target);
            }
            cycles += 2 + 4 + 2;
            if (target.AnimNumber != 0x6E)
            {
                int nextY = (byte)(target.Y + target.YVelInt + ((target.YFrac + target.YVelFrac) >> 8));
                if (nextY >= 0xF0) nextY = (byte)(nextY + 0x10);
                cycles += 2 + 6 + IntegrateYAdd(target) + 4 + 2;
                return cycles + (nextY < 0x4C ? 3 : 2 + 2 + 3 + SetAnimCycles) + 6;
            }
            cycles += 3 + 4 + 2;
            if (target.Flags == 0x50) return cycles + 3 + 6;
            cycles += 2 + 2;
            if (target.Flags == 0x10) return cycles + 3 + 6;
            cycles += 2 + 4 + 2;
            if (target.AnimFrame != 1) return cycles + 3 + 6;
            throw new NotSupportedException("B231 mini-door shot spawn");
        }

        private static readonly byte[] ShotDirections = { 0x01, 0x02, 0x08, 0x04, 0x09, 0x05, 0x0A, 0x06 };

        /// <summary>$8BDA straight shot: the $0580 direction picks the facing ($F24B/$F2A6) and the
        /// X ($F4FD/$F51B) and Y ($F55E up/$F539 down) integrators; the last one is a JMP.</summary>
        private static int Behavior0B(ObjectSystem.Slot target)
        {
            int index = Array.IndexOf(ShotDirections, target.Direction);
            int cycles = 4;
            if (index < 0) return cycles + ShotDirections.Length * (2 + 2) + 6;
            cycles += index * (2 + 2) + 2 + Branch(0x8BDF + 4 * index, index == 0 ? 0x8BFE : 0x8C04, true);
            const int Facing = 6 + 4 + 2 + 5 + 6;
            bool horizontal = (target.Direction & 3) != 0, left = (target.Direction & 2) != 0;
            bool vertical = (target.Direction & 0x0C) != 0, down = (target.Direction & 4) != 0;
            if (horizontal) cycles += Facing + (vertical ? 6 : 3) + IntegrateX(target, left);
            if (vertical) cycles += 3 + (down ? IntegrateYAdd(target) : IntegrateYSubtract(target));
            return cycles;
        }

        /// <summary>$F539: Y += velocity, skipping the $F0..$FF rows of each 240-row page.</summary>
        private static int IntegrateYAdd(ObjectSystem.Slot target)
        {
            int carry = (target.YFrac + target.YVelFrac) >> 8;
            int low = ((byte)target.Y + (byte)target.YVelInt + carry) & 0xFF;
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + 2 + (low < 0xF0 ? 3 : 2 + 2 + 5 + 4 + 2 + 5) + 6;
        }

        /// <summary>$F919: |player Y − actor Y| low bytes.</summary>
        // $A6B4: account for the same vertical mover and one-shot throw gate as BombFrog.
        private static int BombFrogCycles(ObjectSystem.Slot target, PlayerCore player, ITileMap tiles,
            ActorEventTiming events)
        {
            var motion = ActorMotion.From(target);
            bool init = (target.StateLow & 15) == 0;
            int cycles = 4 + 2 + (init ? 2 + 5 + 2 + 5 + 7 : 3) + 4;
            if (init) { motion.YVelFrac = 0; motion.YVelInt = 4; }
            if (target.T480 == 0)
            {
                cycles += 2 + 3 + 2; // $A6CB
                cycles += (player.PressedThisFrame & 0x40) == 0 ? 3 : 2 + 2 + SetAnimCycles + 7 + 2 + 5;
                return cycles + 6 + FaceApply(target, player) + 6;
            }
            cycles += 3 + 2 + 2 + 6 + ActorMotionTiming.MoveY(ref motion, player.GravityFrac, 0x28, 1, player, tiles, out bool landed);
            if (landed)
            {
                if (events == null) throw new NotSupportedException("A6F7 frog landing sound");
                cycles += 2 + 2 + 5 + 2 + 5 + 2 + 6 + events.Enqueue(0x33) + 7 + 2 + 3;
            }
            else
            {
                cycles += Branch(0xA6E9, 0xA701, true) + 4 + 2 + 2;
                if ((motion.YVelInt & 0xFE) == 0xFE)
                {
                    cycles += 3 + 2 + SetAnimCycles + 4;
                    if (target.T490 != 0) return cycles + 2 + 6;
                    throw new NotSupportedException("A724 frog throw setup");
                }
                cycles += 2 + (motion.YVelInt < 0 ? 3 + 2 : 2 + 2 + 3);
            }
            return cycles + SetAnimCycles + 6 + FaceApply(target, player) + 6;
        }

        /// <summary>$A164: move the roller, then test contact at its new position.</summary>
        private static int FlingerApproach(ObjectSystem.Slot target, PlayerCore player)
        {
            bool initialize = (target.StateLow & 15) == 0;
            int cycles = 4 + 2 + Branch(0xA294, 0xA2AC, !initialize);
            if (initialize) cycles += 5 + 2 + 5 + 2 + 5 + 7 + 4 + 5;
            cycles += 3 + 2 + Branch(0xA2B0, 0xA2EB, player.State == 7);
            if (player.State == 7) return cycles + 6;
            if (player.State == 0x0B || target.T480 != 0) throw new NotSupportedException("A345/A301 flinger carry");
            cycles += 3 + 2 + 3 + 4 + 2 + 6 + DistanceXBody(target, player, out byte dx);
            cycles += 2 + Branch(0xA2C5, 0xA2EB, dx >= 12);
            if (dx >= 12) return cycles + 6;
            bool below = (byte)player.Y >= (byte)target.Y;
            cycles += 6 + DistanceYBody(target, player, out byte dy) + Branch(0xA2CA, 0xA2EB, !below);
            if (!below) return cycles + 6;
            cycles += 2 + Branch(0xA2CE, 0xA2EB, dy >= 20);
            if (dy >= 20) return cycles + 6;
            cycles += 2 + Branch(0xA2D2, 0xA2EB, dy < 12);
            if (dy < 12) return cycles + 6;
            throw new NotSupportedException("A2D4 flinger grab");
        }

        private static int RollerCycles(ObjectSystem.Slot target, PlayerCore player, ITileMap tiles)
        {
            bool initialize = (target.StateLow & 15) == 0;
            bool right = initialize || (target.Direction & 1) != 0;
            int cycles = 4 + 2 + (initialize ? 2 + 5 + 2 + 5 + 2 + 5 + 7 : 3);
            var motion = ActorMotion.From(target);
            cycles += 2 + 4 + 2 + (right ? 2 : 3) + 2 + 6
                + ActorMotionTiming.MoveX(ref motion, initialize ? (byte)0 : target.XVelInt,
                    initialize ? (byte)0x80 : target.XVelFrac, !right, right ? 0x5C : 0x5F, 2, player, tiles, streamedCollision: true);
            cycles += 3 + (motion.ProbeClass == 0 ? 3 : 2 + 4 + 2 + 5) + 4 + 4;
            if ((target.Y >> 8) != (player.Y >> 8)) return cycles + 3 + 6;
            int distanceYCycles = DistanceYBody(target, player, out byte dy);
            cycles += 2 + 6 + distanceYCycles + 2;
            if (dy >= 0x15) return cycles + 3 + 6;
            cycles += 2 + 6 + DistanceXBody(motion.X, player, out byte dx) + 2;
            if (dx >= 0x10) return cycles + 3 + 6;

            // $A26A can change $50 before the caller tests the four carry states.
            int state = player.State;
            cycles += 2 + 6 + 3 + 2 + (state == 0x0E ? 2 : 3);
            if (state == 0x0E) cycles += 6 + distanceYCycles + 2 + (dy < 0x10 ? 2 : 3);
            if (state == 0x0E && dy < 0x10)
            {
                cycles += 2 + 3 + 6 + (2 + 4 + 2 + 4 + 6) + 2 + 5 + 6;
                state = 1;
            }
            else cycles += 4 + (player.YVelInt < 0 ? 3 : 2 + 2 + 5) + 6;

            int comparisons = state switch { 0x0E => 1, 0 => 2, 2 => 3, _ => 4 };
            cycles += 3 + 4 * comparisons;
            if (state is not (0x0E or 0 or 2 or 3)) return cycles + 6;
            return cycles + 1 + player.RollerCarryCycles(right);
        }

        private static int DistanceYBody(ObjectSystem.Slot target, PlayerCore player, out byte distance)
        {
            int delta = (byte)player.Y - (byte)target.Y;
            distance = delta >= 0 ? (byte)delta : (byte)-delta;
            return 4 + 2 + 4 + (delta >= 0 ? 3 : 2 + 2 + 2 + 2) + 6;
        }

        /// <summary>$9F4C walker (21) / mirrored walker (22): state 0 wakes inside a 16×23 box; later
        /// states fall with $F2D7, toggle touch class $95 by the vertical distance and walk with
        /// $F200/$F254, turning on any wall class.</summary>
        private static int Behavior21(ObjectSystem.Slot target, PlayerCore player, ITileMap tiles)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x9F51, 0x9F75, !initial);
            if (initial)
            {
                cycles += 5 + 2 + 5 + 6 + DistanceXBody(target, player, out byte dx) + 2 + Branch(0x9F60, 0x9F71, dx >= 0x10);
                if (dx < 0x10)
                {
                    cycles += 6 + DistanceYBody(target, player, out byte dy) + 2 + Branch(0x9F67, 0x9F71, dy >= 0x17);
                    if (dy < 0x17) cycles += 7 + 2 + 5;
                }
                return cycles + 6 + AnimRestartCycles + 6;
            }
            cycles += 3 + 2 + Branch(0x9F79, 0x9F74, player.State == 7);
            if (player.State == 7) return cycles + 6;
            var motion = ActorMotion.From(target);
            cycles += 2 + 2 + 6 + ActorMotionTiming.MoveY(ref motion, player.GravityFrac, 6, 2, player, tiles, out _);
            int dyAfter = (byte)player.Y - (byte)motion.Y;
            byte distanceAfter = dyAfter >= 0 ? (byte)dyAfter : (byte)-dyAfter;
            cycles += 6 + 4 + 2 + 4 + (dyAfter >= 0 ? 3 : 2 + 2 + 2 + 2) + 6 + 2 + Branch(0x9F87, 0x9F90, distanceAfter >= 6);
            cycles += distanceAfter < 6 ? 2 + 5 + Branch(0x9F8E, 0x9F95, true) : 2 + 5;
            cycles += 4 + 2 + Branch(0x9F9A, 0x9FB7, target.Behavior == 0x22);
            bool odd = (target.Direction & 1) != 0;
            bool right;
            if (target.Behavior == 0x22) { cycles += 4 + 2 + Branch(0x9FBC, 0x9FA3, odd); right = odd; }
            else { cycles += 4 + 2 + Branch(0x9FA1, 0x9FBE, odd); right = !odd; }
            cycles += 2 + 2 + 6 + ActorMotionTiming.MoveX(ref motion, target.XVelInt, target.XVelFrac, !right, right ? 0 : 3, 2, player, tiles) + 3;
            bool wall = motion.ProbeClass != 0;
            if (right) cycles += Branch(0x9FAC, 0x9FB6, !wall);
            else
            {
                cycles += Branch(0x9FC7, 0x9FB6, !wall);
                if (wall) cycles += Branch(0x9FC9, 0x9FAE, true);
            }
            if (wall) cycles += 4 + 2 + 5;
            return cycles + 6;
        }

        /// <summary>$8B80 dropped item: state 0 arms a $FF timer, odd states fall with $F2D7 (points
        /// $28..$2A) until they land, even states count the timer down, blink below $3C, expire through
        /// $FA9A, and otherwise run the $8837/$8A1A pickup test.</summary>
        private static int Behavior0A(ObjectSystem.Slot target, int slotIndex, PlayerCore player, ITileMap tiles, ActorEventTiming events)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x8B85, 0x8B8F, !initial);
            if (initial) cycles += 2 + 5 + 7;
            bool resting = !initial && (target.StateLow & 2) != 0;
            cycles += 4 + 2 + Branch(0x8B94, 0x8BA5, resting);
            if (!resting)
            {
                var motion = ActorMotion.From(target);
                cycles += 2 + 2 + 6 + ActorMotionTiming.MoveY(ref motion, player.GravityFrac, 0x28, 2, player, tiles, out _) + 3;
                cycles += Branch(0x8B9F, 0x8BA4, motion.ProbeClass == 0);
                if (motion.ProbeClass != 0) cycles += 7;
                return cycles + 6;
            }
            cycles += 4 + Branch(0x8BA8, 0x8BAD, target.T480 != 0);
            if (target.T480 == 0) return cycles + 3 + ClearSlotCycles;
            int timer = target.T480 - 1;
            cycles += 7 + 4 + 2 + Branch(0x8BB5, 0x8BCD, timer >= 0x3C);
            if (timer < 0x3C)
                cycles += 2 + ((timer & 1) != 0 ? 3 + 4 + 2 + 5 : 2 + 4 + 2 + 5 + 3);
            cycles += 4 + 2 + Branch(0x8BD2, 0x8BD7, target.AnimNumber < 0x22) + 3;
            return cycles + PickupTest(target, slotIndex, player, events, target.AnimNumber < 0x22);
        }

        /// <summary>$8837 (anims $22+) / $8A1A (anims $1C+) from JSR $FB7B: a miss returns; a touch
        /// marks the placement ($FC29), clears the slot ($FA9A) and jumps through the anim table.</summary>
        private static int PickupTest(ObjectSystem.Slot target, int slotIndex, PlayerCore player, ActorEventTiming events, bool scoreTable)
        {
            int touch = TouchNoHit(player.Objects, player, target, out bool hit);
            if (!hit) return 6 + touch + 3 + 6;
            if (events == null) throw new NotSupportedException("8837 pickup queue owner absent");
            int cycles = 6 + touch + 2 + 6 + 48 + 6 + ClearSlotCycles + 29;
            byte anim = target.AnimNumber;
            if (scoreTable)
            {
                if (anim != 0x1C && anim != 0x1D) throw new NotSupportedException("8A36 pickup anim " + anim.ToString("X2"));
                // $8A3F / $8A4D: SFX $17, the rising icon, then add 1 / 5 to the bonus digits.
                cycles += 2 + 6 + events.Enqueue(0x17) + 6 + PickupIcon(target, slotIndex, player.Objects) + 2 + 3;
                if (anim == 0x1C) cycles += 3;                          // BNE $8A59
                return cycles + BonusDigitsAdd(player.ScoreDigits, anim == 0x1C ? 1 : 5);
            }
            if (anim == 0x22 || anim == 0x23)
            {
                if (anim != 0x23) throw new NotSupportedException("89D6 full repair pickup");
                int repair = player.HitLadder >= 3 ? 4 + 2 + 2 + 2 + 4 + 6
                    : player.HitLadder >= 2 ? 4 + 2 + 4 + 4 + 2 + 2 + 2 + 4 + 6
                    : 4 + 2 + 4 + 4 + 2 + 3 + 4 + 2 + (player.HitLadder == 1 ? 2 + 2 + 4 : 3) + 6;
                return cycles + 2 + 6 + events.Enqueue(0x17) + 4 + 2 + 3 + repair;
            }
            if (anim == 0x24 || anim == 0x25)
            {
                // $88D9 adds the pickup to the active meter only if $05C0 is set, then to $60/$61.
                int units = anim == 0x24 ? 10 : 1;
                cycles += 2 + 6 + events.Enqueue(0x17) + 4;
                bool active = player.ActiveGasEnergyLo != 0;
                cycles += Branch(0x88E1, 0x88E6, !active);
                if (active)
                {
                    cycles += 6 + 4 + 3 + 4 + 2 + Branch(0x8969, 0x896F, units == 1) + 2 + 3;
                    cycles += PositiveMeterAdd(player.ActiveGasEnergyHi, player.ActiveGasEnergyLo, units, true);
                }
                byte high = player.GasEnergyHi, low = player.GasEnergyLo;
                cycles += 3 + Branch(0x88E8, 0x88F0, low != 0);
                if (low == 0) { cycles += 2 + 3 + 3; high = low = 0x70; }
                cycles += 4 + 2 + Branch(0x88F5, 0x88FB, units == 1) + 2 + 4;
                return cycles + PositiveMeterAdd(high, low, units, false);
            }
            if (anim >= 0x26 && anim <= 0x28)
            {
                // $8865/$8889/$88AD: SFX $18, icon/bracket into $05BA/$05BC, $54, +10 saved meter
                // ($88FF), then $05C0 gates the $53 promotion and the $88CE copy ($88AD falls into it).
                cycles += 2 + 6 + events.Enqueue(0x18) + 2 + 4 + 2 + 4 + 2 + 3 + 2 + 6
                    + SavedMeterAddTen(player.GasEnergyHi, player.GasEnergyLo) + 4;
                if (player.ActiveGasEnergyLo == 0) return cycles + 3 + 6;
                return cycles + 2 + 2 + 3 + (anim == 0x28 ? 0 : 3) + 3 + 4 + 3 + 4 + 6;
            }
            throw new NotSupportedException("8853 pickup anim " + anim.ToString("X2"));
        }

        // $890B (zero page) and $8982 (absolute): add the units, carry at $7A, cap at $79/$79.
        private static int PositiveMeterAdd(byte high, byte low, int units, bool active)
        {
            int access = active ? 4 : 3;
            bool carryDigit = low + units >= 0x7A;
            int cycles = 2 + 2 + 2 + 2 + 2 + access + 2 + (carryDigit ? 2 : 3);
            if (carryDigit)
            {
                cycles += 2 + access + 2;
                cycles += high == 0x79 ? 3 + 2 + 3 : 2 + (active ? 6 : 5);
            }
            return cycles + access + 6;
        }

        /// <summary>$88FF with A=$0A: $61=0 starts the meter at $70/$70; ten units keep the low digit
        /// and raise $60, capped at $79/$79.</summary>
        private static int SavedMeterAddTen(byte high, byte low)
        {
            int cycles = 3 + (low != 0 ? 3 : 2 + 2 + 3 + 3);
            if (low == 0) high = low = 0x70;
            return cycles + 2 + PositiveMeterAdd(high, low, 10, false);
        }

        /// <summary>$8A59: unless every digit is 9, add <paramref name="units"/> to $05CC and carry
        /// single units up through $05CA…$05C4 (a carry out of $05C4 is dropped).</summary>
        private static int BonusDigitsAdd(byte[] digits, int units)
        {
            int cycles = 0;
            for (int index = 0; index < 5; index++)
            {
                cycles += 4 + 2;
                if (digits[index] != 0x79) { cycles += 3; break; }
                cycles += 2;
                if (index == 4) return cycles + 6;
            }
            int value = (digits[4] & 15) + units;
            cycles += 4 + 2 + 2 + 3 + 2;
            if (value < 10) return cycles + 2 + 2 + 2 + 4 + 6;
            cycles += 3 + 2 + 2 + 2 + 2 + 4;
            for (int index = 3; index >= 0; index--)
            {
                cycles += 4 + 2 + 2 + 2 + 2;
                if ((digits[index] & 15) + 1 < 10) return cycles + 2 + 2 + 2 + 4 + 6;
                if (index == 0) return cycles + 3 + 6;
                cycles += 3 + 2 + 4;
            }
            return cycles;
        }

        /// <summary>$8B34 rising pickup icon. The pickup's own slot was just cleared by $FA9A, so the
        /// $FA4C scan may reuse it.</summary>
        private static int PickupIcon(ObjectSystem.Slot target, int ownSlot, ObjectSystem objects)
        {
            int cycles = 6 + FindFreeSlot(objects, out int slot, ownSlot) + Branch(0x8B37, 0x8B7C, slot < 0);
            if (slot < 0) return cycles + 6;
            return cycles + 3 + 4 * (4 + 5) + 4 + 2 + 2 + 2 + 4 + 3 + 6 + AnimSeedSlotYCycles
                + 2 + 5 + 2 + 5 + 2 + 5 + 5 + 5 + 2 + 5 + 6;
        }



        private const int ClearSlotCycles = 2 + 5 + 5 + 5 + 5 + 2 + 5 + 6;   // $FA9A

        /// <summary>$F928: |player X − actor X| low byte, carry set when the player is right of it.</summary>
        private static int DistanceXBody(ObjectSystem.Slot target, PlayerCore player, out byte distance)
            => DistanceXBody(target.X, player, out distance);

        private static int DistanceXBody(int actorX, PlayerCore player, out byte distance)
        {
            int delta = player.X - actorX;
            distance = delta >= 0 ? (byte)delta : (byte)-(byte)delta;
            return 4 + 2 + 4 + 3 + 4 + 4 + 4 + (delta >= 0 ? 3 : 2 + 2 + 2 + 2) + 6;
        }

        private const int AnimRestartCycles = 2 + 5 + 5 + 6;          // $F869
        internal const int AnimSeedSlotYCycles = 5 + 2 + 5 + 5 + 2 + 5 + 2 + 5 + 6; // $FA84

        /// <summary>$FA4C: first free slot from 15 down to 5; −1 when every slot is live.</summary>
        internal static int FindFreeSlot(ObjectSystem objects, out int slot, int alsoFree = -1)
        {
            int cycles = 2;
            for (slot = 15; slot >= 5; slot--)
            {
                cycles += 4;
                if (!objects.Slots[slot].Active || slot == alsoFree) return cycles + 3 + 2 + 6;
                cycles += 2 + 2 + 2 + (slot > 5 ? 3 : 2);
            }
            slot = -1;
            return cycles + 2 + 6;
        }

        // $B2FC dispatches through the two five-byte tables in page $B3.
        private static int HoverBomber(ObjectSystem.Slot bomber, PlayerCore player, ITileMap tiles)
        {
            const int dispatch = 4+2+2+4+3+4+3+5;
            switch (bomber.StateLow & 15)
            {
                case 0:
                    return dispatch + 2+5+7+2+5+2+5+6;
                case 1:
                    int cycles = dispatch + 4+2;
                    if (bomber.Health<6) return cycles + 2+7+4+5+2+5+2+SetAnimCycles+6;
                    cycles+=3+4+2;
                    if (bomber.T490==2)
                        return cycles+3+7+4+2+(bomber.T480==0x3B ? 2+2+5 : 3)+6;
                    cycles+=2+4;
                    if (bomber.T480!=0) return cycles+3+6+FaceApply(bomber,player)+7+6;
                    // $B353 faces the player before the shot and $B361 does so again.
                    return cycles+2+6+FaceApply(bomber,player)+6+TowerChild(player.Objects,4)
                        +7+2+5+6+FaceApply(bomber,player)+7+6;
                case 2:
                    if (bomber.AnimFrame!=0x10) return dispatch+4+2+3+6;
                    if (bomber.AnimTimer!=2) return dispatch+4+2+2+4+2+3+6;
                    return dispatch+4+2+2+4+2+2+2+SetAnimCycles+4+5+7+6+FaceApply(bomber,player)+6;
                case 3:
                    var motion = ActorMotion.From(bomber);
                    int walk = TowerGroundMotion(ref motion,bomber,player,tiles,out bool landed);
                    walk += landed ? 2+3+2+(motion.ProbeClass<3 ? 3 : 2+4+2+5) : 3;
                    return dispatch+walk+4+2+(bomber.Health>0 ? 3 : 2+2+SetAnimCycles+3*(2+5)+7)+6;
                default:
                    throw new NotSupportedException("$B3E6 bomber aimed hop");
            }
        }

        private static int TowerChild(ObjectSystem objects, int fieldStores)
        {
            int cycles = 6 + FindFreeSlot(objects, out int slot);
            if (slot<0) return cycles+3+6;
            // $B434-$B462 copies the facing and both coordinates, then $FA84 seeds the slot.
            return cycles+2 + 3+4+5+2+2+4+2+4+3+4+4+3+5+4+5+4+2+2+5+4+5
                +2+6+AnimSeedSlotYCycles + fieldStores*(2+5)+6;
        }

        private static int Licker(ObjectSystem.Slot actor, PlayerCore player, ITileMap tiles)
        {
            bool initialize=(actor.StateLow&15)==0;
            int cycles=4+2+(initialize ? 2+5+2+5+7 : 3)+4+2;
            if (actor.AnimNumber==0x71)
            {
                cycles+=3+4+2;
                if ((actor.StateLow&2)!=0) return cycles+3+2+5+2+SetAnimCycles+6;
                cycles+=2+4+2;
                if (actor.AnimFrame!=2) return cycles+3+6;
                cycles+=2+4+2;
                if (actor.AnimTimer!=4) return cycles+3+6;
                return cycles+2+6+FaceApply(actor,player)+6+TowerChild(player.Objects,3)+7+6;
            }
            cycles+=2+2;
            if (actor.AnimNumber!=0x74)
            {
                cycles+=2+6+DistanceXBody(actor,player,out byte dx)+2;
                return cycles+(dx>=0x48 ? 3 : 2+2+SetAnimCycles)+6;
            }
            var motion=ActorMotion.From(actor);
            cycles+=3+TowerGroundMotion(ref motion,actor,player,tiles,out bool landed,initialize);
            if (!landed) return cycles+4+6; // $B4F6 BCC $B520 crosses the page
            cycles+=2+3+2;
            if (motion.ProbeClass<3) return cycles+4+2+5+6;
            cycles+=2+7+4+2;
            return cycles+(actor.T490==3 ? 3+4+2+5+2+5 : 2+2+5+2+5)+6;
        }

        // $B398 and $B4D7 save the floor result across their horizontal wall probe.
        private static int TowerGroundMotion(ref ActorMotion motion, ObjectSystem.Slot actor, PlayerCore player, ITileMap tiles,
            out bool landed, bool initialize = false)
        {
            bool left = (actor.Direction&1)==0;
            int cycles=2+2+6+ActorMotionTiming.MoveY(ref motion,player.GravityFrac,6,2,player,tiles,out landed);
            return cycles+3+2+4+2+(left ? 3 : 2+3)+2+6
                +ActorMotionTiming.MoveX(ref motion,initialize ? (byte)1 : actor.XVelInt,initialize ? (byte)0 : actor.XVelFrac,
                    left,left ? 3 : 0,2,player,tiles)+4;
        }

        private static int Lobber(ObjectSystem.Slot actor, PlayerCore player, ITileMap tiles, ActorEventTiming events)
        {
            int state = actor.StateLow&15;
            bool initialize = state==0, left = (actor.Direction&1)==0;
            int cycles = 4+2+(initialize ? 2+5+5+2+5+7 : 3)+4+2;
            int hops = initialize ? 0 : actor.T480;
            byte velocity = initialize ? (byte)1 : actor.XVelInt;
            byte fraction = initialize ? (byte)0 : actor.XVelFrac;
            var motion = ActorMotion.From(actor);
            if (hops==3)
            {
                cycles += 3+4+2;
                if ((state&2)==0)
                {
                    cycles+=2+7+4*(2+5);
                    motion.YVelFrac=0x44; motion.YVelInt=3; velocity=0; fraction=0x80;
                }
                else cycles+=3;
                return cycles+4+2+(left ? 3 : 2+3)+6+ActorMotionTiming.IntegrateX(ref motion,velocity,fraction,left)
                    +3+ActorMotionTiming.IntegrateAndDecay(ref motion,player.GravityFrac);
            }
            cycles+=2+2+2+6+ActorMotionTiming.MoveY(ref motion,player.GravityFrac,6,2,player,tiles,out bool landed);
            if (landed)
            {
                if (events==null) throw new NotSupportedException("$B5A7 lobber sound queue");
                cycles+=2+4+2+4+5+4+5+2+6+events.Enqueue(0x34)+7;
            }
            else cycles+=3;
            return cycles+4+2+(left ? 3 : 2)+3+ActorMotionTiming.IntegrateX(ref motion,velocity,fraction,left);
        }

        /// <summary>$9DBD turret: state 0 waits for |dx| &lt; $40, odd states face the player and hold
        /// until anim frame $0D, even states rearm on $0400 visibility and fire at frame $16/timer 4.</summary>
        private static int Behavior2A(ObjectSystem.Slot target, PlayerCore player, ActorEventTiming events)
        {
            int cycles = 4 + 2;
            bool initial = (target.StateLow & 15) == 0;
            cycles += Branch(0x9DC2, 0x9DDC, !initial);
            if (initial)
            {
                cycles += 6 + DistanceXBody(target, player, out byte distance) + 2;
                cycles += Branch(0x9DC9, 0x9DD8, distance >= 0x40);
                if (distance < 0x40) cycles += 7 + 2 + 5 + 2 + 5;
                return cycles + 6 + AnimRestartCycles + 6;
            }
            cycles += 6 + FaceApply(target, player) + 4 + 2;
            bool armed = (target.StateLow & 2) != 0;
            cycles += Branch(0x9DE4, 0x9E01, armed);
            if (!armed)
            {
                cycles += 2 + 5 + 2 + 5 + 4 + 2;
                cycles += Branch(0x9DF5, 0x9E00, target.AnimFrame != 0x0D);
                if (target.AnimFrame == 0x0D) cycles += 7 + 4 + 5;
                return cycles + 6;
            }
            cycles += 4 + 5 + 4 + 2;
            byte flags = target.Flags;
            cycles += Branch(0x9E0C, 0x9E00, flags == 0x50);
            if (flags == 0x50) return cycles + 6;
            cycles += 2 + Branch(0x9E10, 0x9E00, flags == 0x10);
            if (flags == 0x10) return cycles + 6;
            cycles += 4 + 2 + Branch(0x9E17, 0x9E1E, target.AnimFrame == 0x16);
            if (target.AnimFrame == 0x16)
            {
                cycles += 4 + 2 + Branch(0x9E23, 0x9E00, target.AnimTimer != 4);
                if (target.AnimTimer != 4) return cycles + 6;
                if (events == null) throw new NotSupportedException("9E27 turret shot queue owner absent");
                cycles += 2 + 6 + events.Enqueue(0x29) + 6;
                return cycles + HorizontalShotSpawnCycles(player.Objects) + 6;
            }
            cycles += 2 + Branch(0x9E1B, 0x9E2E, target.AnimFrame >= 0x17);
            if (target.AnimFrame < 0x17) return cycles + 6;
            return cycles + 2 + 5 + 2 + 5 + 7 + 6;
        }

        // $9E3C and $A10A use the same instruction sequence for the horizontal shot.
        private static int HorizontalShotSpawnCycles(ObjectSystem objects)
        {
            int cycles = 6 + FindFreeSlot(objects, out int slot);
            if (slot < 0) return cycles + 3 + 6;
            return cycles + 2 + 3 + 4 + 5 + 2 + 2 + 4 + 2 + 4 + 3 + 4 + 4 + 3 + 5 + 4 + 5
                + 4 + 2 + 2 + 5 + 4 + 5 + 2 + 6 + AnimSeedSlotYCycles + 2 + 5 + 2 + 5
                + 6 + (2 + 5 + 2 + 5 + 6) + 6;
        }

        private static int Branch(int instruction, int target, bool taken)
            => taken ? 3 + (((instruction + 2) & 0xFF00) == (target & 0xFF00) ? 0 : 1) : 2;

        public static int TouchNoHit(ObjectSystem objects, PlayerCore player, ObjectSystem.Slot target, out bool hit)
        {
            hit = false;
            int cycles = 3 + 2;
            if (player.State == 7) return cycles + 3 + 2 + 6;
            cycles += 2 + 2;
            if (player.State == 0x0F) return cycles + 3 + 2 + 6;
            cycles += 2 + 4;
            if ((player.Flags & 0x80) == 0) return cycles + 3 + 2 + 6;
            cycles += 2 + 4;
            if (!target.Active) return cycles + 3 + 2 + 6;
            cycles += 2 + 4;
            if ((target.Flags & 0x80) == 0) return cycles + 3 + 2 + 6;
            cycles += 2 + 4 + 2;
            if (target.Behavior == 7) return cycles + 3 + 2 + 6;
            cycles += 2 + 2 + 4;
            if (target.BehaviorParam == 0) return cycles + 3 + 2 + 6;
            int hitClass = target.BehaviorParam & 31;
            cycles += 2 + 2 + 2 + 4 + PageCross(0xFBE9, hitClass) + 3;
            int height = EnemyBehaviors.TouchYHalf[hitClass];
            byte animation = objects.Slots[0].AnimNumber;
            cycles += 4 + 2;
            if (animation == 6) { cycles += 3 + 3 + 2 + 2 + 3; height = (byte)(height - 8); }
            else
            {
                cycles += 2 + 2;
                if (animation == 7) { cycles += 3 + 3 + 2 + 2 + 3; height = (byte)(height - 8); }
                else cycles += 2 + 3;
            }
            int deltaX = player.X - target.X;
            int magnitudeX = deltaX >= 0 ? (byte)deltaX : (byte)-deltaX;
            cycles += 4 + 2 + 4 + 3 + 4 + 4 + 4 + (deltaX >= 0 ? 3 : 2 + 2 + 2) + 4;
            if (magnitudeX >= EnemyBehaviors.TouchXHalf[hitClass]) return cycles + 3 + 6;
            int deltaY = (byte)player.Y - (byte)target.Y;
            int magnitudeY = deltaY >= 0 ? deltaY : -deltaY;
            hit = magnitudeY < height;
            return cycles + 2 + 4 + 2 + 4 + (deltaY >= 0 ? 3 : 2 + 2 + 2) + 3 + (hit ? 3 : 2) + 6;
        }

        private static int PageCross(int address, int index) => ((address & 255) + index) > 255 ? 1 : 0;

        private static int DistanceX(ObjectSystem.Slot target, PlayerCore player)
            => 4 + 2 + 4 + 3 + 4 + 4 + 4 + (player.X >= target.X ? 3 : 2 + 2 + 2 + 2) + 6;

        private static int FaceApply(ObjectSystem.Slot target, PlayerCore player)
        {
            int direction = 2 + 5 + 4 + 2 + 4 + 4 + 4 + (target.X < player.X ? 3 : 2 + 2 + 5) + 6;
            int flags = 4 + 2 + 2 + 2 + 2 + 3 + 4 + 2 + 3 + 5 + 6;
            return 6 + direction + 6 + flags + 6;
        }

        private static int ZipperCycles(ObjectSystem.Slot target)
        {
            bool initialize = (target.StateLow & 15) == 0;
            int cycles = 4 + 2 + (initialize ? 2 + 5 + 2 + 5 + 7 + 2 + 5 + 2 + 5 : 3);
            int wait = initialize ? 0x3C : target.T490;
            int dash = initialize ? 0x28 : target.T480;
            cycles += 4 + 2; // $A026 selects the dash animations
            if (target.AnimNumber == 0x82) cycles += 3;
            else
            {
                cycles += 2 + 2;
                if (target.AnimNumber != 0x83)
                    return cycles + 2 + 4 + (wait != 0 ? 3 + 7 : 2 + 2 + 6 + 23 + 2 + 5) + 6;
                cycles += 3;
            }
            cycles += 4 + 2; // $A045 tests the pause phase
            if ((target.StateLow & 2) != 0)
                return cycles + 3 + 4 + (wait != 0 ? 3 + 7 : 2 + 2 + 5 + 2 + 6 + 23 + 7) + 6;
            bool left = (target.Direction & 1) == 0;
            cycles += 2 + 4 + 2 + (left ? 3 + 6 : 2 + 6 + 3)
                + IntegrateXValues(target, left, initialize ? (byte)2 : target.XVelInt,
                    initialize ? (byte)0 : target.XVelFrac) + 4;
            if (dash == 0) return cycles + 2 + 4 + 2 + 5 + 2 + 5 + FacingFromDirectionCycles + 7 + 6;
            return cycles + 3 + 7 + 4 + 2 + (dash == 0x11 ? 2 + 2 + 6 + 23 : 3) + 6;
        }

        private static int IntegrateX(ObjectSystem.Slot target, bool left)
        {
            return IntegrateXValues(target, left, target.XVelInt, target.XVelFrac);
        }

        private static int IntegrateXValues(ObjectSystem.Slot target, bool left, byte velocity, byte velocityFraction)
        {
            int fraction = left ? target.XFrac - velocityFraction : target.XFrac + velocityFraction;
            int low = left ? (byte)target.X - velocity - (fraction < 0 ? 1 : 0)
                : (byte)target.X + velocity + (fraction >> 8);
            bool pageChange = left ? low < 0 : low > 255;
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + (pageChange ? 2 + 4 + 2 + 5 : 3) + 6;
        }

        private static int IntegrateYSubtract(ObjectSystem.Slot target)
        {
            int fraction = target.YFrac - target.YVelFrac;
            int low = (byte)target.Y - (byte)target.YVelInt - (fraction < 0 ? 1 : 0);
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + (low < 0 ? 2 + 2 + 5 + 4 + 2 + 5 : 3) + 6;
        }

        private static int IntegrateAndDecayY(ObjectSystem.Slot target, byte gravity)
        {
            int cycles = 4 + (target.YVelInt >= 0 ? 3 : 2) + 6;
            if (target.YVelInt >= 0) cycles += IntegrateYSubtract(target);
            else cycles += IntegrateFallingY(target);
            return cycles + 3 + DecayY(target, gravity);
        }

        private static int IntegrateFallingY(ObjectSystem.Slot target)
        {
            int fraction = target.YFrac - target.YVelFrac;
            int low = (byte)target.Y - (byte)target.YVelInt - (fraction < 0 ? 1 : 0);
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + 2
                + ((byte)low < 0xF0 ? 3 : 2 + 2 + 5 + 4 + 2 + 5) + 6;
        }

        private static int DecayY(ObjectSystem.Slot target, byte gravity)
        {
            int velocity = unchecked((byte)target.YVelInt) - (target.YVelFrac < gravity ? 1 : 0);
            byte nextVelocity = (byte)velocity;
            int cycles = 4 + 2 + 3 + 5 + 4 + 2 + 5;
            if (nextVelocity < 0x80) cycles += 3;
            else cycles += 2 + 2 + (nextVelocity >= 0xF9 ? 3 : 2 + 2 + 5 + 2 + 5);
            return cycles + 6;
        }
    }
}
