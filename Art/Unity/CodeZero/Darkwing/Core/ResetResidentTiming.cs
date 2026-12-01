using System;

namespace Darkwing.Core
{
    public static class ResetResidentTiming
    {
        public readonly struct BodyWork
        {
            public readonly int Cycles, CopyrightSetupCycles, BodyPcOffset, RenderOnAtCycles, RenderOffAtCycles;
            public readonly bool Commits;
            public readonly ushort BodyPc, YieldStackPointer, StopPc;

            public BodyWork(int cycles, bool commits, int copyrightSetupCycles, ushort bodyPc, int bodyPcOffset, ushort yieldStackPointer, ushort stopPc = 0xC5F7, int renderOnAtCycles = -1, int renderOffAtCycles = -1)
            {
                Cycles = cycles; Commits = commits; CopyrightSetupCycles = copyrightSetupCycles;
                BodyPc = bodyPc; BodyPcOffset = bodyPcOffset; YieldStackPointer = yieldStackPointer;
                StopPc = stopPc;
                RenderOnAtCycles=renderOnAtCycles;
                RenderOffAtCycles=renderOffAtCycles;
            }
        }

        private static int Branch(int pc, int target, bool taken) => !taken ? 2 : 3 + (((pc + 2) & 0xFF00) != (target & 0xFF00) ? 1 : 0);

        // $DDCB/$DE03 JSR $FF06 yields push their frame back to $B9.
        private const ushort LoaderYieldStack = 0xB9;

        public static BodyWork Measure(int stage, byte fadeFrame, byte fadeLevel, byte timer, byte[] palette0320, byte[] bank2, byte oamCursor)
        {
            const ushort masterStack = 0xBF;
            const ushort plainYieldStack = 0xBB;
            const ushort fadeYieldStack = 0xB9;
            const ushort loaderFadeYieldStack = 0xB4;
            if (stage == 2)
                return new BodyWork(2 + 3 + 2 + 3 + 6 + 20 + Fade(palette0320, 0x10) + 3 + 3 + 6 + 49, true, -1, 0xC5A5, 0, fadeYieldStack);
            if (stage == 3)
            {
                bool ramp = (fadeFrame & 3) == 0;
                int cycles = 4 + 2 + 2 + Branch(0xC2AE, 0xC2A6, !ramp);
                if (!ramp) return new BodyWork(cycles + 3 + 6 + 49, true, -1, 0xC2AA, 0, fadeYieldStack);
                byte level = (byte)(fadeLevel + 0x10);
                cycles += 3 + 2 + 3 + 3 + 2 + Branch(0xC2B9, 0xC2BF, level == 0x50);
                if (level == 0x50) return new BodyWork(cycles + 6 + 6 + 49, true, -1, 0xC2AA, 0, plainYieldStack);
                return new BodyWork(cycles + 3 + Branch(0xC2BD, 0xC285, true) + Fade(palette0320, level) + 3 + 3 + 6 + 49, true, -1, 0xC2AA, 0, fadeYieldStack);
            }
            if (stage == 4)
            {
                int setup = Copyright(bank2);
                return new BodyWork(setup + 3 + Branch(0xC5EA, 0xC5EF, true) + 5 + 6 + 49, true, setup, 0xC5B3, 0, plainYieldStack);
            }
            if (stage == 5)
            {
                int cycles = 3 + 3 + Branch(0xC5EA, 0xC5EF, timer != 0);
                if (timer != 0)
                    return new BodyWork(cycles + 5 + 6 + 49, true, -1, 0xC5E8, 3, plainYieldStack);
                // $C5EC JMP $C5F7 keeps the same pass in the loader:
                // $C95C, $31=7, $DD57 -> $C248 -> $C276 and the first ramp, then the $FF06 yield.
                return new BodyWork(cycles + 3 + FirstLoader(palette0320), true, -1, 0xC5F7, 0, loaderFadeYieldStack);
            }
            if (stage == 6)
            {
                bool ramp = (fadeFrame & 3) == 0;
                int cycles = 4 + 2 + 2 + Branch(0xC2AE, 0xC2A6, !ramp);
                if (!ramp) return new BodyWork(cycles + 3 + 6 + 49, true, -1, 0xC2AA, 0, loaderFadeYieldStack);
                byte level = (byte)(fadeLevel + 0x10);
                cycles += 3 + 2 + 3 + 3 + 2 + Branch(0xC2B9, 0xC2BF, level == 0x50);
                if (level == 0x50)
                    return new BodyWork(cycles + 6 + 6 + ClearSlots() + 6 + Wipe(oamCursor) + 3 + 49,
                        true, -1, 0xC2AA, 0, fadeYieldStack);
                return new BodyWork(cycles + 3 + Branch(0xC2BD, 0xC285, true) + Fade(palette0320, level) + 3 + 3 + 6 + 49,
                    true, -1, 0xC2AA, 0, loaderFadeYieldStack);
            }
            if (stage == 7)
                return new BodyWork(6 + 49, true, -1, 0xDD5A, 0, fadeYieldStack);
            throw new NotSupportedException("Reset resident has no priced body for stage " + stage);
        }

        /// <summary>The first section-door fade yield: the reached $CAE2…$CA6E prefix, then
        /// $CA6E/$CA72 → $E388/$E38A → $C248/$C276 and the first $C285 ramp through $C2A7/$FF19.
        /// $C24B/$C24E and $C251 belong to the fade-exit frame, not to this entry.</summary>
        public static BodyWork MeasureSectionFadeEntry(int caE2ToCa6E, byte[] palette)
        {
            if (caE2ToCa6E < 0) throw new NotSupportedException("Section fade entry prefix is unpriced");
            int entry = 3 + 2 + 6 + 3 + 6 + 6 + 20;
            return new BodyWork(caE2ToCa6E + entry + Fade(palette, 0x10) + 3 + 3 + 6 + 49,
                true, -1, 0xCA6E, 0, 0xB4);
        }

