namespace Darkwing.Core
{
    public sealed partial class DarkwingGame
    {
        public byte NmiCounter;
        public void RestoreResidentWorld(byte id)
        { _worldId = id; Player.WorldId = Player.AreaId = id; }
        public void LoadClearFlightPalette()
        {
            for (int i=0;i<16;i++) _paletteSrc[16+i]=_palMirror[16+i]=Bank2[0x1A9C+i];
            _palDirty=0xFF;
        }
        public byte ClearScoreDigit(int index)
        { EnsurePauseBlock(); return index<5 ? Player.ScoreDigits[index] : _pauseBlock[2+index*2]; }
        private int _sectionFadeStage;
        private byte _sectionRequested;

        public void InitializeNewGamePanel()
        {
            // $C820/$C92A copy the status template after the first world loader returns.
            EnsurePauseBlock();
            for(int i=0;i<_pauseBlock.Length;i++) _pauseBlock[i]=Bank7[0x936+i];
            Player.ScoreUnits=0; Player.ScoreLifeState=0;
            Player.EnergyColLeft=Bank7[0x958]; Player.EnergyColRight=Bank7[0x95A];
            Player.ContinueCount=Player.WeaponActive=Player.WeaponSelected=Player.PendingMissionFlag=0;
        }

        private void ToggleSpecialWeapon()
        {
            var p = Player;
            PlaySfx(0x1B);
            p.GasToggle ^= 1;
            if (p.GasToggle != 0)
            {
                p.WeaponActive = p.WeaponSelected; p.GasActive++;
                p.CommitSavedGasMeter();
            }
            else if (p.GasActive == 1)
            {
                p.GasEnergyLo = p.ActiveGasEnergyLo; p.GasEnergyHi = p.ActiveGasEnergyHi;
                if (p.WeaponSelected == 2)
                    // $CAE7-$CAFB releases active Thunder bolts into their fall.
                    // It writes only slots 2/3's state; slot 4 and inactive slots stay intact.
                    for (int i=2;i<=3;i++)
                        if (Objects.Slots[i].Active) Objects.Slots[i].StateLow=0x83;
                p.WeaponActive = p.GasActive = p.ActiveGasEnergyHi = p.ActiveGasEnergyLo = 0;
            }
        }

        internal void BeginSectionTransition(byte sectionId)
        {
            // $CA6B runs once at the current scroll before $CA6E consumes $5B.
            // This also runs when the bonus instructions return to the mission loop.
            SpawnAtCurrentScroll();
            // $E388 saves X across the resident $C248 fade before writing any descriptor.
            _sectionRequested = sectionId;
            _sectionFadeStage = 1;
            PublishToOamOnce();
            if (_clockNmi && Clock.Stage == MissionClock.Phase.Body && PhysicalFrames != null)
            {
                int prefix = MeasureSectionFadeEntryPrefix(out string prefixUnsupported);
                if (prefix < 0) throw new System.NotSupportedException("Section fade entry prefix: " + prefixUnsupported
                    + $"; state={Player.State:X2} mission={Player.PendingMissionFlag:X2} input={_nmiInputHookCycles} head={LastMissionHeadCycles} scroll={Player.LastScrollServiceCycles} spawn={Objects.LastPlacementSpawnCycles}; {Player.PlayerDispatchTimingUnsupported}");
                var entryWork = ResetResidentTiming.MeasureSectionFadeEntry(prefix, _paletteSrc);
                Clock.CommitResidentBody(_nmiInputHookCycles, entryWork, PhysicalFrames.PollNmiThreshold);
            }
            BeginResidentFade(false);
        }
        private void SeedHudSlot()
        {
            Hud.Reset();
            RestoreHudSlot();
        }
        private void RestoreHudSlot()
        {
            Hud.Refresh(Player);   // Publish the part table before $E451 yields to the section fade.
            var s = Objects.Slots[1];
            s.Active = true; s.StateLow = s.Flags = 0x80;
            EnemyBehaviors.SetAnim(s, 0x1B);
            s.Behavior = s.BehaviorParam = 0;
            s.X = (ushort)((Player.X & 0xFF00) | 0x18);
            s.Y = (ushort)((Player.Y & 0xFF00) | 0x1C);
        }
        public void ClearObjectPages()
        {
            // $C838 clears the complete $0400-$05FF pages, including inactive-slot leftovers.
            for (int i = 0; i < Objects.Slots.Length; i++) Objects.Slots[i] = new ObjectSystem.Slot();
            Player.X = Player.Y = 0; Player.XFrac = Player.YFrac = 0;
            Player.XVelInt = Player.XVelFrac = Player.YVelFrac = Player.Flags = 0;
            Player.YVelInt = 0;
        }
        public void BeginPowerOn()
        {
            WorldRunning = TitleScreen = MapScreen = EndingScreen = false;
            Player.BonusReturnSection = Player.PendingMissionFlag = 0;
            System.Array.Clear(Player.BonusHudParts, 0, Player.BonusHudParts.Length);
            Player.X = Player.Y = 0;
            Player.XVelInt = Player.XVelFrac = Player.Flags = Player.FacingRight = 0;
            Player.ScrollYRow = Player.RowStride = 0;
            Player.GravityFrac = 0;
            Player.LevelActive = 0;
            Ppu.WriteRegister(0x2000, 0);
            Ppu.WriteRegister(0x2001, 0);
            Ppu.Chr0Bank = 0; Ppu.Chr1Bank = 0x10;
            if (Oam != null) Oam.HudActive = false;
            Text.DeferWrites = true;
        }

