using System;

namespace Darkwing.Core
{
    public static class ActorTailTiming
    {
        public static int MeasureBank1Script(ObjectSystem objects, out string unsupported)
            => MeasureBank1Script(objects, out unsupported, null, null, null, 0);

        /// <summary>The bank-1 $8800 pass. The fire spitter ($7F) and its shot ($7E) need the player,
        /// the probe backend, the sound ring and $95 (the engine has not ticked it yet this frame).</summary>
        public static int MeasureBank1Script(ObjectSystem objects, out string unsupported, PlayerCore player, ITileMap tiles,
            ActorEventTiming events, byte parity)
        {
            unsupported = null;
            if (objects == null) { unsupported = "objects"; return -1; }
            int cycles = Bank1HeaderCycles;
            for (int slotIndex = 1; slotIndex < ObjectSystem.SlotCount; slotIndex++)
            {
                int slot = MeasureBank1Slot(objects, slotIndex, player, tiles, events, parity, out unsupported);
                if (slot < 0) return -1;
                cycles += slot;
            }
            return cycles;
        }

        /// <summary>$8800 LDA #$40 / STA $99 / LDX #1 / STX $4D.</summary>
        public const int Bank1HeaderCycles = 2 + 3 + 2 + 3;

        /// <summary>One $8808…$8832 slot of the bank-1 pass, from the slot as the loop reaches it
        /// (an earlier slot may have spawned into it this pass).</summary>
        public static int MeasureBank1Slot(ObjectSystem objects, int slotIndex, PlayerCore player, ITileMap tiles,
            ActorEventTiming events, byte parity, out string unsupported)
        {
            unsupported = null;
            var slot = objects.Slots[slotIndex];
            int cycles = 4;
            if (!slot.Active) cycles += 3;
            else
            {
                cycles += 2 + 4 + 2;
                if (slot.Behavior < 0x47) cycles += 3;
                else if (slot.Behavior is 0x4F or 0x56 or 0x57 or 0x59 or 0x5E or 0x5F or 0x60 or 0x61 or 0x62 or 0x65 or 0x67 or 0x7E or 0x7F)
                {
                    cycles += 2 + 4 + PageCross(0x8836, slot.Behavior) + 3 + 4 + PageCross(0x88B6, slot.Behavior) + 3 + 2 + 3 + 2 + 3 + 5;
                    if (player == null || tiles == null || events == null) { unsupported = "bank1 actor owners absent"; return -1; }
                    try
                    {
                        cycles += slot.Behavior switch
                        {
                            0x4F => DefeatedBoss(slot,player,events),
                            0x62 => SteelbeakCycles(objects,slotIndex,player,tiles,events),
                            0x61 => SteelbeakBarrier(objects,slot,player,events),
                            0x5F or 0x60 => SteelbeakMinion(objects,slot,player,tiles),
                            0x57 => LiquidatorCycles(objects, slotIndex, events),
                            0x59 => ArcingGeyserCycles(objects, slot, player, events),
                            0x5E => BonusControllerCycles(objects, slot, player, tiles),
                            0x7E => FireShot(slot, player, tiles),
                            0x7F => FireSpitter(objects, slot, player, tiles, events, parity),
                            _ => MovingPlatformCycles(slot, player, tiles)
                        };
                    }
                    catch (NotSupportedException exception) { unsupported = exception.Message; return -1; }
                }
                else
                {
                    if (slot.Behavior < 0x70 || slot.Behavior > 0x7D)
                    {
                        unsupported = "bank1 behavior/state " + slot.Behavior.ToString("X2") + "/" + slot.StateLow.ToString("X2");
                        return -1;
                    }
                    cycles += 2 + 4 + PageCross(0x8836, slot.Behavior) + 3
                        + 4 + PageCross(0x88B6, slot.Behavior) + 3 + 2 + 3 + 2 + 3 + 5;
                    cycles += 4 + 2; // $96C9 door state
                    if ((slot.StateLow & 15) == 0)
                    {
                        cycles += 2 + 6 + ProjectileNoHit(objects, slot, out bool opened);
                        if (!opened) cycles += 3 + 6;
                        else
                        {
                            if (events == null) { unsupported = "96DF door sound owner absent"; return -1; }
                            cycles += 2 + 2 + 5 + 7 + 2 + 6 + events.Enqueue(0x1C) + 6;
                        }
                    }
                    else
                    {
                        if (player == null) { unsupported = "96E3 door player absent"; return -1; }
                        cycles += 3 + 6 + ActorBank6Timing.TouchNoHit(objects, player, slot, out bool entered);
                        if (!entered) cycles += 3 + 6;
                        else
                        {
                            if (events == null) { unsupported = "96EA door sound owner absent"; return -1; }
                            // $96ED..$9709 sets the three section bytes, marks the placement and clears the slot.
                            cycles += 2 + 2 + 6 + events.Enqueue(0x23) + 2 + 3 + 4 + 2 + 2
                                + 4 + 3 + 4 + 3 + 4 + 3 + 6 + 48 + 3 + ClearSlot;
                        }
                    }
                }
            }
            return cycles + 5 + 3 + 2 + (slotIndex == 15 ? 2 + 3 + 6 : 3 + 3);
        }

        private const int AnimSet = 6 + 5 + 2 + 5 + 5 + 6;           // JSR $FA6C
        private const int ClearSlot = 2 + 5 + 5 + 5 + 5 + 2 + 5 + 6;  // $FA9A