        /// <summary>$DD5D-$DE86: descriptors, palettes, CHR, render-off and the $C235 clear up to
        /// the $E698 stream loop head. The loop is inline in $DE24 and has no $FF06 of its own, so
        /// the honest endpoint is a stop at $DE86 rather than a fabricated Waiting.</summary>
        public static BodyWork MeasureStaging(RoomDecoder.World world, bool audioRingNonZero, bool audioSlotFree)
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            int cycles = 94;                                                   // $DD5D-$DDA4
            cycles += audioRingNonZero ? 20 + SoundEnqueue(audioSlotFree) : 8; // $DDA6-$DDAB/$F84E
            cycles += 27;                                                      // $DDAE-$DDBD
            cycles += BackgroundPalette(world.BgPalIdx);                       // $C2F9
            cycles += 13;                                                      // $DDC0-$DDC5
            cycles += SpritePalette(world.SpPalIdx, world.Id);                 // $C319
            cycles += 6 + 6;                                                 // $DDC8/$DE24 JSR $C14E
            int renderOff=cycles+14;                                         // $C154 mask store completes before $C157 RTS
            cycles += 20 + 6 + ClearSlots();                                 // $C14E/$DE27/$C235
            cycles += 121;                                                     // $DE2A-$DE84 with $23 == 0
            if (world.StartCell != 0) cycles += 12;                            // $DE7C falls into $DE7E-$DE84
            return new BodyWork(cycles, false, -1, 0xDD5D, 0, 0xBB, 0xDE86,renderOffAtCycles:renderOff);
        }

        /// <summary>$DDCB JSR $FF06 after the staging loop exits: the same 55-cycle yield
        /// shape as the $DD5A stage. The $DD5A yield resumed at $BB, and this JSR pushes
        /// its frame back to $B9 (the $DE03 yield after $DDCE shows the same owner).</summary>
        public static BodyWork MeasureLoaderYield()
        {
            return new BodyWork(6 + 49, true, -1, 0xDDCB, 0, LoaderYieldStack);
        }

        public static BodyWork MeasureLoaderSpawn(byte world)
        {
            // $DDCE through $DDE8, including $FA78, precedes all three spawn paths.
            int head=2+3+3+2+4+2+5+6+20+2+5+3+2;
            if (world < 7)
                head += 3+2+5+2+5+6+20+2+3; // $DDEF and $F5FC
            else
            {
                head += 2+3+3+2;              // $DDEA through $DE0B
                if (world == 8) head += 3+2+4;
                else head += 2+2+(world == 10 ? 3+2+4 : 2+3);
            }
            return new BodyWork(head+6+20+6+49,true,-1,0xDDCE,0,LoaderYieldStack,renderOnAtCycles:head+6+14);
        }

        // $E3F0..$E451 reseed the player, restore the HUD and turn rendering back on.
        internal static int SectionSpawn(byte continues, byte weapon)
        {
            const int hudSlot=2+2+5+5+2+6+23+2+5+5+2+5+2+5+4*4+6; // $C887
            int cycles=2+6+20+2+4+2+4+2+6+20+2+3+3;
            if (continues==0) cycles+=3;
            else
            {
                cycles+=2+6+PlayerCore.MeasureCardHudSeedCycles(weapon)+3+2+(weapon==0 ? 3 : 2);
                if (weapon!=0) cycles+=4*(weapon-1)+2+3+2+4+(weapon<3 ? 3 : 0)+2+4+3;
            }
            if (continues==0 || weapon==0) cycles+=6+hudSlot+2+4+4;
            return cycles+2+3+3+6+20+6+49;
        }

        // Even section IDs 4..14 enter the bank-4 $9800 walk via $E495 / $C25F.
        internal static int ArenaFadeStart(byte checkpoint,byte[] palette,int walkCycles)
        {
            int checks=3+4*(checkpoint/2-1)+2+3+2+3
                +3+4*(checkpoint/2-2)+2+3+3;
            return checks+2+6+55+6+walkCycles+3+3+23+Fade(palette,0x30)+3+3+6+49;
        }

        public static BodyWork MeasureLoaderFadeStart(byte[] palette,int walkCycles)
        {
            if(walkCycles<0)throw new NotSupportedException("Clocked first-loader OAM walk");
            int prefix=3+2+6+55+6+walkCycles+3+23; // DE06, C254/FF55/8000/C25C/C270
            return new BodyWork(prefix+Fade(palette,0x30)+3+3+6+49,true,-1,0xDE06,0,0xB8);
        }

        public static BodyWork MeasureLoaderFadeResume(byte frame,byte level,byte[] palette,byte world=7)
        {
            if(world!=7&&world!=9)throw new NotSupportedException("Clocked loader fade requires world7/9");
            return MeasureFadeInResume(frame, level, palette, world==7, 0xC666);
        }

        internal static BodyWork MeasureArenaFadeResume(byte frame,byte level,byte[] palette)
            => MeasureFadeInResume(frame,level,palette,false,0xCA75);

