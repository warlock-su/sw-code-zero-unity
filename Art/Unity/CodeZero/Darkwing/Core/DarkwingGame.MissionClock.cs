using System;

namespace Darkwing.Core
{
    public sealed partial class DarkwingGame
    {
        /// <summary>Scheduler time of the ordinary mission pass; see <see cref="MissionClock"/>.</summary>
        public MissionClock Clock { get; } = new MissionClock();

        /// <summary>Research seams only (null in every host): replace a native price that is still
        /// unsupported, to exercise the clock past it in a diagnostic run. (poll, native) → price.</summary>
        public Func<long, int, int> DiagnosticBodyPrefix, DiagnosticNmiAudio;
        /// <summary>Research seam: (poll, handler parity, native) → publication price.</summary>
        public Func<long, int, int, int> DiagnosticPublication;
        /// <summary>Comparator-only (poll → measured preceding $FF19); never set by the Player.</summary>
        public Func<long, long?> DiagnosticYieldCommit;

        public int LastClockBodyPrefixCycles { get; private set; } = -1;
        public int LastClockCardBodyCycles { get; private set; } = -1;
        public string LastClockBodyPrefixUnsupported { get; private set; }

        private bool _clockNmi;
        private bool _resumedVictoryWait;
        private bool _clockArenaFade;
        private int _sectionReturnCycles = -1;
        private bool _clockTail;
        private int _nmiPublicationEven = -1, _nmiPublicationOdd = -1;
        public int LastClockPublicationEven => _nmiPublicationEven;
        public int LastClockPublicationOdd => _nmiPublicationOdd;
        public int LastClockTimerCycles => NmiTiming.ProcessTimerCycles(WaitingSlot0, TimerOne);

        /// <summary>Resume after the NMI that enters $E38D through the preceding $C251 yield.
        /// It deliberately excludes the ordinary input dispatch, which that continuation skips.</summary>
        public long LastNmiResumeCycle { get; private set; } = -1;
        /// <summary>Reached $E38D after the resumed scheduler/input continuation, not merely RTI.
        /// The scalar remains -1 when several distinct physical histories are still admissible.</summary>
        public long LastSectionEntryCycle { get; private set; } = -1;
        public long[] LastSectionEntryCycles { get; private set; } = Array.Empty<long>();
        private int _nmiInputHookCycles = -1;
        public SectionLoadClock SectionClock { get; private set; }

        private int ResidentMaskStore(out bool rendering, out int publication)
        {
            rendering = _sceneLoadStage == 3;
            publication = -1;
            if (PhysicalFrames?.CanSkipDot != true || ResidentProcess == null ||
                (!rendering && Flow?.ResumesAtRenderOff != true)) return -1;
            // Read the publication flags before BeginNmi consumes them. Odd/even DMA costs
            // differ by one cycle, so their maximum also bounds an unanchored scheduler.
            if (!TryMeasureNativeNmiPublication(0, 0, 0, 0, out int even, out _) ||
                !TryMeasureNativeNmiPublication(1, 0, 0, 0, out int odd, out _)) return -1;
            publication = Math.Max(even, odd);
            return rendering ? ResetResidentTiming.MeasureLoaderSpawn(_worldId).RenderOnAtCycles : 6 + 14;
        }

        private bool ResidentStoreBeforePreRender(int offset, int publication)
        {
            if (!NmiAudioTimingSupported) return false;
            long latestHook;
            var reset = Flow?.ResetClock;
            if (reset?.Stage == ResetProcessClock.Phase.Body)
                latestHook = reset.ResumeCycle;
            else
            {
                // A committed slot can resume at any instruction of the $FE92 scan.
                // Take an upper bound across its actual interrupt/dispatch pairs.
                long threshold = PhysicalFrames.NmiThreshold;
                latestHook = threshold;
                for (long commit = threshold - MissionClock.StartupCycles - FrameScheduler.IdleScanCycles - 8;
                    commit <= threshold + 3; commit++)
                {
                    long accept = MissionClock.Accept(commit, threshold, out int position);
                    latestHook = Math.Max(latestHook, accept + MissionClock.DispatchCycles(position));
                }
                latestHook += FrameScheduler.NmiEntryCycles + publication + LastClockTimerCycles +
                    MissionClock.BankGateCycles + LastNmiAudioServiceCycles + MissionClock.FeA8ToFecfCycles;
            }
            long store = latestHook + InputTiming.ResumeCallCycles + _nmiInputHookCycles +
                InputTiming.ResumeEpilogueCycles + offset;
            return store * PowerOnContinuation.CpuMasterTicks + PhysicalFrames.CpuOffset <= PhysicalFrames.PreRender339Master;
        }