        public void ResetMemoryAndVideo()
        {
            ResetPowerOnMemory();
            ResetPowerOnVideo();
        }

        internal void ResetPowerOnMemory()
        {
            TileMap = null;
            // $FE26-$FE3F clear RAM; $FE69/$FE72/$FE7B hide OAM and fill both NTs.
            for (int i = 0; i < Objects.Slots.Length; i++)
            {
                var s = Objects.Slots[i];
                s.Active = false; s.StateLow = s.Flags = s.AnimNumber = s.Behavior = 0;
                s.X = s.Y = 0;
            }
            _nmiMaskRequest = 0x1E;
        }

        internal void ResetPowerOnVideo()
        {
            for (int i = 0; i < 256; i++) Ppu.Oam[i] = (byte)(i % 4 == 0 ? 0xF8 : 0);
            Oam.ResetShadow();
            FillVramPages(0x20, 1, 0); FillVramPages(0x24, 1, 0);
        }

        public void BeginResidentFade(bool fadeIn)
        {
            _fadeLevel = fadeIn ? (byte)0x40 : (byte)0;
            _fadeDelta = fadeIn ? (byte)0xF0 : (byte)0x10;
            _fadeExitAt50 = !fadeIn; _fadeFrame = 0;
            StepFade();
        }
        public bool TickResidentFade() => StepFade();

        public void LoadCopyrightScreen()
        {
            RenderOff();
            ClearObjectRamAndScroll();
            FrameParity = 0;
            FillVramPages(0x20, 0, 0);
            RunBank2Task(0);
            for (int i = 0; i < 16; i++)
                _paletteSrc[i] = _palMirror[i] = Bank2[0xD15 + i];
            Player.ChrLatch1 = 0x99;
            SetPaletteUploadFlag(0x99);
            RenderOn();
        }