        private static BodyWork MeasureFadeInResume(byte frame,byte level,byte[] palette,bool introYield,ushort returnPc)
        {
            bool ramp=(frame&3)==0;
            int cycles=4+2+2+Branch(0xC2AE,0xC2A6,!ramp);
            if(!ramp)return new BodyWork(cycles+3+6+49,true,-1,0xC2AA,0,0xB8);
            level=(byte)(level-0x10);
            cycles+=3+2+3+3+2+2+3; // C2B0..C2BB, BEQ50 not taken
            bool again=(level&0x80)==0;
            cycles+=Branch(0xC2BD,0xC285,again);
            // C2BF returns to the actual caller. World7 enters C601's FEFF;
            // world9 reaches C666, before the still unpriced first story panel.
            if(!again)
                return introYield ? new BodyWork(cycles+6+2+6+6+49,true,-1,0xC2AA,0,0xB9)
                    : new BodyWork(cycles+6,false,-1,0xC2AA,0,0xBF,returnPc);
            return new BodyWork(cycles+Fade(palette,level)+3+3+6+49,true,-1,0xC2AA,0,0xB8);
        }

        public static BodyWork MeasureIntroHold(int remaining, int stream = 0x0E)
        {
            if(remaining<1||remaining>30)throw new ArgumentOutOfRangeException(nameof(remaining));
            IntroGate(stream);
            // FF02 DEX / FF03 BNE FEFF crosses the FF/FE page when taken.
            if(remaining>1)return new BodyWork(2+Branch(0xFF03,0xFEFF,true)+6+49,true,-1,0xFF02,0,0xB9);
            // The first dialog also switches PRG to2; the second already owns that bank.
            int entry = stream == 0x0E ? 2+3+2+6+55+6 : 2+3+6;
            return new BodyWork(2+Branch(0xFF03,0xFEFF,false)+6+entry+6+TextClear(stream)+49,
                true,-1,0xFF02,0,0xB9);
        }

        private static int IntroGate(int stream)
        {
            if(stream!=0x0E&&stream!=0x0F)throw new NotSupportedException("Clocked text requires an auto-advance intro stream");
            return stream==0x0E ? 3+2+3 : 3+2+2+2+3;
        }

        // Bank2 AADD..AB54: marker, descriptor headers, 29 iterations filling
        // all three lines, terminator and JMP FF06. Both filler gates are executed.
        private static int TextClear(int stream) => 18+IntroGate(stream)+2+54+IntroGate(stream)+2+29*22-1+12;

        /// <summary>AA03 or F8B1 through the next text F89A/FF06. The caller adds
        /// the actual native OAM walk after executing this body; there is no fixture price.</summary>
        public static BodyWork MeasureIntroText(TextEngine text, byte[] bank2, byte frame, bool audioSlotFree)
        {
            if(text==null||!text.Running||bank2==null||bank2.Length!=0x4000)
                throw new ArgumentException("Running native text and bank2 required");
            int stream=text.StreamId, gate=IntroGate(stream);
            bool first=text.Yielding;
            int cycles=first ? 22+10+gate : 62+((frame&3)!=0 ? 30 : 37+SoundEnqueue(audioSlotFree)-3);
            ushort pc=(ushort)(first ? 0xAA03 : 0xF8B1);
            int pointer=bank2[0x2BAA+stream]|bank2[0x2BBD+stream]<<8;
            int index=text.ByteIndex,line=text.Line;
            for(int step=0;step<3;step++)
            {
                if((uint)(pointer+index-0x8000)>=(uint)bank2.Length)
                    throw new NotSupportedException("Text stream byte outside bank2");
                int page=((pointer&255)+index)>255 ? 1 : 0;
                byte value=bank2[pointer+index-0x8000];index++;
                if(value==0xFF)
                {
                    // AAA4..AAD0 seeds the intro-flight object for stream0F.
                    cycles+=48+page+(stream==0x0F ? 94 : 8)+3+11;
                    return new BodyWork(cycles+TextWalkWithoutOam,true,-1,pc,0,0xB6);
                }
                if(value==0xFE)
                {
                    cycles+=52+page+5+3+2;
                    line++;
                    if(line>=3)throw new NotSupportedException("Intro text page-flip continuation is not priced");
                    cycles+=Branch(0xAA83,0xAA17,true)+5+gate;
                    continue;
                }
                cycles+=87+page;
                return new BodyWork(cycles+TextWalkWithoutOam,true,-1,pc,0,0xB4);
            }
            throw new NotSupportedException("Intro text lacks a next glyph/terminator");
        }

        // F89A: save bank, bracket, C21E wipe(cursor4), switch bank5, JSR8000;
        // F8AA..FF19 clears the bracket and commits the one-frame yield.
        private static int TextWalkWithoutOam => 3+3+5+6+Wipe(4)+2+6+55+6+2+3+6+49;

        internal static int MapFlightStep(int stage, int turn, ObjectSystem.Slot flight, byte pressed, byte timer6, byte timer7)
        {
            // $F8B1 restores the bank on return from the preceding walk. $A24D and
            // $A2AD then park the caret. Only the reached movement branches carry a page.
            int cycles = 62 + 2 + 4 + 4;
            var motion = ActorMotion.From(flight);
            if (stage == 7)
            {
                cycles += 2 + 6 + ActorMotionTiming.IntegrateX(ref motion, (byte)flight.XVelInt, flight.XVelFrac, true) + 5 + 3 + 2;
                if (turn + 1 < 64) return cycles + 3;
                // $A262-$A2A6 changes the animation, seeds the coordinates, velocities and two delays.
                return cycles + 2 + (2+3+4+6+23) + (2+5+2+5) + (2+4*5) + (3+4*(4+4)) + (2+4+4);
            }
            cycles += 3 + (pressed != 0 ? 3 : 2);
            if (pressed != 0) return cycles;
            cycles += 2 + 6 + ActorMotionTiming.IntegrateX(ref motion, (byte)flight.XVelInt, flight.XVelFrac, false);
            int y = ((flight.Y & 255) + (byte)flight.YVelInt + ((flight.YFrac + flight.YVelFrac) >> 8)) & 255;
            cycles += 6 + 4+2+4+5+4+4+5+2 + (y < 0xF0 ? 3 : 2+2+5+4+2+5) + 6;
            if (timer6 != 0) return cycles + 4+2+6+3;
            return cycles + 4+3+4 + (timer7 != 0 ? 2+6+3 : 3);
        }