        /// <summary>The bank-5 world pass may own the frame: mission flow, no resident, rendering
        /// published by this NMI. Section/reload/entry stretches still return before the tail.</summary>
        private bool ClockEligible => PhysicalFrames != null && WorldRunning && ResidentProcess == null
            && Flow != null && Flow.Stage == GameFlow.Phase.Mission && (Ppu.Ctrl & 0x80) != 0
            && _blankDepth == 0 && Oam != null && Bank7 != null;

        /// <summary>Before the publication consumes its latches: both DMA parities of this NMI.</summary>
        private void BeginClockNmi()
        {
            _clockNmi = false;
            _clockTail = false;
            LastNmiResumeCycle = LastSectionEntryCycle = -1;
            LastSectionEntryCycles = Array.Empty<long>();
            _nmiPublicationEven = _nmiPublicationOdd = -1;
            if (!ClockEligible && !(PhysicalFrames != null && (_clockArenaFade || Flow?.AwaitingWorldLoad == true || Flow?.AwaitingResidentDraw == true))) { Clock.Drop(); return; }
            // Keep the refusal visible, but let the next eligible pass admit the full idle set.
            Clock.ClearRefusal();
            long? measuredCommit = DiagnosticYieldCommit?.Invoke(PhysicalFrames.Ordinal);
            if (measuredCommit.HasValue) Clock.AnchorForResearch(measuredCommit.Value);
            MeasureClockPublication();
            _clockNmi = Clock.BeginNmi(PhysicalFrames.Ordinal, PhysicalFrames.PollNmiThreshold,
                _nmiPublicationEven, _nmiPublicationOdd, PhysicalFrames.CReferencePolling);
        }

        private void CommitCardYield(bool resuming)
        {
            if (!Player.IntroCardPhase || Player.CardPass?.Stage != CardPassContinuation.Phase.Committed) return;
            int cycles = -1;
            if (LastInputHookCycles >= 0 && Player.CardWaitRemaining > 0 && Player.LastCardContinuationCycles >= 0)
                cycles = LastCardResumeCycles;
            else if (LastInputHookCycles >= 0 && (resuming || LastMissionHeadCycles >= 0))
            {
                cycles = InputTiming.ResumeCallCycles + LastInputHookCycles + InputTiming.ResumeEpilogueCycles
                    + Player.CardPass.Cycles;
                // The first $D53F frame also runs $CAE2, JSR $CAFC, the state table and $D517-$D51C.
                if (!resuming) cycles += LastMissionHeadCycles + 6 + PlayerCore.StateDispatchCycles() + 4 + 2 + 3;
            }
            LastClockCardBodyCycles = cycles;
            if (Clock.Stage == MissionClock.Phase.Body) Clock.CommitYieldBody(cycles, PhysicalFrames.PollNmiThreshold);
        }

        internal void CommitWorldLoadYield()
        {
            if (Clock.Stage == MissionClock.Phase.Body)
                Clock.CommitResidentBody(_nmiInputHookCycles, ResetResidentTiming.MeasureLoaderYield(), PhysicalFrames.PollNmiThreshold);
        }

        internal void CommitMapFlight(int bodyCycles)
        {
            if (Clock.Stage != MissionClock.Phase.Body) return;
            Clock.CommitYieldBody(InputTiming.ResumeCallCycles + _nmiInputHookCycles + InputTiming.ResumeEpilogueCycles
                + bodyCycles, PhysicalFrames.PollNmiThreshold);
        }