        private int _sceneLoadStage;
        public int SceneLoadStage => _sceneLoadStage;
        private bool _residentWorldStaging;
        private bool _worldPlacementsReady;
        private bool _sceneLoadStreaming, _loaderExited;
        private System.Collections.Generic.IEnumerator<LevelTileMap.StagingTimingStep> _loaderInstructions;
        private LevelTileMap.StagingTimingStep _loaderInstruction;
        private bool _loaderInstructionReady;
        private int _loaderFlushIndex, _loaderPayloadIndex, _loaderVramAddress;
        private int _loaderBandQuadrant;
        private readonly System.Collections.Generic.List<LevelTileMap.StagingTimingStep> _loaderTimeline = new();
        private int[] _loaderCandidateInstructions;
        private readonly System.Collections.Generic.Queue<(int Position, int Address, byte Value)> _loaderWrites = new();
        private readonly byte[] _loaderSampleBand = new byte[16], _loaderRunningBand = new byte[16];
        private byte _loaderSampleCursor, _loaderSampleCell, _loaderRunningCursor, _loaderRunningCell;
        private bool _loaderSampleExposed;
        public byte LoaderBankSwitchDepth { get; private set; }
        public byte LoaderDeferredAudio { get; private set; }
        public int LastLoaderDeferredAudioCycles { get; private set; }
        public System.Action<ushort,long,int> LoaderInstructionObserver;
        public ushort LoaderNextInstructionPc => _loaderInstructionReady ? _loaderInstruction.Pc : (ushort)(_loaderExited ? 0xDE93 : 0xDE86);
        internal bool DeferLoaderNmiAudio()
        {
            if (!_sceneLoadStreaming || LoaderBankSwitchDepth == 0) return false;
            LoaderDeferredAudio++;
            return LoaderDeferredAudio != 0;
        }

        /// <summary>True once the $DE86 loop reached $0F and the $DDCB yield is due.</summary>
        public bool LoaderExited => _loaderExited;

        /// <summary>$DD5D-$DE86 with the staging loop left to the caller. The reset clock
        /// streams the loop pass by pass, so the prelude must not paint the first bands.</summary>
        public void BeginSceneLoadStreaming(RoomDecoder decoder, byte worldId)
        {
            _worldDecoder = decoder; _worldId = worldId;
            WorldPrelude(false);
            _sceneLoadStage = 0;
            PrepareSceneLoadStreaming();
        }

        /// <summary>$E3EA has already executed the section prelude. Only the inline loop is
        /// prepared here; unlike a world load there is no $DD5D prelude or $DDCB completion.</summary>
        public void BeginSectionLoadStreaming() => PrepareSceneLoadStreaming();

        private void PrepareSceneLoadStreaming()
        {
            _sceneLoadStreaming = true;
            _loaderExited = false;
            _loaderInstructions?.Dispose(); _loaderInstructions = null; _loaderInstructionReady = false;
            LoaderBankSwitchDepth = LoaderDeferredAudio = 0;
            _loaderTimeline.Clear();
            _loaderWrites.Clear();
            _loaderSampleExposed = false;
            TileMap.NativeQueueBandTiles.CopyTo(_loaderSampleBand);
            _loaderSampleCursor = Player.StageCursor;
            _loaderSampleCell = Player.CellIndexNext;
            _loaderCandidateInstructions = SectionClock?.Active == true ? new int[SectionClock.Candidates] : null;
        }

        /// <summary>Leaves the $DE86 loop to the caller's yield when the clock could not stream it.</summary>
        public void FallbackSceneLoad()
        {
            PublishLoaderWrites(int.MaxValue);
            _sceneLoadStreaming = false;
            _sceneLoadStage = 0;
        }