        // Bank 1 $9350. The two counters can expire independently. On a decimal
        // borrow $93BB returns before the ordinary counter decrement at $93C9.
        private static int BonusControllerCycles(ObjectSystem objects, ObjectSystem.Slot slot, PlayerCore player, ITileMap tiles)
        {
            int state = slot.StateLow & 15;
            int itemTimer = slot.T490, clockTimer = slot.T480;
            int cycles = 4 + 2;
            if (state == 0)
            {
                const int ClearEdges = 2 + 16 * 4 + 6; // $B454 and $B487
                cycles += 2 + 5 + 3 + 2 + (player.WorldId == 2 ? 2 + 6 + ClearEdges + 3 : 3 + 6 + ClearEdges);
                cycles += 2 + 5 + 5 + 7;
                itemTimer = clockTimer = 60;
            }
            else cycles += 3;

            cycles += 4; // $9374
            if (itemTimer != 0) cycles += 3;
            else
            {
                cycles += 2 + 2 + 5 + 3 + 2;
                cycles += player.PendingMissionFlag == 0xFF
                    ? 2 + 6 + FallingBonusSpawnCycles(objects) + 3
                    : 3 + 6 + BasketBonusSpawnCycles(objects, player, tiles);
            }
            cycles += 7 + 4; // $938D DEC item timer / LDA clock timer
            if (clockTimer != 0) return cycles + 3 + 7 + 6;
            cycles += 2 + 2 + 5 + 4 + 2;
            if ((state & 2) != 0)
                return cycles + 3 + 6 + 4 + 2 + (player.BonusHudParts[12] == 0x71 ? 2 + 7 : 3) + 7 + 6;
            cycles += 2 + 4;
            if (slot.T4A0 != 0) return cycles + 3 + 3 + 3 + 2 + 3 + 6; // $93CD requests return
            return cycles + 2 + 2 + 4 + 6 + 4 + 2 + (player.BonusHudParts[10] == 0x71 ? 2 + 7 : 3) + 7 + 6;
        }

        private static int FallingBonusSpawnCycles(ObjectSystem objects)
        {
            int cycles = 6 + ActorBank6Timing.FindFreeSlot(objects, out int item);
            if (item < 0) return cycles + 4 + 6; // $93D9 → $941F crosses a page
            return cycles + 2 + 3 + 2 + 5 + 4 + 5 + 4 + 5 + 2 + 5 + 5 + 5
                + 2 + 6 + ActorBank6Timing.AnimSeedSlotYCycles + 3 * (2 + 5)
                + 3 + 2 + 3 + 3 + 2 + 2 + 4 + 3 + 5 + 6;
        }

        private static int BasketBonusSpawnCycles(ObjectSystem objects, PlayerCore player, ITileMap tiles)
        {
            var basket = objects.Slots[15];
            int cycles = 4 + 2; // $9440
            if (basket.T4A0 == 5) return cycles + 3 + 6;
            if (!(tiles is LevelTileMap map) || map.ArenaData == null)
                throw new NotSupportedException("9440 bonus spawn position table");
            var data = map.ArenaData;
            int roll = ((EnemyBehaviors.RngE4 + EnemyBehaviors.RngE5 + (basket.T4A0 > 5 ? 1 : 0)) ^ player.X) & 7;
            cycles += 2 + 3 + 3 + 4 + 3 + 3 + 2 + 2 + 4 + 4;
            if (data[0x146E + roll] != basket.T490) cycles += 3;
            else
            {
                roll++;
                cycles += 2 + 2 + 2 + (roll < 6 ? 3 : 2 + 2);
                if (roll >= 6) roll = 0;
            }
            cycles += 4 + 4 + 6 + 6; // $9464 through RTS, plus the $9476 subroutine below
            cycles += 3 + 6 + ActorBank6Timing.FindFreeSlot(objects, out int item);
            if (item < 0) return cycles + 3 + 3 + 6;
            cycles += 2 + 3 + 4 + 4 + 5 + 4 + 5 + 3 + 4 + 5 + 4 + 5;
            cycles += 3 + 2 + 2 + 2 + AnimSet + 3 + 3 * (2 + 5) + 6 + 2 + 5 + 2 + 5 + 4 + 2;
            bool rightEdge = data[0x14D6 + data[0x146E + roll]] == 0xE8;
            return cycles + (rightEdge ? 3 + 2 : 2 + 2 + 3) + 5 + 3 + 6;
        }

        private static int ArcingGeyserCycles(ObjectSystem objects, ObjectSystem.Slot slot, PlayerCore player, ActorEventTiming events)
        {
            int state = slot.StateLow & 15;
            var motion = ActorMotion.From(slot);
            byte peak = slot.T4A0;
            bool splashed = slot.T480 != 0;
            int cycles = 4 + 2;
            if (state == 0)
            {
                // $A061 initializes the shot, then falls through to the first rising step.
                // $A0ED inherits carry from the bank-1 dispatch. Sample the roll without advancing RNG.
                cycles += 2 + 5 + 5 + 5 + 2 + 5 + 2 + 5 + 7 + 2 + 5
                    + 6 + 3 + 3 + 3 + 2 + 2 + 4 + 6 + 5 + 2 + 5;
                motion.YVelFrac = 0;
                motion.YVelInt = 1;
                peak = BossBehaviors.GeyserPeakAt(EnemyBehaviors.RngE5 + EnemyBehaviors.RngE4 + 1);
                splashed = false;
            }
            else cycles += 3;
            cycles += 4 + 2;
            if ((state & 2) != 0)
            {
                bool left = (slot.Direction & 1) == 0;
                return cycles + 3 + 2 + 5 + 5 + 4 + 2 + (left ? 3 : 2) + 6
                    + ActorMotionTiming.IntegrateX(ref motion, slot.XVelInt, slot.XVelFrac, left)
                    + (left ? 0 : 3) + 3 + YAdd(motion);
            }
            cycles += 2 + 2 + 5 + 5 + 6 + FaceTowardPlayer(slot, player, out _) + 6 + YSubtract(motion) + 4;
            int low = (byte)motion.Y - (byte)motion.YVelInt - (motion.YFrac < motion.YVelFrac ? 1 : 0);
            byte y = (byte)(low < 0 ? low - 0x10 : low);
            if (splashed) cycles += 3;
            else if (y >= 0xB0) cycles += 2 + 4 + 2 + 3;
            else
            {
                // $A102 tries to create a splash. Sound and the latch update also run with no free slot.
                cycles += 2 + 4 + 2 + 2 + 6 + 6 + ActorBank6Timing.FindFreeSlot(objects, out int splash);
                cycles += splash < 0 ? 4 + 6 : 2 + 4 + 5 + 4 + 5 + 2 + 5 + 4 + 5 + 2 + 5 + 5
                    + 2 + 6 + ActorBank6Timing.AnimSeedSlotYCycles + 6;
                cycles += 2 + 6 + events.Enqueue(0x38) + 7;
            }
            cycles += 4 + 4;
            return y >= peak ? cycles + 3 + 6
                : cycles + 2 + 7 + 6 + FaceTowardPlayer(slot, player, out _) + 2 + 5 + 5 + 2 + 5 + 5 + 6;
        }