        internal void CommitMapMissionFadeEntry(int world)
            => CommitMapFlight(ResetResidentTiming.MapMissionFadeEntry(world, _paletteSrc));

        internal void CommitEndingPanelDelay(int remaining)
            => CommitMapFlight(ResetResidentTiming.EndingPanelDelay(remaining, _paletteSrc));

        internal void CommitClearScoreDelay(int remaining)
            => CommitMapFlight(ResetResidentTiming.ClearScoreDelay(remaining, _paletteSrc));

        internal void CommitEndingSkip(bool second)
            => CommitMapFlight(ResetResidentTiming.EndingSkipText(second, _paletteSrc));

        internal bool TickResidentDrawFade()
        {
            if (Clock.Stage == MissionClock.Phase.Body)
            {
                var work = ResetResidentTiming.Measure(3, _fadeFrame, _fadeLevel, 0, _paletteSrc, Bank2, 0);
                Clock.CommitResidentBody(_nmiInputHookCycles, work, PhysicalFrames.PollNmiThreshold);
            }
            return TickResidentFade();
        }

        internal bool TickWorldLoadFade()
        {
            if (Clock.Stage == MissionClock.Phase.Body)
            {
                var work = ResetResidentTiming.Measure(6, _fadeFrame, _fadeLevel, Player.StateTimer,
                    _paletteSrc, Bank2, (byte)Oam.OamCursorBytes);
                Clock.CommitResidentBody(_nmiInputHookCycles, work, PhysicalFrames.PollNmiThreshold);
            }
            return TickResidentFade();
        }

        internal void CommitVictoryFadeEntry(bool finalMission = false)
        {
            if (Clock.Stage != MissionClock.Phase.Body) return;
            BeginMissionHeadTiming(MeasureSelectCycles(PressedP1));
            if (LastMissionHeadCycles < 0) return;
            var work = ResetResidentTiming.MeasureVictoryFadeEntry(LastMissionHeadCycles, _paletteSrc, finalMission);
            Clock.CommitResidentBody(_nmiInputHookCycles, work, PhysicalFrames.PollNmiThreshold);
        }

        private void MeasureClockPublication()
        {
            byte bracket = Player.VictoryWaitBlocksPublication ? (byte)1 : (byte)0;
            if (!TryMeasureNativeNmiPublication(0, bracket, 0, 0, out int even, out _)) even = -1;
            if (!TryMeasureNativeNmiPublication(1, bracket, 0, 0, out int odd, out _)) odd = -1;
            if (DiagnosticPublication != null)
            {
                even = DiagnosticPublication(PhysicalFrames.Ordinal, 0, even);
                odd = DiagnosticPublication(PhysicalFrames.Ordinal, 1, odd);
            }
            _nmiPublicationEven = even; _nmiPublicationOdd = odd;
        }

        private void CompleteClockNmi()
        {
            if (!_clockNmi) return;
            int audio = NmiAudioTimingSupported ? LastNmiAudioServiceCycles : -1;
            if (DiagnosticNmiAudio != null) audio = DiagnosticNmiAudio(PhysicalFrames.PreviousOrdinal, audio);
            int timers = NmiTiming.ProcessTimerCycles(WaitingSlot0, TimerOne);
            if (audio >= 0 && _nmiPublicationEven >= 0 && _nmiPublicationOdd >= 0)
            {
                Clock.CompleteNmi(timers, audio);
                // Preserve every physical history. Several accept/resume phases may reach different
                // $E38D cycles; SectionLoadClock advances that set without selecting a reference one.
                if (Clock.Stage != MissionClock.Phase.Body) return;
                LastSectionEntryCycles = Clock.GetInputDispatchEntries(_nmiInputHookCycles);
                if (LastSectionEntryCycles.Length == 1) LastSectionEntryCycle = LastSectionEntryCycles[0];
                if (Clock.AcceptCount != 1) return;
                long accept = Clock.AcceptMin;
                int publication = ((accept + FrameScheduler.NmiEntryCycles) & 1) == 0
                    ? _nmiPublicationEven : _nmiPublicationOdd;
                LastNmiResumeCycle = accept + FrameScheduler.NmiEntryCycles + publication + timers
                    + MissionClock.BankGateCycles + audio;
                return;
            }
            Clock.CompleteNmi(timers, audio);
        }