        private void ApplyLoaderInstruction(ushort pc)
        {
            switch (pc)
            {
                case 0xFF59: LoaderBankSwitchDepth++; break;
                case 0xFF70: LoaderBankSwitchDepth=0; break;
                case 0xFFAB: LoaderDeferredAudio=0; break;
                case 0xEA4C: TileMap.SelectFinalArenaTiles(); break;
                case 0xEA53: _loaderBandQuadrant=3; break;
                case 0xEAA8:
                case 0xEAAE:
                case 0xEAB4:
                case 0xEABA:
                    int tile = TileMap.StreamBandStore(Player.StageCursor,Player.CellIndexNext,_loaderBandQuadrant,pc);
                    if (tile >= 0 && _loaderCandidateInstructions != null)
                        _loaderWrites.Enqueue((_loaderTimeline.Count + 1, 0x140 + tile, TileMap.NativeQueueBandTiles[tile]));
                    break;
                case 0xEABF: _loaderBandQuadrant--; break;
                // Both returns from $EA36 reach $E70B. A zero room reuses $0140
                // for the next band and still queues the writes to its nametable.
                case 0xE70B: TileMap.StreamBand(Player.StageCursor,Player.CellIndexNext,false); break;
                case 0xE782: TileMap.StoreBandCollision(Player.StageCursor); break;
                case 0xE790:
                    Player.StageCursor = (byte)(Player.StageCursor + Player.StageStep);
                    if (_loaderCandidateInstructions != null) _loaderWrites.Enqueue((_loaderTimeline.Count + 1, 0x25, Player.StageCursor));
                    break;
                case 0xE79F:
                    Player.CellIndexNext = (byte)(Player.CellIndexNext + Player.StageStep);
                    if (_loaderCandidateInstructions != null) _loaderWrites.Enqueue((_loaderTimeline.Count + 1, 0x23, Player.CellIndexNext));
                    break;
                case 0xC115: _loaderFlushIndex=0; break;
                case 0xC124:
                    _loaderVramAddress=(NativeVram.Bytes[_loaderFlushIndex]<<8)|NativeVram.Bytes[_loaderFlushIndex+1];
                    _loaderPayloadIndex=_loaderFlushIndex+3;
                    break;
                case 0xC12D:
                    byte value = NativeVram.Bytes[_loaderPayloadIndex++];
                    if (_loaderCandidateInstructions == null) Ppu.WriteVram(_loaderVramAddress, value);
                    else _loaderWrites.Enqueue((_loaderTimeline.Count + 1, _loaderVramAddress, value));
                    _loaderVramAddress++;
                    break;
                case 0xC137: _loaderFlushIndex=_loaderPayloadIndex; break;
            }
        }

        /// <summary>Execute one new instruction at the frontier of the common loader stream.
        /// Replayed candidates use the recorded step and never repeat these semantic writes.</summary>
        private LevelTileMap.StagingTimingStep TakeLoaderInstruction(long observerCycle, int remainingBudget)
        {
            if (_loaderInstructions == null)
            {
                bool last = (byte)(Player.StageCursor + Player.StageStep) == Player.StageTarget;
                _loaderInstructions = TileMap.StagingPassInstructions(Player.StageCursor,Player.CellIndexNext,
                    Player.StageStep,Player.StageBoundary,last,()=>LoaderDeferredAudio!=0).GetEnumerator();
                // $0140 is populated by the individual quadrant stores below. The
                // queue is decoded at $EAD6; physical NT writes remain at $C12D.
            }
            if (!_loaderInstructionReady)
            {
                if (!_loaderInstructions.MoveNext()) throw new System.InvalidOperationException("Loader lacks a pending instruction");
                _loaderInstruction = _loaderInstructions.Current;
                _loaderInstructionReady = true;
            }
            ushort pc = _loaderInstruction.Pc;
            int cycles = _loaderInstruction.Cycles;
            if (cycles < 0)
            {
                DrainAudioQueue();
                if (!NmiAudioTimingSupported) throw new System.NotSupportedException("Deferred loader audio price");
                cycles = LastNmiAudioServiceCycles - NmiTiming.RestoreBankAndReturnCycles;
                LastLoaderDeferredAudioCycles=cycles;
                if (cycles > remainingBudget) throw new System.NotSupportedException("NMI inside deferred loader audio");
            }
            LoaderInstructionObserver?.Invoke(pc,observerCycle,cycles);
            ApplyLoaderInstruction(pc);
            _loaderInstructionReady=false;
            if (_loaderInstructions.MoveNext())
            { _loaderInstruction=_loaderInstructions.Current;_loaderInstructionReady=true; }
            else
            {
                _loaderInstructions.Dispose();_loaderInstructions=null;
                if(Player.StageCursor==Player.StageTarget) _loaderExited=true;
            }
            return new LevelTileMap.StagingTimingStep(pc,cycles);
        }