        // $B373, after the shared defeat threshold check in $B36A.
        private static int BossFlash(int index, out byte flash)
        {
            flash=BossBehaviors.InvulnTimer;
            int cycles=3;
            if (flash==0) return cycles+3+4+2+5+6;
            cycles+=2+2+2+2+((flash&4)!=0 ? 3 : 2)+4+2+5+((flash&4)!=0 ? 0 : 3)+3;
            if (index!=BossBehaviors.ProjectileSlot) return cycles+3+6;
            flash--;
            return cycles+2+5+6;
        }

        private static int BossDamage(ObjectSystem objects,ObjectSystem.Slot boss,byte flash,ActorEventTiming events)
        {
            int cycles=3;
            if (flash!=0) return cycles+3+2+6;
            cycles+=2+6+ProjectileNoHit(objects,boss,out bool hit,out int index);
            if (!hit) return cycles+3+2+6;
            var projectile=objects.Slots[index];
            byte anim=projectile.AnimNumber;
            cycles+=2+3+4;
            int tests=anim switch { 0x13=>1,0x14=>2,0x16=>3,0x19=>4,0x1A=>5,0x18=>6,0x17=>7,_=>8 };
            cycles+=4*tests+(tests<8 || anim==0x29 ? 1 : 0);
            cycles+=5*(tests<=5 ? 1 : tests==6 ? 2 : 3)+2+6+events.Enqueue(0x1D)+3+4+2;
            if (projectile.Behavior==7) cycles+=3;
            else
            {
                cycles+=2+4+2;
                if (anim==0x17) cycles+=3;
                else cycles+=2+2+(anim==0x18 ? 3 : 2+6+2+6+ActorBank6Timing.AnimSeedSlotYCycles+2+5+5+6);
            }
            return cycles+2+3+3+2+6;
        }

        private static int StartBossDefeat(ObjectSystem objects,byte playerState)
        {
            int cycles=2;
            for (int i=15;i!=0;i--)
            {
                var slot=objects.Slots[i];
                cycles+=4;
                if (!slot.Active) cycles+=3;
                else
                {
                    cycles+=2+2+5+4;
                    cycles+=slot.Behavior switch { 0x51=>5,0x54=>9,0x57=>13,_=>3*4+2+5+5 };
                }
                cycles+=2+2+(i==1 ? 2 : 3);
            }
            cycles+=2+5+2+5+4+2+4*5+6+18+3+2;
            return cycles+(playerState==6 ? 3 : 2+2+(playerState==7 ? 3 : 2+2+3))+6;
        }

        // $B1D4. The eighth hit uploads the 128-byte arena strip before the item spawns.
        private static int SteelbeakBarrier(ObjectSystem objects, ObjectSystem.Slot slot,
            PlayerCore player, ActorEventTiming events)
        {
            bool initial = (slot.StateLow & 15) == 0;
            int cycles = 4+2+(initial ? 2+2*(2+5)+7 : 3)+4;
            if (initial || slot.T4A0 != 0) return cycles+2+7+6;
            cycles += 3+4;
            if (slot.HitFlash != 0) cycles += 4+7; // $B1F4 -> $B236 crosses a page
            else
            {
                cycles += 2+6+ProjectileNoHit(objects,slot,out bool hit);
                if (!hit) cycles += 4; // $B1F9 -> $B239
                else
                {
                    cycles += 2+2+5+2+6+events.Enqueue(0x1D)+3+2;
                    if (player.WeaponSelected != 2) cycles += 3;
                    else
                    {
                        cycles += 2;
                        for (int i=2; i<=3; i++)
                            cycles += 4+(objects.Slots[i].Active ? 2+2+4 : 3);
                    }
                    cycles += 7+4+2;
                    if (slot.T490 == 7)
                    {
                        const int copy = 3+4+3+4+3+2+2+2 + 128*(5+5+2+2+2+3)-1 + 3+2+4+3+6;
                        return cycles+2+2+6+copy+5+6+BarrierSpawnCycles(objects,true)+3+ClearSlot;
                    }
                    cycles += 3+7;
                }
            }
            cycles += 4;
            if (slot.T480 != 0) return cycles+3+7+6;
            cycles += 2+2+5+6 + 2+3+2+3+2;
            int count = 0;
            for (int i=15; i>6; i--)
            {
                var child = objects.Slots[i];
                cycles += 4+(child.Active ? 3 : 2);
                if (child.Active)
                {
                    bool matches = child.AnimNumber == 0x61;
                    cycles += 3+4+(matches ? 2+5+3 : 3);
                    if (matches) count++;
                }
                cycles += 2+2+(i==7 ? 2 : 3);
            }
            return cycles+3+2+(count==2 ? 3+2+6+3 : 2+2+6+2+6+BarrierSpawnCycles(objects,false))+6;
        }

        private static int BarrierSpawnCycles(ObjectSystem objects, bool heal)
        {
            int cycles = 6+ActorBank6Timing.FindFreeSlot(objects,out int free);
            if (free<0) return cycles+3+6;
            return cycles+2+(heal ? 3 : 0)+2*(2+5+4+5)+2+6+ActorBank6Timing.AnimSeedSlotYCycles
                +2*(2+5)+(heal ? 2+5 : 0)+6;
        }