        internal static int MapFlightWalk(int cycles, int oam) => cycles + 2+3+6 + TextWalkWithoutOam + oam;

        // $A300 is a different coroutine from $AA00. A glyph, the page-confirmation
        // walk and the box-clear yield each resume at a different instruction.
        internal static int MapTextStep(TextEngine text, byte[] bank, int frame, byte pressed, int breaks, bool soundAccepted)
        {
            int pointer = bank[0x2BAA + text.StreamId] | bank[0x2BBD + text.StreamId] << 8;
            int index = text.ByteIndex, line = text.Line, cycles;
            const int waitWalk = 2+4+4+2+3+6; // $A402 up to the call to $F89A
            if (text.WaitingForInput)
            {
                int marker = 3*(2+4)+2+3+2+((frame&0x10)==0 ? 3 : 2+2)+4+2+4+3+6;
                cycles = 62+6+marker+3+2;
                if ((pressed&0xC3)==0) return cycles+3+waitWalk+TextWalkWithoutOam;
                cycles += 2+6; // $A41A RTS to the page-clear call or the stream's caller
                return bank[pointer-0x8000+index-1]==0xFF ? cycles : cycles+6+MapBoxClear();
            }
            if (text.Yielding)
            {
                cycles = index == 0 ? 3+4+3+4+3+2+3 : 3;
                cycles += 2*(2+3); // $A313 resets the line, $A317 resets the column
            }
            else
            {
                cycles = 62+4+3+4+3+5+3+2;
                cycles += (frame&3)!=0 ? 3 : 2+2+6+SoundEnqueue(soundAccepted)-3;
                cycles += 3;
            }
            while (true)
            {
                cycles += 3+4+4+4+2+3+4+2+4+3+5+5 + (((pointer&255)+index)>255 ? 1 : 0) + 2;
                byte tile=bank[pointer-0x8000+index++];
                if (tile==0xFF) return cycles+3+3+waitWalk+TextWalkWithoutOam;
                cycles += 2+2; // $A339 not taken, CMP #$FE
                if (tile!=0xFE)
                {
                    cycles += 2+4+2+4+3+3+3+3+3+2+3+6; // $A33D through JSR $A392
                    int caret = 3+2+2+3+2 + (breaks==7 ? 3+10 : 2+2+(breaks==8 ? 3+10 : 2)) + 6;
                    return cycles+caret+6+TextWalkWithoutOam;
                }
                cycles += 3+3+2+2+5+5+3+2; // six cleared missions: INC $5E at $A375
                breaks++;
                if (++line==3) return cycles+2+6+waitWalk+TextWalkWithoutOam;
                cycles += 3+2+3;
            }
        }

        private static int MapBoxClear()
        {
            // $A3AC prepares the marker and three 19-byte runs before JMP $FF06.
            return 4*(2+4)+(2+4+4)+4*(2+4)+(2+3*4)+2+2 + 19*(3*5+2+2+3)-1 + 2+4+3+3+49;
        }

        internal static int MapConfirmationText(int returned) => returned+3+2+2+2+3+6+6+MapBoxClear();

        internal static int MapOpenText(int prefix) => prefix + 6+6+MapBoxClear();
        internal static int MapEntryWalk(int oam) => 4+3+55 + 6+TextWalkWithoutOam+oam;

        // $A1E7 calls the chooser. Subsequent iterations return from the bubble's
        // sprite walk ($A4F8) or the directional yield ($A488/$A4A5).
        internal static int FinalMapChoice(bool entering, bool walked, bool directionalYield, byte pressed, int stream, bool soundAccepted)
        {
            int cycles = (entering ? 6 : walked ? 62+2+4+4+3 : directionalYield ? 3 : 0) + 3+3+2;
            if (pressed==0x80)
                return cycles+3+3+2+(stream==7 ? 2+6+49 : 3+6);
            int direction=pressed&15;
            cycles+=2+3+2+2;
            if (direction==1 || direction==2)
                return cycles+(direction==1 ? 3 : 2+2+3) + 2+6+SoundEnqueue(soundAccepted)-3+3+2+3+6+49;
            // $A45C indirect jump, two $FA6C calls, $A4BC and $A4DC select world 6.
            return cycles+2+2+2 + 3+2+2+4+3+4+3+5 + 2*(2+2+6+23)
                + 3+2+3+3+2+3+2+3+3 + 2+3+6+TextWalkWithoutOam;
        }

        internal static int EndingPanelDelay(int remaining, byte[] palette)
        {
            if (remaining>1) return 2+Branch(0xFF03,0xFEFF,true)+6+49;
            // $D8A2 clears the actors, wipes OAM and resets the four scroll bytes
            // before selecting world $0B and entering the first $DD57 fade.
            return 2+2+6 + 2+3+6+Wipe(4)+2+4*3 + FirstLoader(palette);
        }

        internal static int ClearScoreDelay(int remaining, byte[] palette)
        {
            if (remaining>1) return 2+Branch(0xFF03,0xFEFF,true)+6+49;
            // $9B85 returns to $D936 and starts the first fade in this pass.
            return 2+2+6+6+6+20+Fade(palette,0x10)+3+3+6+49;
        }

        internal static int EndingOpenText(bool second)
        {
            // Both $AAEC and $AB2C choose the filler. For stream 9 the first
            // taken BNE crosses into page $AB, while the second stays there.
            int gates = 2*(3+2+2+2+2+2+(second ? 2+2+3 : 3+2)) + (second ? 1 : 0);
            return 62+6+6 + 18+gates+54+29*22-1+12+49;
        }