        /// <summary>Advance native loader instructions to the next NMI acceptance
        /// boundary. A crossing instruction completes; the NMI resumes its next PC.
        /// Physical writes occur at C12D and the cursor/cell stores stay separate.</summary>
        public int StreamSceneLoad(int budgetCycles, bool cReferencePolling = false)
        {
            if (!_sceneLoadStreaming) throw new System.InvalidOperationException("Reset loader is not streaming");
            if (budgetCycles < 0) throw new System.ArgumentOutOfRangeException(nameof(budgetCycles));
            int used = 0;
            bool cReferenceAccepted = false;
            while ((used < budgetCycles || (cReferencePolling && !cReferenceAccepted)) && !_loaderExited)
            {
                long streamCycle = SectionClock?.Active == true ? SectionClock.StreamCycle : Flow.ResetClock.StreamCycle;
                var instruction = TakeLoaderInstruction(streamCycle+used,budgetCycles-used);
                used += instruction.Cycles;
                bool controlFlow = CReferenceControlFlow(instruction.Pc);
                if (cReferencePolling && used >= budgetCycles && controlFlow) cReferenceAccepted = true;
            }
            return used;
        }

        /// <summary>Each candidate advances to its own next NMI boundary. The first execution of an
        /// instruction extends the common semantic frontier; lagging candidates only replay its cycles.
        /// SectionLoadClock owns each candidate's bank/deferred state and NMI service price.</summary>
        private void StreamSectionLoadCandidates()
        {
            if (_loaderCandidateInstructions == null
                || _loaderCandidateInstructions.Length != SectionClock.Candidates)
                throw new System.InvalidOperationException("Section candidate cursors were not initialized");
            long threshold = PhysicalFrames.PollNmiThreshold;
            bool cReference = PhysicalFrames.CReferencePolling;
            int commonPosition = int.MaxValue;
            for (int candidate = 0; candidate < _loaderCandidateInstructions.Length; candidate++)
            {
                int sampledPosition = _loaderCandidateInstructions[candidate];
                while (SectionClock.Active && SectionClock.CandidateCycle(candidate) < threshold)
                {
                    int position = _loaderCandidateInstructions[candidate];
                    if (position == _loaderTimeline.Count && _loaderExited) break;
                    LevelTileMap.StagingTimingStep instruction;
                    if (position < _loaderTimeline.Count) instruction = _loaderTimeline[position];
                    else
                    {
                        long remaining = threshold - SectionClock.CandidateCycle(candidate);
                        instruction = TakeLoaderInstruction(SectionClock.CandidateCycle(candidate),
                            remaining > int.MaxValue ? int.MaxValue : (int)remaining);
                        _loaderTimeline.Add(instruction);
                    }
                    _loaderCandidateInstructions[candidate]++;
                    ushort nextPc = _loaderCandidateInstructions[candidate] < _loaderTimeline.Count
                        ? _loaderTimeline[_loaderCandidateInstructions[candidate]].Pc : LoaderNextInstructionPc;
                    SectionClock.AdvanceCandidate(candidate,instruction.Cycles,nextPc,instruction.Pc);
                    if (cReference || SectionClock.CandidateCycle(candidate) < PhysicalFrames.InputSampleCycle)
                        sampledPosition = _loaderCandidateInstructions[candidate];
                    if (SectionClock.CandidateCycle(candidate) >= threshold
                        && (!cReference || CReferenceControlFlow(instruction.Pc))) break;
                }
                commonPosition = System.Math.Min(commonPosition, sampledPosition);
            }
            PublishLoaderWrites(commonPosition);
            if (!_loaderExited)
            {
                TileMap.NativeQueueBandTiles.CopyTo(_loaderRunningBand);
                _loaderRunningCursor = Player.StageCursor;
                _loaderRunningCell = Player.CellIndexNext;
                TileMap.RestoreLoaderBand(_loaderSampleBand);
                Player.StageCursor = _loaderSampleCursor;
                Player.CellIndexNext = _loaderSampleCell;
                _loaderSampleExposed = true;
            }
        }