        // $F93F compares 16-bit coordinates but uses the low byte of each distance to select a sector.
        private static int AimSectorCycles(PlayerCore player, ObjectSystem.Slot slot, out int bearing)
        {
            int dx=player.X-slot.X, dy=player.Y-slot.Y;
            int x=Math.Abs(dx)&255, y=Math.Abs(dy)&255;
            int quadrant=(dy<0 ? 4 : 0)+(dx<0 ? 2 : 0);
            int cycles=2+4+2+4+3+4+4+4+2+(dy<0 ? 2+2+2+2 : 3)+3
                +4+2+4+3+4+4+4+(dx<0 ? 2+2+2+2+2 : 3)+3+3;
            if (x<y)
            {
                (x,y)=(y,x);
                quadrant++;
                cycles+=2+3+3+3+4+3+2;
            }
            else cycles+=3;
            cycles+=2+3+3+2+2+3;
            int quarter=x>>2, refine=0;
            if (quarter<y)
            {
                refine=quarter*2<y ? 2 : 1;
                cycles+=2+5+2+3+(refine==2 ? 2+5 : 3);
            }
            else cycles+=3;
            bearing=EnemyBehaviors.SectorTable[4*quadrant+refine];
            return cycles+2+2+2+2+3+2+4+6;
        }

        private static int MinionShotCycles(ObjectSystem objects, ObjectSystem.Slot slot, PlayerCore player)
        {
            int cycles=6+ActorBank6Timing.FindFreeSlot(objects,out int free);
            if (free<0) return cycles+3+6;
            return cycles+2+3+4*(4+5)+2+6+ActorBank6Timing.AnimSeedSlotYCycles+3*(2+5)
                +6+AimSectorCycles(player,slot,out _)+2+3+4+3+5+4*(3+4+3+5)+6;
        }

        private static int SteelbeakMinion(ObjectSystem objects,ObjectSystem.Slot slot,PlayerCore player,ITileMap tiles)
        {
            int state=slot.StateLow&15;
            bool initialize=state==0;
            int cycles=4+2;
            if (initialize)
            {
                cycles+=2+5+2+5+7+6+(2+16*4+6)+2+5+2+5+6+(3+3+3+2+2+4+6)+5;
                state=1;
            }
            else cycles+=3;
            cycles+=3;
            if (BossBehaviors.DefeatTimer!=0)
            {
                int restore=3+2+(BossBehaviors.DefeatTimer==1 ? 2+2+3+3+4+6+23 : 3)+6;
                return cycles+2+6+restore+5+6+(2+5+5+6)+6;
            }
            cycles+=3+4+2+2;
            if (state==1)
            {
                int y=(byte)slot.Y+((slot.YFrac+(initialize ? 0 : slot.YVelFrac))>>8)+(initialize ? 2 : slot.YVelInt);
                bool wrap=(byte)y>=0xF0;
                int integrate=4+2+4+5+4+4+5+2+(wrap ? 2+2+5+4+2+5 : 3)+6;
                return cycles+2+2+2+6+integrate+2+((byte)(wrap ? y+16 : y)<0x48 ? 3 : 2+7)+6;
            }
            if (state==2)
            {
                cycles+=3+4;
                if (slot.T480!=0) return cycles+4+7+6;
                return cycles+2+7+2+5*5+2+5+4+2+(slot.Behavior==0x60 ? 2+2+5+5 : 3+2*(2+5))+6;
            }
            if (state!=3) throw new NotSupportedException("$AF91 minion state");
            cycles+=2+2+4+4;
            cycles+=slot.T4B0!=0 ? 3 : 2+6+MinionShotCycles(objects,slot,player)+6+(3+3+3+2+2+4+6)+5;
            cycles+=7+4;
            int xSpeed=slot.XVelInt, ySpeed=slot.YVelInt, yFraction=slot.YVelFrac;
            if (slot.T480!=0) cycles+=3;
            else
            {
                if (!(tiles is LevelTileMap map) || map.ArenaData==null) throw new NotSupportedException("$B0C9 minion velocity tables");
                int direction=slot.Direction;
                cycles+=2+3;
                if (player.SteelbeakReleased==0)
                {
                    cycles+=2+6+6+AimSectorCycles(player,slot,out int bearing)+3+4+2+2+2+2+3+2+2+2;
                    int difference=((direction+8-bearing)&15)-8;
                    if (difference==0) cycles+=3;
                    else
                    {
                        cycles+=2+(difference>0 ? 3+7 : 2+7+3)+4+2+5;
                        direction=(direction-Math.Sign(difference))&15;
                    }
                    cycles+=6;
                }
                else cycles+=3;
                int aim=(byte)(direction+slot.T4A0);
                cycles+=4+2+4+2+4*(4+5)+PageCross(0xB0C9,aim)+PageCross(0xB0D9,aim)
                    +PageCross(0xB0E9,aim)+PageCross(0xB0F9,aim)+4+2+4+PageCross(0xB109,aim)+5+4+5;
                xSpeed=map.ArenaData[0x30F9+aim]; ySpeed=map.ArenaData[0x30D9+aim]; yFraction=map.ArenaData[0x30C9+aim];
            }
            cycles+=7+2+3+4+((xSpeed&128)!=0 ? 2+5 : 3)+4+2+4+5+4+4+5+4+3+5+4+2+4+5+4+4+5+2;
            int low=(byte)(slot.Y+ySpeed+((slot.YFrac+yFraction)>>8));
            return cycles+(low==0 ? 3 : 2+2+(low==0xFF ? 3 : 2)) + (low==0 || low==0xFF ? 2+5+4+2+2+5 : 0)+6;
        }