        internal static int EndingSkipText(bool second, byte[] palette)
        {
            // $AA03 initializes the stream after its first clear. Start returns
            // via $AA2B and the scene's own RTS to $D86F or $D89D.
            int first = 3+4+3+4+3+2+3 + 2*(2+3) + 3+2+2+2+2+3+2+2+6+6;
            return first + (second ? 2+6+6+49 : 6+6+20+Fade(palette,0x10)+3+3+6+49);
        }

        internal static int FinalMapAccept(int returned, bool firstSound, bool flightSound)
        {
            int hideOtherBubbles = 3+6*(2+2)+2+3+2+4+4+6; // $A571 with world 6
            int seed = 2+2+6+23 + 4*(2+5) + 2+3*5+2+5; // $A216-$A23E
            return returned + 3+2+3 + 2+6+SoundEnqueue(firstSound)-3 + 6+hideOtherBubbles
                + seed + 2+6+SoundEnqueue(flightSound)-3;
        }

        internal static int MapFlightExit(int cycles, bool firstSound, bool secondSound)
        {
            // $A2D7 returns to $D972, clears the 32 spawn-mask bytes and yields at $D983.
            return cycles + 2+6+SoundEnqueue(firstSound)+6 + 2+6+SoundEnqueue(secondSound)-3
                + 2+2+3 + 32*(5+2+3)-1 + 6+49;
        }

        internal static int MapMissionFadeEntry(int world, byte[] palette)
        {
            // $D986-$D990, then $C8B5: bank 4 $8000 copies ten world-indexed pointers.
            int pointers = 3 + 10*(4+3) + (0xFA+world>255 ? 1 : 0) + 6;
            int entry = 6+ClearSlots()+2+3+6+Wipe(4)+6 + 2+6+55+6+pointers;
            return entry + 6+6+6 + 20+Fade(palette,0x10)+3+3+6+49;
        }

        public static BodyWork IncludeOam(in BodyWork work, int walkCycles)
        {
            if(walkCycles<0)throw new NotSupportedException("Intro text OAM walk is unpriced");
            return new BodyWork(work.Cycles+walkCycles,work.Commits,work.CopyrightSetupCycles,
                work.BodyPc,work.BodyPcOffset,work.YieldStackPointer,work.StopPc,work.RenderOnAtCycles,work.RenderOffAtCycles);
        }

        public static BodyWork MeasureIntroTextReturn(int stream)
        {
            int gate=IntroGate(stream);
            // F8B1 bank return, AB5E JSR AB72, AB61 stream gate and RTS;
            // then C612's first FEFF yield or C61E's plain FF06 yield.
            int cycles=62+6+gate+6+gate+6+(stream==0x0E ? 2+6+6+49 : 6+49);
            return new BodyWork(cycles,true,-1,0xF8B1,0,(ushort)(stream==0x0E ? 0xB9 : 0xBB));
        }

        /// <summary>C621: F5A4 radix-240 subtraction, F5DA acceleration/clamp,
        /// bank5 OAM and the height test. The caller adds this first OAM's price,
        /// even when the legacy presentation starts a second walk in the same pass.</summary>
        public static BodyWork MeasureIntroFlight(ObjectSystem.Slot player, byte gravity, bool audioSlotFree)
        {
            if(player==null)throw new ArgumentNullException(nameof(player));
            int fraction=player.YFrac-player.YVelFrac;
            int low=((player.Y&255)-(player.YVelInt&255)-(fraction<0 ? 1 : 0))&255;
            int integrate=39;
            if(low>=240) { low-=240;integrate=56; }
            byte velocityHigh=(byte)(((sbyte)player.YVelInt*256+player.YVelFrac-gravity)>>8);
            int acceleration=velocityHigh<0x80 ? 34 : velocityHigh>=0xF9 ? 38 : 51;
            int cycles=2+6+integrate+6+acceleration+2+6+55+2+3+6;
            bool flying=low<0x5C;
            cycles+=4+2+Branch(0xC63A,0xC61E,flying);
            if(flying)return new BodyWork(cycles+6+49,true,-1,0xC621,0,0xBB);
            // C63C's F850 queue path, wipe(cursor4), bank2 and 9600/FA78;
            // then F89A wipes from A0. Both actual OAM walks are added by the caller.
            int cardEntry=2+6+SoundEnqueue(audioSlotFree)-3+2+3+6+Wipe(4)+2+6+55+6;
            int cardHead=2+6+20+2+3+6;
            int cardFixed=cardEntry+cardHead+CardWalkWithoutOam;
            return new BodyWork(cycles+cardFixed,true,-1,0xC621,0,0xB6,0xC63C);
        }

        private static int CardWalkWithoutOam => 3+3+5+6+Wipe(0xA0)+2+6+55+6+2+3+6+49;