        private void BeginSectionClockNmi()
        {
            ResumeLoaderAfterInput();
            if (SectionClock?.Active != true) return;
            if (!TryMeasureNativeNmiPublication(0, 0, 0, 0, out int even, out _)) even = -1;
            if (!TryMeasureNativeNmiPublication(1, 0, 0, 0, out int odd, out _)) odd = -1;
            SectionClock.BeginNmi(even, odd);
        }

        private void CompleteSectionClockNmi()
        {
            if (SectionClock?.Active != true) return;
            SectionClock.CompleteNmi(NmiAudioTimingSupported ? LastNmiAudioServiceCycles : -1);
        }

        private static readonly byte[] WaitingSlot0 = { FrameScheduler.Waiting, 0, 0, 0 };
        private static readonly byte[] RunningSlot0 = { FrameScheduler.Running, 0, 0, 0 };
        private static readonly byte[] TimerOne = { 1, 0, 0, 0 };

        /// <summary>An NMI-dispatched frame that did not reach the ordinary tail (pause, death,
        /// door, card, loader…) is untimed: the next ordinary pass anchors again.</summary>
        private void EndClockFrame()
        {
            if (Clock.Stage == MissionClock.Phase.Nmi || Clock.Stage == MissionClock.Phase.Body) Clock.Drop();
        }

        /// <summary>$CAE2 → $CA6E on the pass that consumes $5B. The caller's resident commit
        /// supplies $FECF/$C162 separately; none of the ordinary $CA75…$CABB services runs.</summary>
        private int MeasureSectionFadeEntryPrefix(out string unsupported)
        {
            int[] parts =
            {
                LastMissionHeadCycles, Player.LastPlayerDispatchCycles,
                Player.LastScrollServiceCycles, Objects.LastPlacementSpawnCycles
            };
            string[] names = { "CAE2 head", "CAFC player", "DA70 scroll", "8090 spawn" };
            for (int index = 0; index < parts.Length; index++)
                if (parts[index] < 0) { unsupported = names[index]; return -1; }
            unsupported = null;
            return parts[0] + 6 + parts[1] + 3 + 3 + 3 + 3 + parts[2] + 6 + parts[3];
        }

        /// <summary>$FECF → $CABB of the ordinary pass from the native prices of this frame.</summary>
        private int MeasureClockBodyPrefix(out string unsupported)
        {
            unsupported = null;
            // The frame on which $D53F releases the intro card ($9600 exit → $D554-$D567 → RTS from
            // $CAFC into $CA43) does not enter $CAE2: neither the mission head nor the $CB41 state
            // table runs, so the released CardPassContinuation owns their span. Only that owner is
            // taken here - a hold frame (_cardWait > 1) never reaches this method, because
            // Player.IntroCardPhase routes it to Oam.RunFrame, and it stays untimed.
            bool cardRelease = Player.LastCardContinuationReleased;
            bool resumed = cardRelease || _resumedVictoryWait;
            int resumeWork = cardRelease ? Player.LastCardContinuationCycles : Player.LastPlayerDispatchCycles;
            int[] parts =
            {
                LastInputHookCycles, resumed ? resumeWork : LastMissionHeadCycles,
                resumed ? 0 : Player.LastPlayerDispatchCycles,
                Player.LastScrollServiceCycles, Objects.LastPlacementSpawnCycles, LastZoneServiceCycles,
                Enemies?.LastBank6ScriptCycles ?? -1, Enemies?.LastBank1ScriptCycles ?? -1
            };
            string[] names = { "C162 input hook", cardRelease ? "D554 card continuation" : "CAE2 head", "CAFC player", "DA70 scroll", "8090 spawn", "EDF1 zone", "bank6 script", "bank1 script" };
            for (int index = 0; index < parts.Length; index++)
                if (parts[index] < 0 && !(_sectionReturnCycles >= 0 && index >= 1 && index <= 4))
                { unsupported = names[index]; return -1; }
            if (!TryMeasurePaletteServiceCycles(0, 0, out int palette, out unsupported)) return -1;
            // $CA8F reads the live grid through ($32),Y. On return from an arena fade
            // the player has not dispatched yet and its cached probe cell is still empty.
            int tail = TileMap == null ? -1 : ActorTailTiming.MeasureEnvironmentTail(TileMap.GridByte(Player.CellIndex),
                TileMap.World.GridAddress, Player.CellIndex, 0, out unsupported);
            if (tail < 0) return -1;
            int zoneBranchCycles = LastZoneServiceCycles == 0 ? 3 : 2; // $CA77 BMI
            if (_sectionReturnCycles>=0) // $C2BF returns directly to $CA75.
                return 6+parts[0]+18+_sectionReturnCycles+3+zoneBranchCycles+parts[5]+palette
                    +6+parts[6]+2+6+55+parts[7]+tail;
            // FECF JSR → C162 hook → FED2..FED6 return, then CAE2…CABB in source order. The
            // common 6 + hook + 18 is counted once for either owner, so the card pass must not
            // reuse LastCardResumeCycles (that property already folds the common prefix in).
            return 6 + parts[0] + 18
                + parts[1] + (resumed ? 0 : 6 + parts[2]) + 3 + 3 + 3 + 3 + parts[3]
                + 6 + parts[4] + 3 + 3 + 3 + zoneBranchCycles + parts[5] + palette
                + 6 + parts[6] + 2 + 6 + 55 + parts[7] + tail;
        }