        // Input is sampled before the interrupt. On the next frame the CPU resumes from
        // the instruction boundary, including stores completed after that sample.
        private void ResumeLoaderAfterInput()
        {
            if (!_loaderSampleExposed) return;
            TileMap.RestoreLoaderBand(_loaderRunningBand);
            Player.StageCursor = _loaderRunningCursor;
            Player.CellIndexNext = _loaderRunningCell;
            _loaderSampleExposed = false;
        }

        private void PublishLoaderWrites(int position)
        {
            while (_loaderWrites.Count != 0 && _loaderWrites.Peek().Position <= position)
            {
                var write = _loaderWrites.Dequeue();
                if (write.Address == 0x25) _loaderSampleCursor = write.Value;
                else if (write.Address == 0x23) _loaderSampleCell = write.Value;
                else if (write.Address < 0x150) _loaderSampleBand[write.Address - 0x140] = write.Value;
                else Ppu.WriteVram(write.Address, write.Value);
            }
        }

        private bool SectionCandidatesAtExit()
        {
            if (!_loaderExited) return false;
            for (int candidate = 0; candidate < _loaderCandidateInstructions.Length; candidate++)
                if (_loaderCandidateInstructions[candidate] != _loaderTimeline.Count)
                {
                    SectionClock.StopCandidateSplit("Section NMI split inside loader completion at "
                        + LoaderNextInstructionPc.ToString("X4"));
                    return false;
                }
            return true;
        }

        /// <summary>CONTROL set of the C static recompiler/interpreter: NMI is polled after
        /// branches, JMP/JSR/RTS/RTI/BRK. Section placement executes in bank 4.</summary>
        private bool CReferenceControlFlow(ushort pc)
        {
            byte opcode = pc >= 0xC000 ? Bank7[pc - 0xC000] : Bank4[pc - 0x8000];
            switch (opcode)
            {
                case 0x10: case 0x30: case 0x50: case 0x70:
                case 0x90: case 0xB0: case 0xD0: case 0xF0:
                case 0x20: case 0x4C: case 0x6C: case 0x60: case 0x40: case 0x00:
                    return true;
                default: return false;
            }
        }

        /// <summary>After $DDCB: the next frame's spawn runs through the existing
        /// $DDCE/$DE00/$DE03 path.</summary>
        public void FinishSceneLoadStream()
        {
            _sceneLoadStreaming = false;
            _sceneLoadStage = 3;
        }

        /// <summary>$DEA4 returns to $E3ED, not to the world loader's $DDCB/$DDCE path.</summary>
        public void FinishSectionLoadStream() => _sceneLoadStreaming = false;

        /// <summary>Run the resident sprite walk once, using bank 4 for the $C25F arena fade.</summary>
        public void ResidentWalk(bool useBank4Tables = false)
        {
            FrameParity++;
            Oam.RunFrame(FrameParity, useBank4Tables);
        }

        public void SyncScenePlayer()
        {
            var s = Objects.Slots[0];
            Player.X = s.X; Player.Y = s.Y; Player.Flags = s.Flags;
        }

        public void SeedIntroFlight()
        {
            var s = Objects.Slots[0];
            EnemyBehaviors.SetAnim(s, 0x2C);
            s.Active = true; s.StateLow = 0x80; s.Flags = 0xD0;
            s.X = 0x80; s.Y = 0; s.YVelFrac = 0xAB; s.YVelInt = -1;
            Player.GravityFrac = 0x40;
            SyncScenePlayer();
        }

        public void StepIntroFlight()
        {
            var s = Objects.Slots[0];
            EnemyBehaviors.IntegrateYSub(s);
            EnemyBehaviors.ApplyGravity(s, Player.GravityFrac);
            SyncScenePlayer();
            ResidentWalk();
        }

        public void BeginIntroPanel9000Settle()
        {
            Objects.Slots[0].YVelInt = 2;
            Objects.Slots[0].YVelFrac = 0;
        }

        public bool StepIntroPanel9000Settle()
        {
            var reference = Objects.Slots[0];
            EnemyBehaviors.IntegrateYRideSlot(reference);
            int distance = (reference.Y & 0xFF) - Player.ScrollY;
            if (distance < 0) distance -= 0x10;
            Player.ScrollSceneDown((byte)distance);
            return Player.ScrollYRow == 1 && Player.ScrollY == 0;
        }