        private static int SteelbeakCycles(ObjectSystem objects,int index,PlayerCore player,ITileMap tiles,ActorEventTiming events)
        {
            var boss=objects.Slots[index];
            int phase=boss.StateLow&15;
            const int dispatch=4+2+2+4+3+4+3+5;
            if (phase==0)
            {
                int descent=dispatch+4*(2+5)+3;
                if (player.SteelbeakReleased==0) return descent+3+6;
                int y=(byte)boss.Y+((boss.YFrac+0x70)>>8);
                descent+=2+6+4+2+4+5+4+4+5+2+(y>=0xF0 ? 2+2+5+4+2+5 : 3)+6;
                y=(byte)(y>=0xF0 ? y+0x10 : y);
                descent+=4+2+(y==0x70 ? 2+4+2+5 : 3)+4+2;
                return descent+(y!=0xB0 ? 3 : 2+2+AnimSet+2+3+2*(2+5)+7)+6;
            }
            if (phase<1 || phase>5) throw new NotSupportedException("$AD6F Steelbeak phase");
            int cycles=dispatch+6+3+2;
            if (BossBehaviors.DamageAccum>=16)
            {
                if (phase==3) throw new NotSupportedException("$AE4C reflected shot after defeat");
                return cycles+2+3+StartBossDefeat(objects,player.State)+4+2+3+6;
            }
            cycles+=3+BossFlash(index,out byte flash);
            if (phase==3)
            {
                cycles+=6+6+ProjectileNoHit(objects,boss,out bool hit);
                if (hit) throw new NotSupportedException("$B4BA reflected shot");
                cycles+=3+6;
            }
            cycles+=4+2+2;
            if (phase!=3) cycles+=6+BossDamage(objects,boss,flash,events);
            if (phase==2) return cycles+4+2+(boss.AnimTimer!=8 ? 3 : 2+2+AnimSet+2*(2+5)+7)+6;
            if (phase==5) return cycles+2+5+5+4+(boss.T4A0!=0 ? 3 : 2+5*(2+5))+7+6;
            if (phase==4)
            {
                cycles+=4+2;
                if (boss.AnimNumber!=0x66)
                    return cycles+2+4+(boss.T490!=0 ? 3 : 2+2+6+events.Enqueue(0x3D)+2+AnimSet+6+FaceTowardPlayer(boss,player,out _))+7+6;
                cycles+=3+4+2;
                if (boss.AnimFrame!=1) return cycles+3+6;
                cycles+=2+4+2;
                if (boss.AnimTimer!=8) return cycles+3+6;
                cycles+=2+6+ActorBank6Timing.FindFreeSlot(objects,out int free);
                if (free<0) return cycles+3+6;
                return cycles+2+3+4+5+2+2+4+2+4+3+4+4+3+5+4+5+4+2+2+5+4+5
                    +2+6+ActorBank6Timing.AnimSeedSlotYCycles+3*(2+5)+3+3+3+2+2+4+3+5+2+AnimSet+7+6;
            }
            var motion=ActorMotion.From(boss);
            bool right=(boss.T480&1)!=0;
            cycles+=4+2+(right ? 2 : 3)+6+(4+2+5+6)+6+ActorMotionTiming.IntegrateX(ref motion,boss.XVelInt,boss.XVelFrac,!right)+4+2;
            bool turn=right ? (byte)motion.X>=0xE0 : (byte)motion.X<0x20;
            cycles+=turn ? (right ? 2+3 : 2) : (right && phase==1 ? 4 : 3);
            if (turn)
            {
                cycles+=4+2+5;
                if (phase==1)
                {
                    int roll=(EnemyBehaviors.RngE4+EnemyBehaviors.RngE5+(right ? 1 : 0))&15;
                    if (!(tiles is LevelTileMap map) || map.ArenaData == null) throw new NotSupportedException("$AF81 arena table");
                    bool attack=map.ArenaData[0x2F81+roll]==0;
                    cycles+=6+3+3+3+2+2+4+6+(attack ? 2+2+6+events.Enqueue(0x3E)+2+AnimSet+7 : 3);
                }
            }
            if (phase==3) cycles+=4+2+((byte)player.Y==0xB4 ? 2+7 : 3);
            return cycles+6;
        }

        // Bank 1 $9EA0 and $9F10 use the same $B36A hit-flash and $B39E projectile checks.
        private static int LiquidatorCycles(ObjectSystem objects, int index, ActorEventTiming events)
        {
            var slot = objects.Slots[index];
            int state = slot.StateLow & 15;
            if (state != 3 && state != 4) throw new NotSupportedException("9DA7 Liquidator state " + state);
            if (BossBehaviors.DamageAccum >= 0x10) throw new NotSupportedException("B315 boss defeat");
            int cycles = 4 + 2 + 2 + 4 + 3 + 4 + 3 + 5;
            if (state == 3)
            {
                cycles += 4 + 2;
                if (slot.AnimFrame != 3) cycles += 3;
                else if (slot.AnimTimer != 4) cycles += 2 + 4 + 2 + 3;
                else cycles += 2 + 4 + 2 + 2 + 2 + 6 + events.Enqueue(0x37);
            }

            cycles+=6+3+2+3+BossFlash(index,out byte flash);
            cycles += 4 + 2 + 2 + 6 + 3;
            if (flash != 0) cycles += 3 + 6;
            else
            {
                cycles += 2 + 6 + ProjectileNoHit(objects, slot, out bool hit);
                if (hit) throw new NotSupportedException("B3A7 boss projectile damage");
                cycles += 3 + 6;
            }
            if (state == 4)
            {
                cycles += 4 + 2;
                if (slot.AnimFrame != 2) cycles += 3;
                else if (slot.AnimTimer != 8) cycles += 2 + 4 + 2 + 3;
                else cycles += 2 + 4 + 2 + 2 + 2 + AnimSet + 2 + 5 + 5 + 2 + 5;
                return cycles + 2 + 5 + 6;
            }
            if (slot.T4A0 == 0)
            {
                cycles += 4 + 2 + 4; // $9EC0 through the frame load at $9EC5
                byte frame = slot.AnimFrame;
                cycles += frame switch
                {
                    5 => 2 + 3,
                    8 => 4 + 2 + 3,
                    11 => 4 + 4 + 2 + 3,
                    _ => 4 + 4 + 4 + 3
                };
                if (frame is 5 or 8 or 11)
                {
                    cycles += 4 + 2;
                    if (slot.AnimTimer == 4)
                        cycles += 2 + 6 + SpawnGeyserCycles(objects, slot.T480 != 0);
                    else cycles += 3;
                }
                cycles += 4 + 2;
                if (frame != 12) return cycles + 3 + 6;
                return cycles + 2 + 4 + 2 + (slot.AnimTimer == 4 ? 2 + 7 : 3) + 6;
            }
            cycles += 4 + 3 + 2 + 5 + 5 + 4;
            cycles += slot.T490 == 0 ? 2 + 2 + AnimSet + 2 + 5 + 7 : 4; // $9EFD crosses page
            return cycles + 7 + 6;
        }