        /// <summary>Bank2 960C/967A, from the returning F8B1 to either another
        /// card walk/yield or the first 9630 FEFF. Uses the live animation state.</summary>
        public static BodyWork MeasureIntroCardIteration(ObjectSystem.Slot player, byte world)
        {
            if(player==null)throw new ArgumentNullException(nameof(player));
            if(world!=7)throw new NotSupportedException("Clocked intro card requires world7");
            bool terminal=player.AnimFrame==0x11;
            int cycles=62+4+2+Branch(0x9611,0x9630,terminal);
            if(!terminal)
            {
                bool blit=player.AnimFrame==0x0F;
                cycles+=2+Branch(0x9615,0x9605,!blit);
                if(blit)
                {
                    cycles+=3+2+Branch(0x961B,0x9623,true)+6;
                    // 40 four-byte records: LDA abs,Y has page-cross penalties;
                    // STA abs,Y always costs5. Keep the 969A last branch separate.
                    int copy=2;
                    for(int y=0;y<0xA0;y+=4)
                    {
                        for(int plane=0;plane<4;plane++)copy+=4+((0x9F+plane+y)>255 ? 1 : 0)+5;
                        copy+=4*2+2+Branch(0x969A,0x967C,y+4<0xA0);
                    }
                    cycles+=copy+3+6;
                    terminal=player.AnimTimer==4;
                    cycles+=4+2+Branch(0x962B,0x9630,terminal);
                    if(!terminal)cycles+=3;
                }
            }
            if(terminal)return new BodyWork(cycles+2+6+6+49,true,-1,0xF8B1,0,0xB7);
            return new BodyWork(cycles+2+3+6+CardWalkWithoutOam,true,-1,0xF8B1,0,0xB6);
        }

        /// <summary>The 9630 and C650 FEFF calls each own 60 yields. The native
        /// flow keeps their combined remaining count, but their stacks are distinct.
        /// The final return enters C655's wipe and the next DD57 fade immediately.</summary>
        public static BodyWork MeasureIntroCardDelay(int remaining, byte[] palette)
        {
            if(remaining<1||remaining>120)throw new ArgumentOutOfRangeException(nameof(remaining));
            int cycles=2+Branch(0xFF03,0xFEFF,remaining!=61&&remaining!=1);
            if(remaining==61)
                return new BodyWork(cycles+6+6+2+6+6+49,true,-1,0xFF02,0,0xB9);
            if(remaining==1)
                return new BodyWork(cycles+6+2+3+6+Wipe(4)+FirstLoader(palette),true,-1,0xFF02,0,0xB4);
            return new BodyWork(cycles+6+49,true,-1,0xFF02,0,(ushort)(remaining>61 ? 0xB7 : 0xB9));
        }

        /// <summary>$E38D-$DE86 for a same-world mission section. The caller supplies the reached
        /// $E38D cycle after the resumed $C251 scheduler/$FECF/$C162 continuation.
        /// The $DE24 loop remains inline and is streamed separately by the physical clock.</summary>
        public static BodyWork MeasureSectionStaging(SectionTable sections, int sectionId, byte worldId, bool audioSlotFree)
        {
            if (sections == null) throw new ArgumentNullException(nameof(sections));
            if ((uint)sectionId >= SectionTable.Count) throw new ArgumentOutOfRangeException(nameof(sectionId));
            int cycles = 3;                                                  // $E38D LDX $10
            cycles += 4 + (0xE7 + sectionId > 255 ? 1 : 0) + 3;              // $E5E7,X → $36
            cycles += 4 + 3 + 3;                                             // $22/$23
            cycles += 4 + 3 + 4;                                             // $FB/$0520
            cycles += 4 + (0xEB + sectionId > 255 ? 1 : 0) + 3 + 4;          // $E4EB,X → $FD/$0500
            cycles += 4 + 3 + 4 + 3;                                         // $1A/$1B
            cycles += 4 + 3;                                                 // $3D
            cycles += 4 + 3 + 6 + SoundEnqueue(audioSlotFree);                // $D9/$F84E
            cycles += 2 + 3 * 4;                                             // $3E/$3F/$EE/$ED
            cycles += 2 + 4 + 2 + 4;                                         // $0510/$04F0
            cycles += 4 + 3 + 6 + BackgroundPalette(sections.BgPaletteIndex(sectionId));
            cycles += 3 + 4 + 6 + SpritePalette(sections.SpritePaletteIndex(sectionId), worldId);
            cycles += 2 + 3 + 6 + 6;                                         // $5B, $E3EA/$DE24 JSR $C14E
            int renderOff = cycles + 14;                                     // $C154 mask store
            cycles += 20 + 6 + ClearSlots();                                 // $C14E/$DE27/$C235
            cycles += 121;                                                   // $DE2A-$DE84, $23 == 0
            if (sections.StartCell(sectionId) != 0) cycles += 12;             // $DE7E-$DE84
            return new BodyWork(cycles, false, -1, 0xE38D, 0, 0xBB, 0xDE86, renderOffAtCycles: renderOff);
        }

        // $DE93 through the call to $8040, with the normal $FF55 bank switch already returned.
        internal const int SectionAnchorEntryCycles = 3 + 2 + 2 + 2 + 6
            + (3 + 3 + 5 + 4 + 2 + 4 + 2 + 4 + 2 + 4 + 2 + 4 + 2 + 3 + 3 + 2 + 6) + 6;

        /// <summary>Mission $DE93-$DEA4, $E3ED JSR $FF06. $8040 and $8090 are measured
        /// from their live lists/cursors by ObjectSystem; $FF55 takes its no-deferred-audio path.</summary>
        public static BodyWork MeasureSectionCompletion(int anchorCycles, int spawnCycles)
        {
            if (anchorCycles < 0 || spawnCycles < 0)
                throw new NotSupportedException("Section $8040/$8090 placement price");
            int cycles = SectionAnchorEntryCycles + anchorCycles + 6 + spawnCycles + 6;
            return new BodyWork(cycles + 6 + 49, true, -1, 0xDE93, 0, LoaderYieldStack);
        }