        public void StepIntroEntryFlight()
        {
            EnemyBehaviors.IntegrateXNeg(Objects.Slots[0]);
            SyncScenePlayer();
            Player.HorizontalScroll(TileMap.GridByte, TileMap.FlagByte);
            if ((Player.ScrollX >> 8) == 1 && (Player.ScrollX & 0xFF) < 0x91)
                EnemyBehaviors.IntegrateXPos(Objects.Slots[1]);
            ResidentWalk();
            TileMap.CameraY = Player.ScrollY;
        }

        public void LoadIntroAttractTitle()
        {
            RunBank2Task(1);
            for (int index = 0; index < 16; index++)
            {
                _paletteSrc[index] = _palMirror[index] = 0x0F;
                _paletteSrc[16 + index] = _palMirror[16 + index] = Bank2[0xD77 + index];
            }
            RequestSceneGraphics(0x9F, 0x99, 0x99);
            var logo = Objects.Slots[0];
            EnemyBehaviors.SetAnim(logo, 0xAC);
            logo.Active = true; logo.StateLow = 0x80;
            logo.X = 0xC8; logo.Y = 0x9B;
            logo.XVelInt = 1; logo.XVelFrac = 0xB3;
            TitleSlot(1, 0xBC, 0, 0xDC);
            Objects.Slots[1].Flags = 0xA4;
            Objects.Slots[1].XVelInt = 1; Objects.Slots[1].XVelFrac = 0;
            Player.StateTimer = 0xB4;
            RenderOn();
            SyncScenePlayer();
        }

        public void RevealIntroAttractBackground()
        {
            var palette = new byte[16];
            Sections.ReadBgPaletteByIndex(0x0D, palette);
            SetPaletteSource(palette, 0);
            SetPaletteUploadFlag(0xFF);
        }
        public void BeginSceneLoad(RoomDecoder decoder, byte worldId)
        {
            _worldPlacementsReady = false;
            if (PhysicalFrames != null && Flow?.AwaitingWorldLoad == true && LastSectionEntryCycles.Length != 0)
            {
                var prelude = ResetResidentTiming.MeasureStaging(decoder.GetWorld(worldId), AudioLastId != 0, AudioQueueCanEnqueue);
                SectionClock = new SectionLoadClock(PhysicalFrames);
                if (SectionClock.Begin(LastSectionEntryCycles, prelude))
                {
                    ResetPlacementContinuation();
                    BeginSceneLoadStreaming(decoder, worldId);
                    _residentWorldStaging = true;
                    StreamSectionStage(worldLoad: true);
                    return;
                }
            }
            _worldDecoder = decoder; _worldId = worldId;
            WorldPrelude();
            _sceneLoadStage = 0;
            _residentWorldStaging = true;
        }

        public bool TickSceneLoad()
        {
            if (_sceneLoadStage == 0)
            {
                if (_residentWorldStaging && _sceneLoadStreaming && SectionClock?.Active == true)
                {
                    StreamSectionStage(worldLoad: true);
                    return false;
                }
                if (!Player.StageSectionPass()) return false;
                _residentWorldStaging = false;
                _sceneLoadStage = 3;
                return false; // $DDCB JSR $FF06, before $DDCE reseeds slot 0
            }
            if (_sceneLoadStage == 3)
            {
                TileMap.CameraY = Player.ScrollY;
                WorldSpawn(_worldPlacementsReady);
                _worldPlacementsReady = false;
                Player.EntryFreezeFrames = 0;
                _sceneLoadStage = 1;
                return false;
            }
            if (_sceneLoadStage == 1) // $DE03 JSR $FF06, then $C254 walk and $C270
            {
                FrameParity++;
                Oam.PublishToOam(); Oam.RunFrame(FrameParity);
                BeginResidentFade(true);
                _sceneLoadStage = 2;
                return false;
            }
            return TickResidentFade();
        }
    }
}