        /// <summary>$CABB onward. Returns true when the pass is left Running across the next NMI.</summary>
        private bool RunClockedTail()
        {
            _clockTail = true;
            if (!_clockNmi || Clock.Stage != MissionClock.Phase.Body) { MissionTail.Finish(); return false; }
            int prefix = MeasureClockBodyPrefix(out string reason);
            LastClockBodyPrefixCycles = prefix;
            LastClockBodyPrefixUnsupported = reason;
            if (DiagnosticBodyPrefix != null) prefix = DiagnosticBodyPrefix(PhysicalFrames.PreviousOrdinal, prefix);
            if (!Clock.BeginTail(prefix, PhysicalFrames.PollNmiThreshold, out long deadline))
            {
                MissionTail.Finish();
                return false;
            }
            if (!Clock.SampleTail(MissionTail, PhysicalFrames))
            {
                MissionTail.Finish();
                return false;
            }
            return Clock.Stage == MissionClock.Phase.Running || Clock.Stage == MissionClock.Phase.InputSample;
        }

        /// <summary>Between $CADD and $FF17 the PPU receives the completed frame, while slot 0 still
        /// resumes its yield after RTI. An interruption earlier in the pass keeps publication blocked.</summary>
        private void AdvanceRunningFrame()
        {
            if (MissionTail.Busy) _nmiPublicationEven = _nmiPublicationOdd = MissionClock.BlockedPublicationCycles;
            else MeasureClockPublication();
            BeginNmi();
            PhysicalFrames.CompleteFrame((Ppu.Mask & 0x18) != 0);
            int audio = NmiAudioTimingSupported ? LastNmiAudioServiceCycles : -1;
            if (DiagnosticNmiAudio != null) audio = DiagnosticNmiAudio(PhysicalFrames.PreviousOrdinal, audio);
            if (Clock.ContinueNmi(PhysicalFrames.PreviousOrdinal, NmiTiming.ProcessTimerCycles(RunningSlot0, TimerOne),
                audio, PhysicalFrames.PollNmiThreshold, out _, _nmiPublicationEven, _nmiPublicationOdd))
            {
                if (!Clock.SampleTail(MissionTail, PhysicalFrames)) MissionTail.Finish();
            }
            else MissionTail.Finish();
            if (MissionTail.Active && Clock.Stage != MissionClock.Phase.Running && Clock.Stage != MissionClock.Phase.InputSample) MissionTail.Finish();
            Player.Flags = Objects.Slots[0].Flags;
            Ppu.Render(Framebuffer);
            Frame++;
        }
    }
}
