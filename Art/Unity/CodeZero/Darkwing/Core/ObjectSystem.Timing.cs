namespace Darkwing.Core
{
    public sealed partial class ObjectSystem
    {
        public int LastPlacementAnchorCycles { get; private set; } = -1;
        public string PlacementAnchorTimingUnsupportedReason { get; private set; }
        public int LastPlacementSpawnCycles { get; private set; } = -1;
        public string PlacementSpawnTimingUnsupportedReason { get; private set; }

        /// <summary>$8040-$807F scans the bank-4 pointers through byte index $FF.
        /// After INY wraps, the untaken BNE at $8054 leaves Z set for BEQ $807B.</summary>
        public bool TryMeasurePlacementAnchorCycles(ushort scrollX, byte scrollRow, out int cycles, out string reason,
            System.Collections.Generic.List<LevelTileMap.StagingTimingStep> firstScan = null)
            => TryScanPlacementAnchor(scrollX, scrollRow, out _, out cycles, out reason, firstScan);

        internal bool TryScanPlacementAnchor(ushort scrollX, byte scrollRow, out byte cursor, out int cycles, out string reason,
            System.Collections.Generic.List<LevelTileMap.StagingTimingStep> firstScan = null)
        {
            int Step(ushort pc, int price)
            {
                firstScan?.Add(new LevelTileMap.StagingTimingStep(pc, price));
                return price;
            }
            cycles = Step(0x8040, 2); // LDY #$00
            cursor = 0;
            reason = null;
            if (Placements == null || PlacementListIndex < 0 || PlacementListIndex >= ListXloPtrLo.Length)
            { reason = "8040 placement pointer owner"; return false; }
            int count = Placements.ObjectCount;
            if (count <= 0 || count > 256) { reason = "8040 native placement count"; return false; }
            int listBase = ListXloPtrLo[PlacementListIndex] | ListXloPtrHi[PlacementListIndex] << 8;
            for (int y = 0; y < 256; y++)
            {
                if (!TryReadPlacement(Placements, y, out var placement))
                { reason = "8040 placement bytes unavailable at index " + y; return false; }
                cycles += Step(0x8042, 5 + PlacementReadPageCross(listBase + count, y)) + Step(0x8044, 3);
                bool row = placement.ScreenY == scrollRow;
                cycles += Step(0x8046, row ? 2 : 3);
                if (row)
                {
                    cycles += Step(0x8048, 5 + PlacementReadPageCross(listBase, y)) + Step(0x804A, 2) + Step(0x804B, 3);
                    cycles += Step(0x804D, 5 + PlacementReadPageCross(listBase - count, y)) + Step(0x804F, 3);
                    bool found = ((placement.ScreenX << 8) | placement.X) >= scrollX;
                    cycles += Step(0x8051, found ? 3 : 2);                       // BCS $807B
                    if (found) { cursor = (byte)y; break; }
                }
                cycles += Step(0x8053, 2);
                if (y == 255) { cycles += Step(0x8054, 2) + Step(0x8056, 3); break; }
                cycles += Step(0x8054, 3);                                       // BNE $8042
            }
            cycles += 3 + 3 + 6;
            return true;
        }

        public bool TryMeasurePlacementSpawnCycles(ushort scrollX, ushort scrollY, byte scrollState, out int cycles, out string reason)
            => MeasurePlacementSpawn(scrollX, scrollY, scrollState, CursorFwd, null, out cycles, out reason);

        // The NMI can land while the first slot is being prepared. Its index and
        // coordinates are five separate stores and $04D0 is still inactive.
        internal sealed class PlacementPrefix
        {
            internal readonly System.Collections.Generic.List<LevelTileMap.StagingTimingStep> Steps;
            internal ushort NextPc { get; private set; }
            private Slot _slot;
            private byte _index, _oldIndex;
            private ushort _x, _y, _oldX, _oldY;
            internal PlacementPrefix(System.Collections.Generic.List<LevelTileMap.StagingTimingStep> steps) { Steps = steps; }
            internal void Step(ushort pc, int cycles)
            {
                if (NextPc == 0) Steps.Add(new LevelTileMap.StagingTimingStep(pc, cycles));
            }
            internal void End(ushort pc) { if (NextPc == 0) NextPc = pc; }

            internal void RecordSlotSetup(Slot slot, byte index, GameData.Placement placement)
            {
                if (NextPc != 0) return;
                _slot = slot;
                _index = index; _oldIndex = slot.PlacementIndex;
                _x = (ushort)(placement.ScreenX << 8 | placement.X); _oldX = slot.X;
                _y = (ushort)(placement.ScreenY << 8 | placement.Y); _oldY = slot.Y;
                Step(0x8133, 2); Step(0x8134, 5); Step(0x8137, 3); Step(0x8139, 5);
                Step(0x813C, 3); Step(0x813E, 5); Step(0x8141, 3); Step(0x8143, 5);
                Step(0x8146, 3); Step(0x8148, 5);
                Step(0x814B, 2); Step(0x814D, 3); Step(0x814F, 2); Step(0x8151, 3);
                Step(0x8153, 2); Step(0x8155, 3); Step(0x8157, 2); Step(0x8159, 3);
                End(0x815B);
            }

            internal void PublishSlotStore(ushort pc)
            {
                switch (pc)
                {
                    case 0x8134: _slot.PlacementIndex = _index; break;
                    case 0x8139: _slot.X = (ushort)((_slot.X & 0xFF00) | (_x & 255)); break;
                    case 0x813E: _slot.X = _x; break;
                    case 0x8143: _slot.Y = (ushort)((_slot.Y & 0xFF00) | (_y & 255)); break;
                    case 0x8148: _slot.Y = _y; break;
                }
            }

            internal void RestoreBeforeFullPass()
            {
                if (_slot == null) return;
                _slot.PlacementIndex = _oldIndex; _slot.X = _oldX; _slot.Y = _oldY;
            }
        }

        internal bool MeasurePlacementSpawn(ushort scrollX, ushort scrollY, byte scrollState, byte startForward,
            PlacementPrefix prefix, out int cycles, out string reason)
        {
            cycles = 0;
            reason = null;
            int mode = scrollState & 15;
            if (mode == 0) { cycles = 14; return true; }
            if (mode != 1 && mode != 2 && mode != 4 && mode != 8) { reason = "8090 reverse placement walk"; return false; }
            if (Placements == null || PlacementListIndex < 0 || PlacementListIndex >= ListXloPtrLo.Length)
            { reason = "8090 placement pointer owner"; return false; }
            int listBase = ListXloPtrLo[PlacementListIndex] | ListXloPtrHi[PlacementListIndex] << 8;
            int count = Placements.ObjectCount;
            var active = new bool[SlotCount];
            var placements = new byte[SlotCount];
            for (int slotIndex = 0; slotIndex < SlotCount; slotIndex++)
            { active[slotIndex] = Slots[slotIndex].Active; placements[slotIndex] = Slots[slotIndex].PlacementIndex; }
            if (mode == 2) return TryMeasureReversePlacementCycles(listBase, count, scrollX, scrollY, active, placements, out cycles, out reason);
            cycles = mode == 1 ? 12 : mode == 4 ? 20 : 24;
            prefix?.Step(0x8090, 3); prefix?.Step(0x8092, 2); prefix?.Step(0x8094, 2);
            prefix?.Step(0x8096, 2); prefix?.Step(0x8098, mode == 1 ? 3 : 2);
            if (mode != 1)
            {
                prefix?.Step(0x809A, 2); prefix?.Step(0x809C, 2);
                prefix?.Step(0x809E, 2); prefix?.Step(0x80A0, mode == 4 ? 3 : 2);
                if (mode == 8) { prefix?.Step(0x80A2, 2); prefix?.Step(0x80A4, 3); }
            }
            int cursor = startForward;
            for (int visits = 0; visits < 256; visits++)
            {
                cycles += 9;
                prefix?.Step(0x80BF, 3); prefix?.Step(0x80C1, 6);
                if (!TryMeasurePlacementWindow(cursor, listBase, count, scrollX, scrollY, out bool inside, out int window, out reason, prefix)) return false;
                cycles += window;
                prefix?.Step(0x80C4, inside ? 2 : 3);
                if (!inside) { cycles += 3; break; }
                cycles += 8;
                prefix?.Step(0x80C6, 6);
                if (!TryMeasurePlacementActivation(cursor, listBase, count, active, placements, out int activation, out reason, prefix)) return false;
                cycles += activation + 5;
                cursor = (cursor + 1) & 255;
                prefix?.Step(0x80C9, 5); prefix?.Step(0x80CB, cursor == 0 ? 2 : 3);
                cycles += cursor == 0 ? 2 : 3;
                if (cursor == 0) break;
                if (visits == 255) { reason = "8090 forward placement wrap"; return false; }
            }
            prefix?.End(0x80CD);
            cycles += 3;
            if (cursor == 0) { cycles += 12; return true; }
            cycles += 2;
            for (int visits = 0; visits < 256; visits++)
            {
                cursor = (cursor - 1) & 255;
                cycles += 8;
                if (!TryMeasurePlacementWindow(cursor, listBase, count, scrollX, scrollY, out bool inside, out int window, out reason)) return false;
                cycles += window + (inside ? 3 : 2);
                if (!inside) { cycles += 9; return true; }
            }
            reason = "8090 reverse-cursor adjustment wrap";
            return false;
        }

        private bool TryMeasureReversePlacementCycles(int listBase, int count, ushort scrollX, ushort scrollY,
            bool[] active, byte[] placements, out int cycles, out string reason)
        {
            cycles = 16;
            reason = null;
            int cursor = CursorRev;
            bool terminated = false;
            for (int visits = 0; visits < 256; visits++)
            {
                cycles += 9;
                if (!TryMeasurePlacementWindow(cursor, listBase, count, scrollX, scrollY, out bool inside, out int window, out reason)) return false;
                cycles += window;
                if (!inside) { cycles += 3; terminated = true; break; }
                cycles += 8;
                if (!TryMeasurePlacementActivation(cursor, listBase, count, active, placements, out int activation, out reason)) return false;
                cycles += activation + 5;
                cursor = (cursor - 1) & 255;
                cycles += cursor == 0 ? 2 : 3;
                if (cursor == 0) { terminated = true; break; }
            }
            if (!terminated) { reason = "8090 reverse placement wrap"; return false; }
            cycles += 3;
            for (int visits = 0; visits < 256; visits++)
            {
                cursor = (cursor + 1) & 255;
                cycles += 8;
                if (!TryMeasurePlacementWindow(cursor, listBase, count, scrollX, scrollY, out bool inside, out int window, out reason)) return false;
                cycles += window + (inside ? 3 : 2);
                if (!inside) { cycles += 9; return true; }
            }
            reason = "8090 forward-cursor adjustment wrap";
            return false;
        }

        private bool TryMeasurePlacementWindow(int index, int listBase, int count, ushort scrollX, ushort scrollY,
            out bool inside, out int cycles, out string reason, PlacementPrefix prefix = null)
        {
            inside = false;
            cycles = 0;
            reason = null;
            if (!TryReadPlacement(Placements, index, out var placement)) { reason = "80DA placement bytes unavailable"; return false; }
            int borrowX = placement.X < (scrollX & 255) ? 1 : 0;
            int pageX = placement.ScreenX - (scrollX >> 8) - borrowX;
            prefix?.Step(0x80DA, 5 + PlacementReadPageCross(listBase, index)); prefix?.Step(0x80DC, 3);
            prefix?.Step(0x80DE, 2); prefix?.Step(0x80DF, 3);
            prefix?.Step(0x80E1, 5 + PlacementReadPageCross(listBase - count, index)); prefix?.Step(0x80E3, 3);
            prefix?.Step(0x80E5, 3); prefix?.Step(0x80E7, pageX != 0 ? 3 : 2);
            cycles = 33 + PlacementReadPageCross(listBase, index) + PlacementReadPageCross(listBase - count, index);
            if (pageX != 0) { prefix?.Step(0x80FB, 6); return true; }
            bool borrowY = placement.Y < (scrollY & 255);
            prefix?.Step(0x80E9, 5 + PlacementReadPageCross(listBase + count * 2, index)); prefix?.Step(0x80EB, 3);
            prefix?.Step(0x80ED, 2); prefix?.Step(0x80EE, 3); prefix?.Step(0x80F0, borrowY ? 2 : 3);
            if (borrowY) { prefix?.Step(0x80F2, 2); prefix?.Step(0x80F4, 2); }
            prefix?.Step(0x80F5, 5 + PlacementReadPageCross(listBase + count, index)); prefix?.Step(0x80F7, 3);
            prefix?.Step(0x80F9, 3); prefix?.Step(0x80FB, 6);
            cycles += 26 + (borrowY ? 3 : 0) + PlacementReadPageCross(listBase + count * 2, index)
                + PlacementReadPageCross(listBase + count, index);
            inside = placement.ScreenY - (scrollY >> 8) - (borrowY ? 1 : 0) == 0;
            return true;
        }

        private bool TryMeasurePlacementActivation(int index, int listBase, int count, bool[] active, byte[] placements,
            out int cycles, out string reason, PlacementPrefix prefix = null)
        {
            cycles = 37;
            reason = null;
            prefix?.Step(0x80FC, 2); prefix?.Step(0x80FD, 3); prefix?.Step(0x80FE, 2);
            prefix?.Step(0x8100, 2); prefix?.Step(0x8101, 4); prefix?.Step(0x8104, 3);
            prefix?.Step(0x8106, 4); prefix?.Step(0x8107, 2); prefix?.Step(0x8108, 2); prefix?.Step(0x8109, 2);
            prefix?.Step(0x810A, 2); prefix?.Step(0x810B, 4); prefix?.Step(0x810E, 3);
            // $8110 branches across a page to $80FB on a consumed placement.
            if (IsPlacementSpawned((byte)index))
            { prefix?.Step(0x8110, 4); prefix?.Step(0x80FB, 6); cycles += 8; return true; }
            prefix?.Step(0x8110, 2); prefix?.Step(0x8112, 2); prefix?.Step(0x8114, 2);
            cycles += 4;
            for (int slotIndex = SlotCount - 1; slotIndex >= 5; slotIndex--)
            {
                cycles += 4;
                prefix?.Step(0x8115, 4);
                if (placements[slotIndex] == index)
                {
                    prefix?.Step(0x8118, 3); prefix?.Step(0x8121, 4);
                    cycles += 7;
                    if (active[slotIndex]) { prefix?.Step(0x8124, 4); prefix?.Step(0x80FB, 6); cycles += 10; return true; }
                    prefix?.Step(0x8124, 2);
                    cycles += 2;
                    break;
                }
                prefix?.Step(0x8118, 2); prefix?.Step(0x811A, 2); prefix?.Step(0x811B, 2);
                prefix?.Step(0x811D, slotIndex == 5 ? 2 : 3);
                if (slotIndex == 5) prefix?.Step(0x811F, 3);
                cycles += 6 + (slotIndex == 5 ? 5 : 3);
            }
            cycles += 2;
            prefix?.Step(0x8126, 2);
            for (int slotIndex = SlotCount - 1; slotIndex >= 5; slotIndex--)
            {
                cycles += 4;
                prefix?.Step(0x8128, 4);
                if (!active[slotIndex])
                {
                    prefix?.Step(0x812B, 3);
                    cycles += 3;
                    if (!TryReadPlacement(Placements, index, out var placement)) { reason = "8133 placement bytes unavailable"; return false; }
                    prefix?.RecordSlotSetup(Slots[slotIndex], (byte)index, placement);
                    if (!EnemyBehaviors.TryGetType(placement.Type, out _, out _, out byte animation, out _, out _))
                    { reason = "8133 placement type table"; return false; }
                    int record = placement.Type * 4;
                    cycles += 158 + 2 * PlacementReadPageCross(listBase + 3 * count, index);
                    // $815B-$816F: ASL/ASL keeps the wrapped low byte in Y and adds only
                    // the second carry to each pointer's high byte. Types 64..104 therefore
                    // address the same 105 records without inheriting a phantom page cross.
                    cycles += PlacementReadPageCross(0x8AB3, record & 255) + PlacementReadPageCross(0x8C57, record & 255);
                    for (int field = 1; field <= 3; field++) cycles += PlacementReadPageCross(0x8AB3, (record + field) & 255);
                    cycles += ((placement.ScreenX << 8) | placement.X) < Slots[0].X ? 40 : 46;
                    int noFlip = System.Array.IndexOf(NoFlipAnims, animation);
                    cycles += noFlip >= 0 ? 9 + noFlip * 4 : 93;
                    cycles += 79;
                    active[slotIndex] = true;
                    placements[slotIndex] = (byte)index;
                    return true;
                }
                prefix?.Step(0x812B, 2); prefix?.Step(0x812D, 2); prefix?.Step(0x812E, 2);
                prefix?.Step(0x8130, slotIndex == 5 ? 2 : 3);
                cycles += 6 + (slotIndex == 5 ? 2 : 3);
            }
            cycles += 6;
            prefix?.Step(0x8132, 6);
            return true;
        }

        private static int PlacementReadPageCross(int pointer, int index) => ((pointer & 255) + index) > 255 ? 1 : 0;
    }
}