        /// <summary>$DE93 LDA $31 / CMP #$7 / BCS $DEA5, then $DEA5 LDA $66 / BMI $DE99
        /// (not taken) / RTS, followed by the $DDCB JSR $FF06. Mission worlds use
        /// <see cref="MeasureSectionCompletion"/> for their priced $DE99 placement path.</summary>
        public static BodyWork MeasureLoaderCompletion(byte worldId)
        {
            if (worldId < 7)
                throw new NotSupportedException("$DE99 placement anchor after the loader is unpriced");
            const int exit = 3 + 2 + 3 + 3 + 2 + 6;   // $DE93/$DE95/$DE97/$DEA5/$DEA7/$DEA9
            return new BodyWork(exit + 6 + 49, true, -1, 0xDE93, 0, LoaderYieldStack);
        }

        /// <summary>$F84E at a ring slot: 45 cycles when the slot is empty, 30 when the
        /// enqueue is dropped. $D9 is still overwritten on both paths.</summary>
        internal static int SoundEnqueue(bool accepted)
        {
            int cycles = 3 + 3 + 3 + 3 + 4 + 2;          // STA $D9 .. CMP #$88
            if (!accepted) return cycles + 3 + 3 + 6;    // BNE $F866/LDX $00/RTS
            cycles += 2;                                 // BNE not taken
            cycles += 3 + 4 + 2 + 2 + 2 + 3;             // LDA $01 .. STA $DA
            return cycles + 3 + 6;                       // LDX $00/RTS
        }

        /// <summary>$C2F9: $C35D + (index&lt;&lt;4) copied to both $0300 planes.</summary>
        private static int BackgroundPalette(byte index)
        {
            int y = (index << 4) & 0xFF, cycles = 24;
            for (int offset = 0; offset < 16; offset++)
                if ((0x5D + ((y + offset) & 0xFF)) > 0xFF) cycles++;
            return cycles + 21 * 16 + 47 + 6;
        }

        /// <summary>$C319: the fixed $C4FD bytes plus eight bytes at $C505 + (index&lt;&lt;3),
        /// then the $C33C world override.</summary>
        private static int SpritePalette(byte index, byte world)
        {
            int y = (index << 3) & 0xFF, cycles = 10 + 167 + 5 + 183;
            for (int offset = 0; offset < 8; offset++)
                if ((0x05 + ((y + offset) & 0xFF)) > 0xFF) cycles++;
            if (world == 0x08) return cycles + 24;
            if (world == 0x09) return cycles + 28;
            if (world == 0x0B) return cycles + 32;
            return cycles + 21;
        }

        /// <summary>$D838 branches to the panel fade at $D841 after the final victory or calls the loader at $D8DC.</summary>
        internal static BodyWork MeasureVictoryFadeEntry(int missionHead, byte[] palette, bool finalMission)
        {
            int dispatch = missionHead + 6 + PlayerCore.StateDispatchCycles();
            int clear = finalMission ? 3 + 2 + 3 : 3 + 2 + 2 + 3 + 3 + 3 + 2 + 3 + 2 + 3;
            int fade = (finalMission ? 12 : 18) + 20 + Fade(palette, 0x10) + 3 + 3 + 6 + 49;
            return new BodyWork(dispatch + clear + fade, true, -1, 0xD838, 0, 0xB6);
        }

        /// <summary>$C5F7 JSR $C95C, LDA #7/STA $31, JSR $DD57 -> $C248 -> $C276 and the
        /// first $C285 ramp, ending on the $C2A4/$C2A7 yield.</summary>
        private static int FirstLoader(byte[] palette)
        {
            int cycles = 6 + ClearScroll();
            cycles += 2 + 3 + 6;
            cycles += 6 + 6 + 20;
            cycles += Fade(palette, 0x10);
            return cycles + 3 + 3 + 6 + 49;
        }

        /// <summary>$C235: slots 15..1 only, DEX/BNE exits at X=0.</summary>
        private static int ClearSlots()
        {
            int cycles = 2;
            for (int x = 15; x >= 1; x--)
            {
                cycles += 2 + 5 + 5;
                cycles += 2 + 5;
                cycles += 2 + Branch(0xC245, 0xC237, x - 1 != 0);
            }
            return cycles + 6;
        }

        /// <summary>$C95C: $C235 then slot 0's $0400/$04D0 and the four scroll mirrors.</summary>
        private static int ClearScroll()
        {
            return 6 + ClearSlots() + 2 + 4 + 4 + 4 * 3 + 6;
        }

        /// <summary>$C21E at the live $97 cursor: the $C224 special case plus $0200,X..$02FF.</summary>
        private static int Wipe(int cursor)
        {
            if ((cursor & 3) != 0) throw new NotSupportedException("$C21E requires an aligned $97 cursor");
            int cycles = 3 + 2 + Branch(0xC222, 0xC229, cursor != 4);
            if (cursor == 4) cycles += 2 + 4;
            cycles += 2;
            while (true)
            {
                cursor = (cursor + 4) & 0xFF;
                cycles += 5 + 4 * 2 + Branch(0xC232, 0xC22B, cursor != 0);
                if (cursor == 0) return cycles + 6;
            }
        }

        private static int Fade(byte[] palette, byte level)
        {
            if (palette == null || palette.Length != 32) throw new ArgumentException("Owned0320 palette required");
            int cycles = 2;
            for (int index = 31; index >= 0; index--) cycles += 4 + 5 + 2 + Branch(0xC28E, 0xC287, index != 0);
            cycles += 2;
            for (int index = 31; index >= 0; index--)
            {
                bool positive = (byte)(palette[index] - level) < 128;
                cycles += 4 + 2 + 3 + Branch(0xC298, 0xC29C, positive) + (positive ? 0 : 2);
                cycles += 5 + 2 + Branch(0xC2A0, 0xC292, index != 0);
            }
            return cycles + 3;
        }

