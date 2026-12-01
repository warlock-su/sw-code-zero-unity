namespace Darkwing.Core
{
    // Working bytes shared by the player, camera and actor collision services.
    internal struct CollisionProbeAddress
    {
        internal byte Quadrant; // $04, also the low byte of the camera's movement delta
        internal byte Cell;     // $05
        internal ushort Y;      // $07/$08

        internal int SelectPoint(int x, int y)
        {
            // $EC03 branches past the column, quadrant and Y stores if X is negative.
            if ((x & 0x8000) == 0)
            {
                Quadrant = (byte)((x >> 4) & 1);
                Cell = (byte)((x >> 5) & 7);
                Y = (ushort)y;
            }
            return Y;
        }

        internal byte WindowIndex(int x)
        {
            // $EC6D-$EC90 ORs into both existing bytes and leaves them for the next point.
            Cell |= (byte)(((x >> 2) & 0x40) | ((Y >> 2) & 0x38));
            Quadrant |= (byte)((Y >> 3) & 2);
            return (byte)((Cell << 1) | (Quadrant & 1));
        }
    }

    /// <summary>
    /// World-backed collision map + column-streaming nametable (G13).
    /// Rooms are decoded by their grid cells. The nametable is a sliding window:
    /// as ScrollX advances, columns entering the
    /// view are streamed from the decoded rooms into the 32-column ring
    /// (the original streams packed rows via $E63C queues; the visible result
    /// is the same sliding window). The decoded room and the physical $0600
    /// collision window may contain different tiles at the viewport edge.
    /// </summary>
    public sealed partial class LevelTileMap : ITileMap
    {
        public System.Action<LevelTileMap, byte, int> NativeBandQueued;
        public System.Action<LevelTileMap, int, int, int> NativeRowQueued;
        internal PlayerCore StreamingPlayer;
        private bool FinalArenaTiles => _world.Id == 6 && StreamingPlayer?.CheckpointId == 0x0E;
        private readonly RoomDecoder _decoder;
        internal byte[] ArenaData => _decoder.Bank1Data;
        internal System.Action<byte[], int> QueueArenaRedraw;

        internal void OpenSteelbeakArena()
        {
            // $B2D9 reads the command-list pointer at $B2FE, then clears the barrier in $061C.
            int address = ArenaData[0x32FE] | (ArenaData[0x32FF] << 8);
            QueueArenaRedraw?.Invoke(ArenaData, address - 0x8000);
            _collisionWindow[0x1C] = 0;
        }
        private readonly Ppu _ppu;
        private readonly RoomDecoder.World _world;

        private int _row;
        private int _gridOffset;
        private readonly System.Collections.Generic.Dictionary<byte, (byte[] tiles, byte[] meta, byte[] attrs, byte[] types)> _rooms = new();
        /// <summary>
        /// $0140..$014F — the 4×4 tile block of the macro the last band pass read, plus
        /// $11/$12 — its four quadrant palettes (TL, TR, BL, BR). $EA36 opens with
        /// <c>LDA $27 / BMI $EA3B / RTS</c>: room id 0 leaves the chunk pointer at $7FC0
        /// (hi byte $7F, bit 7 clear), so the routine returns before touching this state and
        /// the pass paints the block the previous refresh left. Goldens m1 f18540..18551:
        /// $23 = $32, world 0 <c>Grid[$32] = $00</c>, $26/$27 = $C0/$7F and $0140..$014F held
        /// uniform $10 (the same bytes in two independent captures), so every pass in that
        /// stretch painted $10 — the stale paint, not a room read. $0140 is not part of the
        /// port's RAM mirror, so only the nametable bytes are directly comparable.
        /// </summary>
        private readonly byte[] _bandTable = new byte[16];
        private readonly byte[] _bandPalettes = new byte[4];
        private readonly byte[] _collisionWindow = new byte[256]; // $0600..$06FF
        private bool _restoredCollisionWindow;
        internal CollisionProbeAddress ProbeAddress;
        private readonly byte[] _bandCollision = new byte[2];     // $11/$12 after $EA36
        public byte CameraY;

        public LevelTileMap(RoomDecoder decoder, Ppu ppu, RoomDecoder.World world, LevelTileMap previous = null)
        {
            _decoder = decoder;
            _ppu = ppu;
            _world = world;
            if (previous != null)
            {
                System.Array.Copy(previous._bandTable, _bandTable, _bandTable.Length);
                System.Array.Copy(previous._bandPalettes, _bandPalettes, _bandPalettes.Length);
                previous._collisionWindow.CopyTo(_collisionWindow, 0);
                _restoredCollisionWindow = previous._restoredCollisionWindow;
                ProbeAddress = previous.ProbeAddress;
                previous._bandCollision.CopyTo(_bandCollision, 0);
            }
            SetRoomOrigin(world.StartRow, 0, world.StartCell);
        }

        /// <summary>
        /// $E394 loads the grid cell independently of the camera row and column.
        /// For example, section $19 places cell 8 at column 0 of camera row 4.
        /// </summary>
        public void SetRoomOrigin(int row, int column, byte gridCell)
        {
            _gridOffset = gridCell - row * GridWidth - column;
            _row = row;
        }

        public void LoadRow(int row) => _row = row;

        /// <summary>Current grid row ($FB).</summary>
        public int Row => _row;

        /// <summary>$36 — the section loader rewrites the metatile-set bank before it
        /// rebuilds the row ($E38F STA $36 ... JSR $DE24 → $E698), so decoding must
        /// use the new set. Same-world only: $E388 never touches $32/$34/$2E.</summary>
        public void ApplyTilesetBank(byte setBank)
        {
            _world.SetBank = setBank;
            _world.RoomBank = setBank >= 6 ? (byte)1 : (byte)0; // $EAD7 selects the source room bank from $36
            _rooms.Clear();
        }

        /// <summary>$2E is the stride between adjoining grid rows.</summary>
        public int GridWidth => _world.RowWidth;

        /// <summary>The world descriptor this map was built from ($DD57 tables).</summary>
        public RoomDecoder.World World => _world;

        /// <summary>Number of grid rows described by the level's cell arrays.</summary>
        public int GridRows => _world.Grid.Length / _world.RowWidth;

        /// <summary>Grid byte ($32),Y — room id for linear cell index Y=$22. 0 = no cell ($DC7A/$DCAD).</summary>
        public byte GridByte(int index) =>
            (uint)index < (uint)_world.Grid.Length ? _world.Grid[index] : (byte)0;

        /// <summary>Script byte ($34),Y — cell flags: bit7 blocks the row change ($DC9B), low nibble 1 = hook column ($DAFD).</summary>
        public byte FlagByte(int index) =>
            (uint)index < (uint)_world.Flags.Length ? _world.Flags[index] : (byte)0;

        /// <summary>
        /// Whole-window repaint: page 0 = the camera cell, page 1 = the cell below (a
        /// vertical ride) or the next one (a horizontal room). This is NOT what the loader
        /// does — measured on the original, the staging window leaves the back page at its
        /// previous-screen bytes and the $E698 ring adds only its own band stripes (m1 f1847:
        /// page 1 = 840 untouched name bytes plus the two stripes of cursors $F8-$FF and
        /// $80-$87, and that state is still unchanged at f2600). No scrolling-world entry
        /// repaints through here any more: the world load ($DD57) and the section load ($E388)
        /// publish scroll only and let <see cref="StreamBand"/> own the nametable, and the row
        /// service ($E7C6, through <see cref="ReloadRow"/>) stopped painting pages here; its
        /// queued whole rows are written by <see cref="PaintRow"/>. Remaining callers are the
        /// resident map fly-through and the non-scrolling pseudo
        /// scenes, whose own blit is not modelled. The cell/row formula here ($22 from
        /// scrollX, `_row + page`) is still the pre-$23 approximation.
        /// </summary>
        public void StreamColumns(ushort scrollX)
        {
            int firstCell = scrollX >> 8;
            _ppu.SetScroll(scrollX, CameraY);
            for (int page = 0; page < 2; page++)
            for (int col = 0; col < 32; col++)
            {
                // Horizontal rooms need two adjacent columns; an aligned vertical ride
                // needs the current 240px row plus the next row below it.
                int cell = firstCell + (CameraY == 0 ? page : 0);
                int sourceRow = _row + (CameraY == 0 ? 0 : page);
                StreamColumn(cell * 32 + col, sourceRow, page);
            }
        }

        /// <summary>Per-frame PPU scroll registers only. Scrolling-world nametable bytes belong
        /// to the $E698 band stream (<see cref="StreamBand"/>), so neither the world load
        /// ($DD57) nor the section load ($E388) repaints a window. The $E7C6 row service writes
        /// whole rows of the room at $23 through <see cref="PaintRow"/>.</summary>
        public void SetScroll(ushort scrollX)
        {
            _ppu.SetScroll(scrollX, CameraY);
        }

        /// <summary>
        /// One $E698 pass, addressed by the cursor as it stood when the pass entered
        /// ($E69C reads $25 for the records; $E78A–$E790 only advances it afterwards): the
        /// two tile columns 4a+2h, 4a+2h+1 (a = ($25&gt;&gt;4)&amp;7, h = ($25&gt;&gt;3)&amp;1)
        /// on the four rows 4c…4c+3 (c = $25&amp;7) of page bit7($25), plus that page's
        /// attribute byte $3C0+8c+a — the h half of it ($33/$CC masks merge the two halves
        /// across the two passes). Measured on the original buffers: every scroll frame's NT
        /// delta is exactly this band (8 tiles in 57 % of the changed frames) and no other
        /// attribute byte changes in the frame.
        /// The room the band reads from is the grid byte at <c>gridIndex</c>: $E703 does
        /// <c>LDY $23 / JSR $EB27</c> and $EB27 fetches <c>($32),Y</c> (room id) then scales
        /// it by 64 for the metatile chunk. $23 is the loader's linear cell index (row stride
        /// $2E), so the source cell follows the cursor chain — never scrollX plus page — while
        /// bit7 of the cursor only picks the destination page.
        /// </summary>
        public void StreamBand(byte cursor, int gridIndex, bool writeVram = true)
        {
            int page = (cursor >> 7) & 1;
            int bandRow = cursor & 7;
            int attrCol = (cursor >> 4) & 7;
            int halfCol = (cursor >> 3) & 1;
            byte roomId = (uint)gridIndex < (uint)_world.Grid.Length ? _world.Grid[gridIndex] : (byte)0;
            if (roomId != 0 && FinalArenaTiles && _world.SetBank != 4) SelectFinalArenaTiles();
            if (roomId != 0 && TryGetRoom(gridIndex,
                                          out byte[] tiles, out byte[] meta, out byte[] attrs))
                RefreshBandTable(bandRow, attrCol, tiles, meta, attrs);
            var nt = _ppu.NametableRam;
            int baseNt = page * 0x400;
            int inRoomCol = 4 * attrCol + 2 * halfCol;
            for (int k = 0; k < 4; k++)
            {
                int row = bandRow * 4 + k;
                if (row >= 30 || !writeVram) continue;   // the clocked loader flushes at $C12D
                nt[baseNt + row * 32 + inRoomCol] = _bandTable[2 * halfCol + 4 * k];
                nt[baseNt + row * 32 + inRoomCol + 1] = _bandTable[2 * halfCol + 4 * k + 1];
            }
            // $11 carries TL(bits 0-1)+BL(bits 4-5) and $12 TR+BR; each pass merges its own
            // half of the attribute byte at $3C0 + 8·bandRow + attrCol ($33 / $CC masks).
            int attrIndex = baseNt + 0x3C0 + bandRow * 8 + attrCol;
            int mask = halfCol == 0 ? 0x33 : 0xCC;
            int value = halfCol == 0 ? _bandPalettes[0] | (_bandPalettes[2] << 4)
                                     : (_bandPalettes[1] << 2) | (_bandPalettes[3] << 6);
            if (writeVram) nt[attrIndex] = (byte)((nt[attrIndex] & ~mask) | value);
            if (writeVram) StoreBandCollision(cursor);
            NativeBandQueued?.Invoke(this, cursor, gridIndex);
        }

        internal void StoreBandCollision(byte cursor)
        {
            int column = (cursor >> 3) & 15;
            int index = (cursor & 0x80) | ((cursor & 7) << 4) | column;
            _collisionWindow[index] = _bandCollision[column & 1];
        }

        // Empty rooms skip $EA36. Their bands use the values the sprite walk left in $11/$12.
        internal void StoreBandScratch(int halfColumn, byte value) => _bandCollision[halfColumn] = value;

        internal byte StreamedTypeAt(int worldX, int worldY)
        {
            int index = ((worldX >> 1) & 0x80) | ((worldY >> 1) & 0x70) | ((worldX >> 4) & 15);
            int shift = (worldY & 0x10) >> 2;
            return (byte)((_collisionWindow[index] >> shift) & 15);
        }

        internal byte ActorTypeAt(int worldX, int worldY, bool streamedCollision)
        {
            // $EC91 reads the live or restored page, including the edges a boss has cleared.
            // Standalone map queries can also operate on a decoded room before streaming starts.
            return NativeBandQueued != null || _restoredCollisionWindow || streamedCollision
                ? StreamedTypeAt(worldX, worldY) : TypeAt(worldX, worldY);
        }

        internal System.ReadOnlySpan<byte> CollisionWindow => _collisionWindow;

        internal byte ReadWrappedProbe(byte index, byte quadrant, out bool shiftHigh)
        {
            byte mask = _decoder.ProbeMask(quadrant);
            shiftHigh = mask == 0;
            byte cell = _collisionWindow[index];
            return (byte)(shiftHigh ? cell >> 4 : cell & mask);
        }

        public void RestoreCollisionState(System.ReadOnlySpan<byte> ram)
        {
            RestoreCollisionWindow(ram.Slice(0x600, 256));
            ProbeAddress.Quadrant = ram[4];
            ProbeAddress.Cell = ram[5];
            ProbeAddress.Y = (ushort)(ram[7] | ram[8] << 8);
        }

        internal void SelectFinalArenaTiles()
        {
            StreamingPlayer.TilesetBank = 4;
            if (_world.SetBank == 4) return;
            ApplyTilesetBank(4);
        }

        /// <summary>Restore the streamed $0600 page when resuming a captured frame.</summary>
        public void RestoreCollisionWindow(System.ReadOnlySpan<byte> page)
        {
            if (page.Length != _collisionWindow.Length)
                throw new System.ArgumentException("Expected a 256-byte collision page.", nameof(page));
            page.CopyTo(_collisionWindow);
            _restoredCollisionWindow = true;
        }

        internal void ClearArenaEdges(bool oddPage = false) // bank 1 $B454/$B487
        {
            int first = oddPage ? 0x80 : 0;
            for (int band = first; band < first + 0x80; band += 16)
                _collisionWindow[band] = _collisionWindow[band + 15] = 0;
        }

        internal void RestoreLoaderBand(System.ReadOnlySpan<byte> tiles) => tiles.CopyTo(_bandTable);

        /// <summary>One physical $0140,X store in the clocked $EA5F quadrant loop.
        /// $EB0B maps q=0..3 to Y=0,2,8,10; the four stores write +0,+1,+4,+5.
        /// A room-0 pass never reaches these PCs and therefore retains the previous block.</summary>
        public int StreamBandStore(byte cursor, int gridIndex, int quadrant, ushort pc)
        {
            byte roomId = (uint)gridIndex < (uint)_world.Grid.Length ? _world.Grid[gridIndex] : (byte)0;
            if (roomId == 0 || (uint)quadrant > 3) return -1;
            if (!TryGetRoom(gridIndex,
                    out byte[] tiles, out _, out _))
                throw new System.NotSupportedException("Loader band store room unavailable");
            int destination = (quadrant & 2) * 4 + (quadrant & 1) * 2;
            destination += pc switch
            {
                0xEAA8 => 0,
                0xEAAE => 1,
                0xEAB4 => 4,
                0xEABA => 5,
                _ => throw new System.ArgumentOutOfRangeException(nameof(pc))
            };
            int source = ((cursor & 7) * 4 + destination / 4) * 32
                + ((cursor >> 4) & 7) * 4 + destination % 4;
            _bandTable[destination] = tiles[source];
            return destination;
        }

        /// <summary>$E7C6 row service: paint the 32-tile row <paramref name="ntRow"/> from
        /// the room at <paramref name="gridIndex"/> into nametable page <paramref name="page"/>,
        /// plus the attribute nibbles selected by $EA16. With a clocked queue, update the
        /// CPU collision and macro state here and let $C119 publish the descriptors.
        /// A zero room reuses the four tiles already in the selected row of $0140.</summary>
        public void PaintRow(int ntRow, int gridIndex, int page, int serviceMode = 8, bool writeVram = true)
        {
            if ((uint)ntRow >= 30u) return;                   // $E7C6 wraps at 30; status rows stay untouched
            if ((uint)gridIndex >= (uint)_world.Grid.Length) return;
            byte roomId = _world.Grid[gridIndex];
            if (roomId == 0)
            {
                NativeRowQueued?.Invoke(this, ntRow, gridIndex, page);
                for (int col = 0; col < 8; col++)
                    StoreRowCollision(page, ntRow, col, serviceMode);
                PaintRowEdge(ntRow, gridIndex, page, writeVram);
                return;
            }
            if (!TryGetRoom(gridIndex, out byte[] tiles, out byte[] meta, out byte[] attrs))
                return;
            var nt = _ppu.NametableRam;
            int baseNt = (page & 1) * 0x400;
            int dst = baseNt + ntRow * 32;
            int src = ntRow * 32;
            if (writeVram) System.Array.Copy(tiles, src, nt, dst, 32);
            int attrRow = ntRow >> 2;
            int attrMask = _decoder.RowPaletteMask(serviceMode, ntRow);
            for (int attrCol = 0; attrCol < 8; attrCol++)
            {
                if (writeVram && attrMask != 0)
                {
                    int value = 0;
                    for (int q = 0; q < 4; q++)
                    {
                        int mrow = attrRow * 2 + (q >> 1);
                        int mcol = attrCol * 2 + (q & 1);
                        value |= (attrs[meta[mrow * 16 + mcol]] & 3) << (q * 2);
                    }
                    int index = baseNt + 0x3C0 + attrRow * 8 + attrCol;
                    nt[index] = (byte)((nt[index] & ~attrMask) | (value & attrMask));
                }
                if (attrCol == 7) RefreshBandTable(attrRow, attrCol, tiles, meta, attrs);
                else ReadBandCollision(attrRow, attrCol, meta, attrs);
                StoreRowCollision(page, ntRow, attrCol, serviceMode);
            }
            PaintRowEdge(ntRow, gridIndex, page, writeVram);
            NativeRowQueued?.Invoke(this, ntRow, gridIndex, page);
        }

        private void PaintRowEdge(int ntRow, int gridIndex, int page, bool writeVram)
        {
            bool right = page != _world.RowWidth - 1;
            int neighbor = (gridIndex + (right ? 1 : -1)) & 0xFF;
            if (GridByte(neighbor) == 0)
            {
                if (page == 0 || !right) return;
                right = false;
                neighbor = (gridIndex - 1) & 0xFF;
                if (GridByte(neighbor) == 0) return;
            }
            if (!TryGetRoom(neighbor, out byte[] tiles, out byte[] meta, out byte[] attrs)) return;
            int attributeColumn = right ? 0 : 7;
            RefreshBandTable(ntRow >> 2, attributeColumn, tiles, meta, attrs);
            int index = (((page & 1) ^ 1) << 7) | ((ntRow >> 2) << 4) | (attributeColumn << 1);
            _collisionWindow[index] = _bandCollision[0];
            _collisionWindow[index + 1] = _bandCollision[1];
            if (!writeVram) return;
            int baseNt = ((page & 1) ^ 1) * 0x400;
            int destinationColumn = right ? 0 : 30;
            int sourceColumn = right ? 0 : 2;
            int blockRow = (ntRow & 3) * 4;
            _ppu.NametableRam[baseNt + ntRow * 32 + destinationColumn] = _bandTable[blockRow + sourceColumn];
            _ppu.NametableRam[baseNt + ntRow * 32 + destinationColumn + 1] = _bandTable[blockRow + sourceColumn + 1];
            _ppu.NametableRam[baseNt + 0x3C0 + (ntRow >> 2) * 8 + attributeColumn] =
                (byte)(_bandPalettes[0] | (_bandPalettes[1] << 2) | (_bandPalettes[2] << 4) | (_bandPalettes[3] << 6));
        }

        /// <summary>$EA36/$EA5F: the macro at chunk slot 8·bandRow + attrCol of the room the
        /// cursor points at, expanded into the row-major 4×4 tile block and its palettes.
        /// $EAC4 clears the two lower palettes for bandRow 7, whose rows 30/31 are the status
        /// bar, so only the top half of that attribute byte survives.</summary>
        private void RefreshBandTable(int bandRow, int attrCol, byte[] tiles, byte[] meta, byte[] attrs)
        {
            for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                    _bandTable[row * 4 + col] = tiles[(bandRow * 4 + row) * 32 + attrCol * 4 + col];
            for (int q = 0; q < 4; q++)
            {
                int mrow = bandRow * 2 + (q >> 1);
                int mcol = attrCol * 2 + (q & 1);
                _bandPalettes[q] = (byte)(attrs[meta[mrow * 16 + mcol]] & 3);
            }
            ReadBandCollision(bandRow, attrCol, meta, attrs);
        }

        private void ReadBandCollision(int bandRow, int column, byte[] meta, byte[] attributes)
        {
            int top = bandRow * 32 + column * 2;
            for (int half = 0; half < 2; half++)
            {
                int lower = bandRow == 7 ? 0 : attributes[meta[top + 16 + half]] & 0xF0;
                _bandCollision[half] = (byte)((attributes[meta[top + half]] >> 4) | lower);
            }
        }

        private void StoreRowCollision(int page, int row, int column, int serviceMode)
        {
            // $EA16 selects the rows that update attributes and collision nibbles.
            int phase = row & 3;
            if (serviceMode != 8 && (phase & 1) == (serviceMode >> 2)) return;
            int mask = phase < 2 ? 0x0F : 0xF0;
            int index = ((page & 1) << 7) | ((row >> 2) << 4) | (column << 1);
            for (int half = 0; half < 2; half++)
            {
                _bandCollision[half] &= (byte)mask;
                _collisionWindow[index + half] = (byte)((_collisionWindow[index + half] & ~mask) | _bandCollision[half]);
            }
        }

        private void StreamColumn(int worldTileCol, int sourceRow, int page)
        {
            int inRoomCol = worldTileCol & 31;            // 32 tile columns per 256px cell
            int col = worldTileCol >> 5;
            if ((uint)col >= (uint)GridWidth || !TryGetRoom(_gridOffset + sourceRow * GridWidth + col,
                    out byte[] tiles, out byte[] meta, out byte[] attrs)) return;
            var nt = _ppu.NametableRam;
            int baseNt = page * 0x400;
            int ringCol = inRoomCol;
            for (int row = 0; row < 30; row++)
            {
                nt[baseNt + row * 32 + ringCol] = tiles[row * 32 + inRoomCol];
            }
            // Attributes: the 2-bit palette per 16px cell, packed per NES quadrant.
            for (int mrow = 0; mrow < 15; mrow++)
                WriteAttrQuadrant(nt, baseNt, meta, attrs, mrow, inRoomCol >> 1);
        }

        private (byte[] tiles, byte[] meta, byte[] attrs, byte[] types) DecodeRoom(byte roomId)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                var tiles = new byte[1024];
                var types = new byte[256];
                _decoder.Decode(_world, roomId, new byte[64], tiles, types);
                room = (tiles, (byte[])_decoder.MetaGrid.Clone(), (byte[])_decoder.TypeBytes.Clone(), types);
                _rooms.Add(roomId, room);
            }
            return room;
        }

        private bool TryGetRoom(int gridIndex, out byte[] tiles, out byte[] meta, out byte[] attrs)
        {
            tiles = meta = attrs = null;
            if ((uint)gridIndex >= (uint)_world.Grid.Length) return false;
            (tiles, meta, attrs, _) = DecodeRoom(_world.Grid[gridIndex]);
            return true;
        }

        /// <summary>One 2-bit attribute quadrant: the palette of the 16px metatile at
        /// (mrow, mcol) merged into its byte at $3C0 + (mrow&gt;&gt;1)·8 + (mcol&gt;&gt;1).</summary>
        private static void WriteAttrQuadrant(byte[] nt, int baseNt, byte[] meta, byte[] attrs, int mrow, int mcol)
        {
            int metaIndex = meta[mrow * 16 + mcol];
            int attrByteIndex = baseNt + 0x3C0 + (mrow >> 1) * 8 + (mcol >> 1);
            int shift = ((mrow & 1) << 2) | ((mcol & 1) << 1);
            byte pal = (byte)(attrs[metaIndex] & 3);
            nt[attrByteIndex] = (byte)((nt[attrByteIndex] & ~(3 << shift)) | (pal << shift));
        }

        /// <summary>Level script byte ($34 flag table) for the player's cell column ($DAFD feed).</summary>
        public byte FlagAtPlayer(PlayerCore player)
        {
            return FlagByte(player.CellIndex);
        }

        /// <summary>
        /// $EBE8 index math ($EC05-$EC14 columns, $EC72-$EC90 rows, $ECA9 nibble mask):
        /// the $0600 window is 8 bands x 16 columns x 2 nibbles, addressed by the LOW BYTE
        /// of the position with bit7 of the index = X-hi bit0. The band is Y&gt;&gt;5 and the
        /// nibble is bit4 of Y ($EC83 PLA restores the un-shifted Y&gt;&gt;2, so $EC84/$EC85
        /// isolate Y bit4, not bit3) — i.e. the tile row is exactly Y&gt;&gt;4. The bit4 of X
        /// also enters the mask index, but $ECA9 = 0F 0F 00 00 makes it redundant.
        /// </summary>
        public byte TypeAt(int worldX, int worldY)
        {
            int cell = (worldX >> 8) & 0xFFFF;
            if ((uint)cell >= (uint)_world.RowWidth) return 0;
            int row = (worldY & 0xFF) >> 4;
            int worldRow = (worldY >> 8) & 0xFF;
            int gridIndex = _gridOffset + worldRow * GridWidth + cell;
            if ((uint)gridIndex >= (uint)_world.Grid.Length) return 0;
            return DecodeRoom(_world.Grid[gridIndex]).types[row * 16 + ((worldX & 0xFF) >> 4)];
        }
    }
}