        private static int SpawnGeyserCycles(ObjectSystem objects, bool vertical)
        {
            int cycles = 6 + ActorBank6Timing.FindFreeSlot(objects, out int slot);
            if (slot < 0) return cycles + 3 + 6;
            cycles += 2 + 3 + 4 + 5 + 4 + 5 + 4 + 5 + 2 + 5 + 4 + 5 + 2 + 5 + 4;
            cycles += (vertical ? 3 : 2) + 2 + 6 + ActorBank6Timing.AnimSeedSlotYCycles + 2 + 5;
            return cycles + (vertical ? 0 : 3) + 2 + 5 + 2 + 5 + 6;
        }

        private static int MovingPlatformCycles(ObjectSystem.Slot slot, PlayerCore player, ITileMap tiles)
        {
            int state = slot.StateLow & 15;
            int cycles = 4 + 2 + 2 + 4 + 3 + 4 + 3 + 5; // $8CE6 dispatch
            if (state == 0)
                return cycles + 2 + 5 + 5 + 2 + 5 + 4 + 2 + (slot.Behavior == 0x56 ? 3 + 2 : 2 + 2 + 3) + 5 + 7 + 6;
            bool waiting = state == 1;
            var motion = ActorMotion.From(slot);
            bool left = slot.Direction == 2;
            if (!waiting)
            {
                if (state != 2) throw new NotSupportedException("8CE6 platform dispatch");
                cycles += 2 + 4 + 2 + (left ? 3 : 2) + 2 + 6
                    + ActorMotionTiming.MoveX(ref motion, slot.XVelInt, slot.XVelFrac, left, left ? 0x5F : 0x5C, 2, player, tiles)
                    + (left ? 0 : 3) + 3;
                if (motion.ProbeClass != 0) throw new NotSupportedException("8D4E platform turn");
                cycles += 3 + 2 + 5;
            }
            bool samePage = waiting ? slot.X >> 8 == player.X >> 8 : slot.Y >> 8 == player.Y >> 8;
            cycles += 4 + 4;
            if (!samePage) return cycles + 3 + 6;
            int dy = (byte)player.Y - (byte)motion.Y;
            cycles += 2 + 6 + 4 + 2 + 4 + (dy >= 0 ? 3 : 2 + 2 + 2 + 2) + 6 + 2; // $F919
            if (Math.Abs(dy) >= 0x15) return cycles + 3 + 6;
            int dx = player.X - motion.X;
            cycles += 2 + 6 + 4 + 2 + 4 + 3 + 4 + 4 + 4 + (dx >= 0 ? 3 : 2 + 2 + 2 + 2) + 6 + 2; // $F928
            if ((byte)Math.Abs(dx) >= 0x10) return cycles + 3 + 6;
            if (waiting) return cycles + 2 + 7 + 6;

            // $8D88 through $8DC4. A hanging rider can detach and cut velocity here.
            if (player.State == 0x0E) throw new NotSupportedException("8D8E hanging rider");
            cycles += 2 + 3 + 2 + 3 + 4 + (player.YVelInt < 0 ? 3 : 2 + 2 + 5) + 3;
            int tests = player.State switch { 0 => 2, 2 => 3, 3 => 4, 6 => 5, _ => 0 };
            if (tests == 0) return cycles + 5 * 4 + 6;
            cycles += 4 * tests + 1 + 2 + 5 + 4 + 2 + (left ? 4 : 2);
            int pixel = left ? (player.XFrac < 0x80 ? -1 : 0) : (player.XFrac >= 0x80 ? 1 : 0);
            int x = (ushort)(player.X + pixel);
            bool crossedPage = (x >> 8) != (player.X >> 8);
            cycles += 4 + 2 + 2 + 4 + 4 + 2 + 4 + (crossedPage ? 2 + 4 + 2 + 4 : 3);
            var probe = new ActorProbeTiming(player, tiles);
            cycles += 3 + 2 + 3 + 2 + 3 + 2 + 6 + probe.MeasureProbe(x, player.Y, left ? 3 : 0, 3, out byte wall, playerSlot: true);
            if (wall >= 3) throw new NotSupportedException("8E07 platform rider wall");
            return cycles + 3 + 2 + 3 + 3 + 2 + 3 + 3 + 6;
        }

        /// <summary>$9083 shot: state 0 arms 1.00 X / 1.6E Y, then X moves by $0580 bit 0 and $F2D7
        /// (points $28/$29) rises or falls; any class bursts it into anim $14 and clears the behaviour.</summary>
        private static int FireShot(ObjectSystem.Slot slot, PlayerCore player, ITileMap tiles)
        {
            var motion = ActorMotion.From(slot);
            byte xVelInt = slot.XVelInt, xVelFrac = slot.XVelFrac;
            int cycles = 4 + 2;
            if ((slot.StateLow & 15) == 0)
            {
                cycles += 2 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 7;
                xVelFrac = 0; xVelInt = 1; motion.YVelFrac = 0x6E; motion.YVelInt = 1;
            }
            else cycles += 3;
            bool right = (slot.Direction & 1) != 0;
            cycles += 4 + 2 + (right ? 2 : 3) + 6 + ActorMotionTiming.IntegrateX(ref motion, xVelInt, xVelFrac, !right) + (right ? 3 : 0);
            cycles += 2 + 2 + 6 + ActorMotionTiming.MoveY(ref motion, player.GravityFrac, 0x28, 1, player, tiles, out _) + 3;
            if (motion.ProbeClass == 0) return cycles + 3 + 6;
            return cycles + 2 + 2 + AnimSet + 2 + 5 + 6;
        }