        private static int FillNametableCycles()
        {
            int fill = 3 + 3 + 3 + 4 + 3 + 2 + 4 + 3 + 4 + 2 + 4 + 2 + 2 + 3 + 2 + 3;
            fill += 4 * (256 * (4 + 2 + 3) - 1) + 4 * (2 + 3) - 1;
            return fill + 3 + 3 + 2 + 2 + 2 + 4 + 2 + 4 + 2 + 64 * (4 + 2 + 4) - 2 + 3 + 6;
        }

        // $D93C through entry into the bank-2 map writer at $D969.
        internal static int ClearMapPrelude(bool stopSoundAccepted, bool mapSoundAccepted)
        {
            int blank = 6 + 20 + 2 + 6 + SoundEnqueue(stopSoundAccepted);
            int clear = 2 + 2 + 2 + 6 + FillNametableCycles() + 6 + ClearScroll();
            int hide = 2 + 3 + 2 + 3 + 6 + Wipe(4);
            return blank + clear + hide + 5 + 2 + 6 + SoundEnqueue(mapSoundAccepted) + 2 + 6 + 55 + 2 + 6;
        }

        // $C976 resumes, clears the first nametable and returns to $D844/$D872.
        // Both scenes then wipe from $97=4 and call the bank-2 task after a second fill.
        internal static int EndingPanelPrelude()
        {
            int clear = 6 + 20 + 3*2 + 6 + FillNametableCycles() + 6 + ClearScroll() + 6;
            int scene = 2 + 3 + 6 + Wipe(4) + 2 + 4*3 + 3*2 + 6 + FillNametableCycles();
            return clear + scene + 2 + 3 + 2 + 6 + 55 + 2 + 6;
        }

        // From the bank-2 writer's RTS to the $F90C yield on the final map
        // ($8E00/$A100) and the two ending panels ($A900/$9E00).
        internal static int SceneAfterDraw(int task)
        {
            const int palette = 2 + 16*(4+5+5+4+5+5+2+3)-1;
            const int chr = 2+3+2+3+3;
            const int render = 6 + 3+3+6+20+6+49;
            const int anim = 2+2+6+23;
            if (task == 2)
            {
                int sprites = 2+6+20 + 3*(2+4+4)+2+4 + 2+4*4 + anim+2+4+6;
                int bubble = 2+3+2+2+3+2+3 + 2+6+23 + 2*(2+5)+2+4+4
                    +2+4+4+3+3+4+4+3;
                return 6+palette+chr+sprites+6+bubble+render;
            }
            int slots = task==5 ? anim+2*(2+4+4)+2*(2+4) : 2*anim+2*(2+4*4)+4*(2+4);
            return 6+palette+slots+chr+render;
        }

        private static int Copyright(byte[] bank2)
        {
            int wipe = 3 + 2 + 2 + 2 + 4 + 2;
            for (int cursor = 4; cursor <= 252; cursor += 4) wipe += 5 + 4 * 2 + Branch(0xC232, 0xC22B, cursor != 252);
            wipe += 6;
            int fill = FillNametableCycles();
            int render = 5 + 2 + 3 + 4 + 6;
            int clear = 2 + 3 + 2 + 3 + 2 + 2 + 2 + 2 * (256 * (6 + 2 + 3) - 1) + 5 + 2 + 3 + 5 + 2 + 2 + 6;
            int bank = 3 + 3 + 5 + 5 * 4 + 4 * 2 + 2 + 3 + 3 + 2 + 6;
            int cycles = 6 + render + 2 + 3 + 6 + wipe + 6 + clear;
            cycles += 2 + 5 * 3 + 2 + 2 + 2 + 6 + fill + 6 + wipe + 2 + 6 + bank + 2 + 6 + CopyrightTask(bank2);
            int palette = 2 + 16 * (4 + 5 + 5 + 2 + 3) - 1 + 2 + 3 + 3 + 6;
            return cycles + 6 + palette + 6 + render;
        }

        private static int CopyrightTask(byte[] bank2) => VisitBank2Task(bank2, 0, null);

        internal static int VisitBank2Task(byte[] bank2, int task, Action<int, ushort, byte> write)
        {
            if (bank2 == null || bank2.Length != 0x4000) throw new ArgumentException("Bank2 required");
            int pointer = bank2[0x3D + task] | bank2[0x43 + task] << 8, index = 0;
            int cycles = 4 + 3 + 4 + 3 + 2 + 4;
            byte Read()
            {
                if (pointer + index < 0x8000 || pointer + index >= 0xC000) throw new NotSupportedException("VRAM task outside bank 2");
                cycles += 5 + ((pointer & 255) + index > 255 ? 1 : 0);
                return bank2[pointer + index - 0x8000];
            }
            void Advance()
            {
                index = (index + 1) & 255;
                cycles += 2 + Branch(0x8038, 0x803C, index != 0);
                if (index == 0) { pointer += 256; cycles += 5; }
                cycles += 6;
            }
            for (int command = 0; command < 256; command++)
            {
                byte value = Read();
                cycles += 2 + Branch(0x8013, 0x8036, value == 255);
                if (value == 255) return cycles + 6;
                cycles += 4; write?.Invoke(cycles, 0x2006, value); cycles += 6; Advance();
                value = Read(); cycles += 4; write?.Invoke(cycles, 0x2006, value); cycles += 6; Advance();
                int count = Read();
                if (count == 0) count = 256;
                cycles += 2 + 6; Advance();
                for (int item = 0; item < count; item++)
                {
                    value = Read(); cycles += 4; write?.Invoke(cycles, 0x2007, value); cycles += 6; Advance();
                    cycles += 2 + Branch(0x8032, 0x8029, item + 1 != count);
                }
                cycles += Branch(0x8034, 0x800F, true);
            }
            throw new NotSupportedException("Bank-2 VRAM task terminator absent");
        }
    }
}
