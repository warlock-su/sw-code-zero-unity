using System;

namespace Darkwing.Core
{
    public sealed partial class DarkwingGame
    {
        public int LastMissionHeadCycles { get; private set; } = -1;
        public string MissionHeadTimingUnsupported { get; private set; }
        public int LastMissionResumePrefixCycles => LastMissionHeadCycles < 0 ? -1 : 6 + LastInputHookCycles + 18 + LastMissionHeadCycles;
        public int LastCardResumeCycles => Player.LastCardContinuationCycles < 0 ? -1 : 6 + LastInputHookCycles + 18 + Player.LastCardContinuationCycles;

        // $C9B3..$CA17, before ToggleSpecialWeapon changes $98, the sound ring and bolt states.
        private int MeasureSelectCycles(byte pressed)
        {
            bool select = (pressed & 0x20) != 0;
            int cycles = 3 + 2 + HeadBranch(0xC9B7, 0xCA17, !select);
            if (!select) return cycles;
            cycles += 3;
            for (int i = 0; i < SelectGuards.Length; i++)
            {
                bool guarded = Player.State == SelectGuards[i];
                cycles += 2 + HeadBranch(0xC9BD + 4 * i, 0xCA17, guarded);
                if (guarded) return cycles;
            }
            cycles += 3 + HeadBranch(0xC9D1, 0xCA17, Player.GasEnergyLo == 0);
            if (Player.GasEnergyLo == 0) return cycles;
            bool on = (Player.GasToggle ^ 1) != 0;
            cycles += 2 + 6 + (AudioQueueCanEnqueue ? 42 : 27) + 3 + 2 + 3 + HeadBranch(0xC9DE, 0xCA07, on);
            if (on) return cycles + 3 + 3 + 5 + 3 + 4 + 3 + 4;
            cycles += 3 + 2 + HeadBranch(0xC9E4, 0xCA17, Player.GasActive != 1);
            if (Player.GasActive != 1) return cycles;
            bool thunder = Player.WeaponSelected == 2;
            cycles += 4 + 3 + 4 + 3 + 3 + 2 + HeadBranch(0xC9F4, 0xC9F9, !thunder);
            if (thunder)
            {
                cycles += 6 + 6;
                for (int slot = 2; slot <= 3; slot++)
                    cycles += Objects.Slots[slot].Active ? 4 + 2 + 2 + 4 : 4 + 3;
            }
            return cycles + 2 + 3 + 3 + 4 + 4 + HeadBranch(0xCA05, 0xCA17, true);
        }

        private static readonly byte[] SelectGuards = { 9, 0x12, 0x15, 7, 0x12 };

        private void BeginMissionHeadTiming(int selectCycles)
        {
            LastMissionHeadCycles = -1;
            MissionHeadTimingUnsupported = null;
            if (Player.IntroCardPhase || Player.CardWaitRemaining != 0)
            {
                MissionHeadTimingUnsupported = "FF02 resident Card continuation does not enter CAE2";
                return;
            }
            if (Player.LevelActive < 0)
            {
                MissionHeadTimingUnsupported = "C9B0 inactive mission head";
                return;
            }
            if (_pauseActive || (PressedP1 & 0x10) != 0)
            {
                MissionHeadTimingUnsupported = "CA1B pause path";
                return;
            }
            LastMissionHeadCycles = 5 + 3 + 3 + HeadBranch(0xC9AE, 0xC9B3, true)
                + selectCycles
                + 3 + 2 + HeadBranch(0xCA1B, 0xCA40, true);
        }

        private static int HeadBranch(int address, int target, bool taken)
        {
            return taken ? 3 + (((address + 2) & 0xFF00) != (target & 0xFF00) ? 1 : 0) : 2;
        }
    }
}