        /// <summary>$8F71 fire spitter: state 0 arms the drift and dies on cell $27 in scroll mode 2;
        /// SFX $2A when $95&amp;3=0; anim $A5 fires a $7E shot on frame $10 timer 2 and turns to $A4 on
        /// $15; anim $A4 drifts diagonally and flips its vertical sense on a $3D timer.</summary>
        private static int FireSpitter(ObjectSystem objects, ObjectSystem.Slot slot, PlayerCore player, ITileMap tiles,
            ActorEventTiming events, byte parity)
        {
            int cycles = 4 + 2;
            byte t490 = slot.T490, t480 = slot.T480;
            var motion = ActorMotion.From(slot);
            byte xVelInt = slot.XVelInt, xVelFrac = slot.XVelFrac;
            if ((slot.StateLow & 15) == 0)
            {
                cycles += 2 + 5 + 5 + 2 + 5 + 2 + 5 + 2 + 5 + 7 + 2 + 5;
                t490 = 0; xVelInt = 0; xVelFrac = 0x92; motion.YVelFrac = 0x62; motion.YVelInt = 1; t480 = 0x3C;
                var map = tiles as LevelTileMap;
                if (map == null) throw new NotSupportedException("8F97 cell owner absent");
                cycles += 3 + 5 + PageCross(map.World.GridAddress, player.CellIndex) + 2;
                if (player.CellGridByte == 0x27)
                {
                    cycles += 2 + 3 + 2;
                    if (player.ScrollMode == 2) return cycles + 2 + 3 + ClearSlot;
                }
                cycles += 3;
            }
            else cycles += 3;
            cycles += 3 + 2;
            if ((parity & 3) != 0) cycles += 3;
            else cycles += 2 + 2 + 6 + events.Enqueue(0x2A);
            byte anim = slot.AnimNumber;
            cycles += 4 + 2;
            if (anim != 0xA5)
            {
                cycles += 2 + 2;
                if (anim == 0xA4)
                {
                    cycles += 3 + 4;
                    if (t480 != 0) cycles += 4;                       // BNE $900C crosses $8F/$90
                    else { cycles += 2 + 2 + 5 + 4 + 2 + 5 + 2 + AnimSet; t480 = 0x3D; t490 ^= 1; }
                    cycles += 7 + 4 + 2;
                    bool right = (slot.Direction & 1) != 0;
                    bool up = (t490 & 1) != 0;
                    cycles += (right ? 2 : 3) + 6 + ActorMotionTiming.IntegrateX(ref motion, xVelInt, xVelFrac, !right) + 6 + 4 + 2 + 5 + 6
                        + 4 + 2;
                    if (right) cycles += up ? 3 : 2;
                    else cycles += up ? 3 : 2;
                    cycles += 3 + (up ? YSubtract(motion) : YAdd(motion));
                    return cycles;
                }
                cycles += 2 + 2 + AnimSet;                       // BEQ not taken, LDA #$A5, JSR $FA6C → $8FC1
                anim = 0xA5;
            }
            else cycles += 3;
            // $8FC1 with the $A5 pose: the anim frame/timer belong to the slot (a fresh $FA6C zeroes them).
            byte frame = slot.AnimNumber == 0xA5 ? slot.AnimFrame : (byte)0;
            byte timer = slot.AnimNumber == 0xA5 ? slot.AnimTimer : (byte)0;
            cycles += 4 + 2;
            if (slot.Flags == 0x50) return cycles + 3 + 6;
            cycles += 2 + 2;
            if (slot.Flags == 0x10) return cycles + 3 + 6;
            cycles += 2 + 4 + 2;
            byte compared;
            if (frame != 0x10) { cycles += 3; compared = frame; }
            else
            {
                cycles += 2 + 4 + 2;
                if (timer == 2)
                {
                    cycles += 2 + 4 + 3 + 6 + FaceTowardPlayer(slot, player, out byte facing) + 6
                        + SpawnShot(objects, slot, facing) + 3 + 5 + 6;
                    return cycles;
                }
                cycles += 3; compared = timer;
            }
            cycles += 2;
            if (compared != 0x15) return cycles + 3 + 6;
            return cycles + 2 + 2 + AnimSet + 6;
        }

        private static int DefeatedBoss(ObjectSystem.Slot slot, PlayerCore player, ActorEventTiming events)
        {
            var motion=ActorMotion.From(slot);
            bool initialize=(slot.StateLow&15)==0, left=(slot.Direction&1)==0;
            int cycles=2+2*4+3*5+4+2;
            if (initialize)
            {
                cycles+=2+5+4*(2+5)+2+6+events.Enqueue(0x1E)+7;
                motion.YVelFrac=0x44; motion.YVelInt=3;
            }
            else cycles+=3;
            cycles+=4+2+(left ? 3 : 2+3)+6+(4+2+5+6)+6
                +ActorMotionTiming.IntegrateX(ref motion,initialize ? (byte)0 : slot.XVelInt,initialize ? (byte)0x80 : slot.XVelFrac,left);
            cycles+=6+ActorMotionTiming.IntegrateAndDecay(ref motion,player.GravityFrac)+4+2;
            return cycles+((byte)motion.Y<0xE0 ? 3 : 2+2+3)+6;
        }

        /// <summary>JSR $F81D body: $F7EE faces the player, $F808 copies the facing into $0400.</summary>
        private static int FaceTowardPlayer(ObjectSystem.Slot slot, PlayerCore player, out byte facing)
        {
            bool playerRight = slot.X < player.X;
            facing = playerRight ? (byte)1 : (byte)2;
            int direction = 2 + 5 + 4 + 2 + 4 + 4 + 4 + (playerRight ? 3 : 2 + 2 + 5) + 6;
            int flags = 4 + 2 + 2 + 2 + 2 + 3 + 4 + 2 + 3 + 5 + 6;
            return 6 + direction + 6 + flags + 6;
        }

        /// <summary>$9039: a $7E shot 12 px ahead and 4 px lower, in the first free slot 15..5.</summary>
        private static int SpawnShot(ObjectSystem objects, ObjectSystem.Slot slot, byte facing)
        {
            int cycles = 6 + 2;
            int free = -1;
            for (int index = 15; index >= 5; index--)
            {
                cycles += 4;
                if (!objects.Slots[index].Active) { cycles += 3 + 2 + 6; free = index; break; }
                cycles += 2 + 2 + 2 + (index > 5 ? 3 : 2);
            }
            if (free < 0) return cycles + 2 + 6 + 3 + 6;
            return cycles + 2 + 3 + 4 + 5 + 2 + 2 + 4 + 2 + 4 + 3 + 4 + 4 + 3 + 5 + 4 + 5
                + 4 + 2 + 2 + 5 + 4 + 5 + 2 + 6 + (5 + 2 + 5 + 5 + 2 + 5 + 2 + 5 + 6) + 2 + 5 + 2 + 5 + 6;
        }

        private static int YAdd(ActorMotion motion)
        {
            int carry = (motion.YFrac + motion.YVelFrac) >> 8;
            int low = ((motion.Y & 0xFF) + (byte)motion.YVelInt + carry) & 0xFF;
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + 2 + (low < 0xF0 ? 3 : 2 + 2 + 5 + 4 + 2 + 5) + 6;
        }

        private static int YSubtract(ActorMotion motion)
        {
            int fraction = motion.YFrac - motion.YVelFrac;
            int low = (motion.Y & 0xFF) - (byte)motion.YVelInt - (fraction < 0 ? 1 : 0);
            return 4 + 2 + 4 + 5 + 4 + 4 + 5 + (low < 0 ? 2 + 2 + 5 + 4 + 2 + 5 : 3) + 6;
        }

        public static int MeasureBank1AndTail(ObjectSystem objects, byte cell, ushort gridAddress,
            byte cellIndex, byte deferredBank, out string unsupported)
        {
            int cycles = MeasureBank1Script(objects, out unsupported);
            if (cycles < 0) return -1;
            int tail = MeasureEnvironmentTail(cell, gridAddress, cellIndex, deferredBank, out unsupported);
            return tail < 0 ? -1 : cycles + tail;
        }

        /// <summary>$CA8C after the bank-1 script returns: the $CA8F cell test, the bank-5 switch and
        /// the shadow clear before $CABB or $CAD1. Both bank switches take the same path through $FF55.</summary>
        public static int MeasureEnvironmentTail(byte cell, ushort gridAddress, byte cellIndex, byte deferredBank,
            out string unsupported)
        {
            unsupported = null;
            int cycles = 6 + 3 + 5 + PageCross(gridAddress, cellIndex);
            byte[] cells = { 0x14, 0x34, 0x56, 0x76, 0x97, 0xB5, 0x98 };
            for (int cellTest = 0; cellTest < cells.Length; cellTest++)
            {
                cycles += 2;
                if (cell == cells[cellTest])
                {
                    cycles += 3;
                    break;
                }
                cycles += 2;
            }
            if (deferredBank != 0) { unsupported = "deferred bank"; return -1; }
            cycles += 2 + 6 + 55 + 2 + 3 + 6 + ClearShadowCycles(4);
            return cycles;
        }

        public static int ClearShadowCycles(byte cursor)
        {
            if ((cursor & 3) != 0) throw new ArgumentException("Shadow cursor must be aligned", nameof(cursor));
            int records = cursor == 0 ? 64 : (256 - cursor) / 4;
            return 3 + 2 + (cursor == 4 ? 2 + 2 + 4 : 3) + 2
                + records * (5 + 2 + 2 + 2 + 2 + 3) - 1 + 6;
        }

        public static int ProjectileNoHit(ObjectSystem objects, ObjectSystem.Slot target, out bool hit)
        {
            return ProjectileNoHit(objects, target, out hit, out _);
        }

        public static int ProjectileNoHit(ObjectSystem objects, ObjectSystem.Slot target, out bool hit, out int projectileSlot)
        {
            hit = false;
            projectileSlot = -1;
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
                        if (projectile.Behavior == 0x1F) cycles += 3;
                        else
                        {
                            cycles += 2 + 4 + 2 + 4 + 2;
                            for (int behaviorTest = 1; behaviorTest <= 4; behaviorTest++) cycles += 2 + 2;
                            cycles += 4;
                            if ((target.Flags & 0x80) == 0) cycles += 3;
                            else
                            {
                                cycles += 2 + 2;
                                if ((target.Flags & 4) != 0) return cycles + 4 + 6;
                                cycles += 2 + 4 + 3 + 4 + 3 + 4 + 3 + 3 + 6;
                                int deltaX = projectile.X - target.X;
                                int magnitudeX = deltaX >= 0 ? (byte)deltaX : (byte)-deltaX;
                                int hitClass = target.BehaviorParam & 31;
                                cycles += 33 + (deltaX >= 0 ? 3 : 6) + 4;
                                if (magnitudeX >= EnemyBehaviors.ProjectileXSize[hitClass]) cycles += 3 + 6;
                                else
                                {
                                    int deltaY = (byte)projectile.Y - (byte)target.Y;
                                    int magnitudeY = deltaY >= 0 ? deltaY : -deltaY;
                                    hit = magnitudeY < EnemyBehaviors.ProjectileYSize[hitClass];
                                    cycles += 2 + 3 + 2 + 4 + (deltaY >= 0 ? 3 : 6) + 4 + (hit ? 3 : 2) + 6;
                                }
                                cycles += hit ? 4 : 2;
                                if (hit) { projectileSlot = slotIndex; return cycles + 6; }
                            }
                        }
                    }
                }
                cycles += 5 + 3 + 2 + (slotIndex == 2 ? 2 : 4);
            }
            return cycles + 2 + 6;
        }

        private static int PageCross(int address, int index) => ((address & 255) + index) > 255 ? 1 : 0;
    }
}
