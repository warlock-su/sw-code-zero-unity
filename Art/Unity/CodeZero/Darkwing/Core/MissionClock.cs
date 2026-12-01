using System;
using System.Collections.Generic;

namespace Darkwing.Core
{
    /// <summary>
    /// Scheduler time of the ordinary mission pass ($CAE2 body → $CABB engine → RNG → $FF17 yield).
    /// The clock keeps every admissible physical history as one candidate: the CPU cycle of its last
    /// committed yield ($FF19 boundary) on the cycle axis of <see cref="PhysicalFrameClock"/>. At a
    /// semantic boundary (the first ordinary pass after an untimed loader/resident stretch) the set is
    /// the whole idle inventory: every commit position whose next NMI still finds slot 0 Waiting.
    /// Native prices then move each candidate through the NMI service, the $FE92 scan and the body;
    /// the scan's $90 rescan and the OAM DMA parity merge candidates, so the set collapses without a
    /// seed. Before the $FF17 store the pass is still Running. The NMI publishes once $CADD has
    /// cleared $9A. In either case RTI resumes the same pass without another input poll.
    /// Whenever two candidates disagree on the observable outcome, or a price
    /// is unknown, the clock stops visibly instead of choosing one; the caller keeps its untimed path.
    /// </summary>
    public sealed class MissionClock
    {
        public enum Phase { Off, Waiting, Nmi, Body, Running, Unsupported, InputSample }
        public enum TailResult { None, Committed, Busy, Unbusy, Split }

        /// <summary>FF19..FE91 instruction starts before the first $FE92 scan.</summary>
        private static readonly int[] StartupStarts = { 0, 2, 4, 6, 10, 13, 15 };
        public const int StartupCycles = 17;
        public const int FeA8ToFecfCycles = 42;
        public const int EntryCycles = FrameScheduler.NmiEntryCycles;
        public const int BlockedPublicationCycles = 27;
        public const int BankGateCycles = 36;

        private List<long> _commits = new List<long>();
        private readonly List<long> _bodyStarts = new List<long>();
        private readonly List<long> _tailStarts = new List<long>();
        private readonly HashSet<long> _oddYieldHandlers = new HashSet<long>();
        private int _pubEven, _pubOdd;
        private bool _cReferencePolling;
        private long _threshold;
        private long _interruptedTailCycles;

        public Phase Stage { get; private set; } = Phase.Off;
        public string Unsupported { get; private set; }
        public long UnsupportedPoll { get; private set; } = -1;
        public int Candidates => Stage == Phase.Running || Stage == Phase.InputSample ? _tailStarts.Count
            : Stage == Phase.Body ? _bodyStarts.Count : _commits.Count;
        public int Anchors { get; private set; }
        public int TimedPasses { get; private set; }
        public int RunningPasses { get; private set; }
        public int Refusals { get; private set; }
        public int OutcomeSplits { get; private set; }
        public TailResult LastOutcome { get; private set; }
        public long Poll { get; private set; }
        public long MinDeadline { get; private set; }
        public long MaxDeadline { get; private set; }
        public long FirstCommit => _commits.Count == 0 ? -1 : _commits[0];
        public long LastCommit => _commits.Count == 0 ? -1 : _commits[_commits.Count - 1];
        public long InterruptedTailCycles => _interruptedTailCycles;
        public long AcceptMin { get; private set; } = -1;
        public long AcceptMax { get; private set; } = -1;
        public int AcceptCount { get; private set; }

        /// <summary>An untimed stretch began (loader, resident, pause, death…): forget the timeline;
        /// the next ordinary pass anchors with the full idle inventory again.</summary>
        public void Drop()
        {
            if (Stage == Phase.Running || Stage == Phase.InputSample) throw new InvalidOperationException("An unfinished pass cannot be dropped");
            if (Stage == Phase.Unsupported) return;
            Stage = Phase.Off;
            _commits.Clear(); _bodyStarts.Clear(); _tailStarts.Clear();
        }

        /// <summary>Leave a recorded refusal; the next ordinary pass anchors again.</summary>
        public void ClearRefusal()
        {
            if (Stage != Phase.Unsupported) return;
            Stage = Phase.Off;
        }

        private bool Refuse(string reason)
        {
            Refusals++;
            Unsupported = reason;
            UnsupportedPoll = Poll;
            Stage = Phase.Unsupported;
            _commits.Clear(); _bodyStarts.Clear(); _tailStarts.Clear();
            return false;
        }

        /// <summary>Explicit comparator fixture only: anchor the preceding $FF19 from an instruction
        /// trace when the replay deliberately dropped its earlier resident timeline. No game path calls
        /// this; it isolates the following loader from an independently unresolved scheduler phase.</summary>
        public void AnchorForResearch(long commit)
        {
            if (Stage == Phase.Running || Stage == Phase.InputSample) throw new InvalidOperationException("Cannot anchor an unfinished pass");
            _commits.Clear(); _commits.Add(commit);
            _bodyStarts.Clear(); _tailStarts.Clear();
            Stage = Phase.Waiting;
        }

        /// <summary>NMI of a poll whose previous pass committed. Without a timeline the full idle
        /// inventory is admitted: commits c with c−4 &lt; T (the $FF17 store done) down to one whole
        /// startup+scan period before T; every earlier commit reaches one of these scan positions.</summary>
        public bool BeginNmi(long poll, long threshold, int publicationEven, int publicationOdd, bool cReferencePolling = false)
        {
            Poll = poll;
            LastOutcome = TailResult.None;
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Off && Stage != Phase.Waiting) throw new InvalidOperationException("Mission clock NMI out of order: " + Stage);
            if (publicationEven < 0 || publicationOdd < 0) return Refuse("NMI publication price unsupported");
            _threshold = threshold;
            _cReferencePolling = cReferencePolling;
            _pubEven = publicationEven; _pubOdd = publicationOdd;
            if (Stage == Phase.Off)
            {
                _commits.Clear();
                for (long commit = threshold - StartupCycles - FrameScheduler.IdleScanCycles - 8; commit <= threshold + 3; commit++)
                    _commits.Add(commit);
                Anchors++;
            }
            foreach (long commit in _commits)
                if (commit - 4 >= threshold) return Refuse("Pass candidate still Running at its NMI");
            Stage = Phase.Nmi;
            return true;
        }

        /// <summary>After the drain/tick: each candidate's service ($C000…RTI) and its $FE92 dispatch.
        /// The DMA parity follows each candidate's own handler cycle.</summary>
        public bool CompleteNmi(int timerCycles, int audioCycles)
        {
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Nmi) throw new InvalidOperationException("No mission NMI entered");
            if (audioCycles < 0) return Refuse("NMI audio price unsupported");
            _bodyStarts.Clear();
            var accepts = new SortedSet<long>();
            foreach (long commit in _commits)
            {
                long accept = Accept(commit, _threshold, out int position, _cReferencePolling);
                accepts.Add(accept);
                long handler = accept + EntryCycles;
                int publication = (handler & 1) == 0 ? _pubEven : _pubOdd;
                long resume = handler + publication + timerCycles + BankGateCycles + audioCycles;
                _bodyStarts.Add(resume + DispatchCycles(position) + FeA8ToFecfCycles);
            }
            AcceptCount = accepts.Count;
            AcceptMin = accepts.Count == 0 ? -1 : accepts.Min;
            AcceptMax = accepts.Count == 0 ? -1 : accepts.Max;
            Stage = Phase.Body;
            return true;
        }

        /// <summary>Resume after RTI at an exact instruction boundary through the scheduler's
        /// slot-0 input continuation. Multiple commits can share that PC; a different entry
        /// cycle is ambiguous and must not be selected arbitrarily.</summary>
        public bool TryGetInputDispatch(long accept, int inputHookCycles, out int cycles)
        {
            cycles = -1;
            if (Stage != Phase.Body || inputHookCycles < 0) return false;
            foreach (long commit in _commits)
            {
                long candidate = Accept(commit, _threshold, out int position, _cReferencePolling);
                if (candidate != accept) continue;
                int current = DispatchCycles(position) + FeA8ToFecfCycles
                    + InputTiming.ResumeCallCycles + inputHookCycles + InputTiming.ResumeEpilogueCycles;
                if (cycles >= 0 && cycles != current) { cycles = -1; return false; }
                cycles = current;
            }
            return cycles >= 0;
        }

        /// <summary>Every distinct $E38D entry cycle after the current NMI and input continuation.
        /// Unlike <see cref="TryGetInputDispatch"/>, commits sharing an accept cycle need not share a
        /// scheduler position: their individual body starts already include that position's dispatch.</summary>
        public long[] GetInputDispatchEntries(int inputHookCycles)
        {
            if (Stage != Phase.Body || inputHookCycles < 0) return Array.Empty<long>();
            var entries = new SortedSet<long>();
            int continuation = InputTiming.ResumeCallCycles + inputHookCycles + InputTiming.ResumeEpilogueCycles;
            foreach (long start in _bodyStarts) entries.Add(start + continuation);
            var result = new long[entries.Count];
            entries.CopyTo(result);
            return result;
        }

        /// <summary>A resident fade-out resumes through the same $FECF/$C162 dispatch, then
        /// commits at $C251 instead of entering $CABB. Preserve every candidate commit: the next
        /// NMI's scheduler scan is what selects the eventual section-loader continuation.</summary>
        public bool CommitResidentBody(int inputHookCycles, in ResetResidentTiming.BodyWork work, long nextThreshold)
        {
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Body) throw new InvalidOperationException("No dispatched resident body");
            if (inputHookCycles < 0 || work.Cycles < 0) return Refuse("Resident body price unsupported");
            if (!work.Commits) return Refuse("Resident body does not commit its yield");
            int input = InputTiming.ResumeCallCycles + inputHookCycles + InputTiming.ResumeEpilogueCycles;
            return CommitYieldBody(input + work.Cycles, nextThreshold);
        }

        // $FECF through the $FF17 store. The next scheduler scan continues from each actual
        // $FF19 boundary, including yields inside the mission-card animation and its wait.
        internal bool CommitYieldBody(int bodyCycles, long nextThreshold)
        {
            if (Stage != Phase.Body) throw new InvalidOperationException("No dispatched body");
            if (bodyCycles < 0) return Refuse("Yield body price unsupported");
            var next = new SortedSet<long>();
            foreach (long start in _bodyStarts)
            {
                long commit = start + bodyCycles;
                if (commit - 4 >= nextThreshold) return Refuse("Resident body crosses its next NMI");
                next.Add(commit);
            }
            if (next.Count == 0) return Refuse("No resident body candidates");
            _commits = new List<long>(next);
            _bodyStarts.Clear(); _tailStarts.Clear();
            Stage = Phase.Waiting;
            return true;
        }

        // Inline drawing and loading resume directly at RTI. Their running slot
        // already paid the input hook before entering the interrupted work.
        internal bool CommitAfterInlineWork(long[] starts, int cycles, long nextThreshold)
        {
            if (Stage != Phase.Off || starts.Length == 0) return false;
            _bodyStarts.AddRange(starts);
            Stage = Phase.Body;
            return CommitYieldBody(cycles, nextThreshold);
        }

        /// <summary>$FECF → $CABB is executed atomically, so every candidate must reach the engine
        /// before the next NMI. Returns the earliest engine deadline (cycles from $CABB).</summary>
        public bool BeginTail(int fecfToCabb, long nextThreshold, out long deadline)
        {
            deadline = long.MaxValue;
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Body) throw new InvalidOperationException("No dispatched mission body");
            if (fecfToCabb < 0) return Refuse("Body prefix price unsupported");
            _tailStarts.Clear();
            long minDeadline = long.MaxValue, maxDeadline = long.MinValue;
            foreach (long start in _bodyStarts)
            {
                long cabb = start + fecfToCabb;
                if (cabb > nextThreshold) return Refuse("NMI inside the non-resumable body prefix");
                _tailStarts.Add(cabb);
                minDeadline = Math.Min(minDeadline, nextThreshold - cabb);
                maxDeadline = Math.Max(maxDeadline, nextThreshold - cabb);
            }
            _threshold = nextThreshold;
            MinDeadline = minDeadline;
            MaxDeadline = maxDeadline;
            deadline = minDeadline;
            return true;
        }

        // The physical input callback observes memory before interrupt acceptance. Only completed
        // instructions common to every remaining timeline are visible at that sampling point.
        internal bool SampleTail(MissionPassContinuation tail, PhysicalFrameClock frames)
        {
            if (frames.CReferencePolling) return CompleteTail(tail);
            tail.AdvanceBeforeInput(MinDeadline - (_threshold - frames.InputSampleCycle));
            if (!tail.Active) return CompleteTail(tail);
            Stage = Phase.InputSample;
            return true;
        }

        /// <summary>Advance to each candidate's interrupted instruction. All candidates must agree
        /// whether to publish and whether to dispatch another body. During the yield, the parity of
        /// each actual handler entry selects its OAM DMA cost.</summary>
        public bool CompleteTail(MissionPassContinuation tail)
        {
            if (tail == null) throw new ArgumentNullException(nameof(tail));
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Body && Stage != Phase.InputSample) throw new InvalidOperationException("No mission tail");
            var deadlines = new SortedSet<long>();
            foreach (long start in _tailStarts) deadlines.Add(_threshold - start);
            _oddYieldHandlers.Clear();
            TailResult outcome = TailResult.None;
            foreach (long deadline in deadlines)
            {
                if (deadline < 0) return Refuse("NMI service exceeds next frame");
                tail.AdvanceTo((int)Math.Min(deadline, int.MaxValue));
                TailResult current = !tail.Active ? TailResult.Committed : tail.Busy ? TailResult.Busy : TailResult.Unbusy;
                long start = _threshold - deadline;
                if (current == TailResult.Unbusy && ((start + tail.Cycles + EntryCycles) & 1) != 0)
                    _oddYieldHandlers.Add(start);
                if (outcome == TailResult.None) outcome = current;
                else if (outcome != current)
                {
                    LastOutcome = TailResult.Split;
                    OutcomeSplits++;
                    return Refuse("Candidates disagree on the tail outcome");
                }
            }
            LastOutcome = outcome;
            if (outcome == TailResult.Committed) { Commit(_tailStarts, tail.Cycles); return true; }
            if (outcome == TailResult.None) return Refuse("No mission tail candidates");
            _interruptedTailCycles = tail.Cycles;
            Stage = Phase.Running;
            RunningPasses++;
            return true;
        }

        /// <summary>Service the NMI that interrupted this pass and resume on its own timeline.</summary>
        public bool ContinueNmi(long poll, int timerCycles, int audioCycles, long nextThreshold, out long deadline,
            int publicationEven = -1, int publicationOdd = -1)
        {
            Poll = poll;
            deadline = long.MaxValue;
            if (Stage == Phase.Unsupported) return false;
            if (Stage != Phase.Running) throw new InvalidOperationException("No Running mission pass");
            if (audioCycles < 0) return Refuse("NMI audio price unsupported");
            bool publishes = LastOutcome == TailResult.Unbusy;
            if (publishes && (publicationEven < 0 || publicationOdd < 0)) return Refuse("Yield NMI publication price unsupported");
            long service = EntryCycles + timerCycles + BankGateCycles + audioCycles;
            long maxDeadline = long.MinValue;
            for (int index = 0; index < _tailStarts.Count; index++)
            {
                long start = _tailStarts[index];
                int publication = publishes ? (_oddYieldHandlers.Contains(start) ? publicationOdd : publicationEven)
                    : BlockedPublicationCycles;
                _tailStarts[index] = start + service + publication;
                deadline = Math.Min(deadline, nextThreshold - _tailStarts[index]);
                maxDeadline = Math.Max(maxDeadline, nextThreshold - _tailStarts[index]);
            }
            _threshold = nextThreshold;
            Stage = Phase.Body;
            MinDeadline = deadline;
            MaxDeadline = maxDeadline;
            return true;
        }

        private void Commit(List<long> tailStarts, long cycles)
        {
            var next = new SortedSet<long>();
            foreach (long start in tailStarts) next.Add(start + cycles);
            _commits = new List<long>(next);
            _bodyStarts.Clear(); _tailStarts.Clear();
            Stage = Phase.Waiting;
            TimedPasses++;
        }

        /// <summary>First instruction start ≥ <paramref name="threshold"/> after a yield committed at
        /// <paramref name="commit"/>: the FF19..FE91 startup, then the 93-cycle $FE92 scan.
        /// In explicit C-reference mode, accept only the resume PCs reached after its control-flow polls.</summary>
        public static long Accept(long commit, long threshold, out int position, bool cReferencePolling = false)
        {
            if (cReferencePolling) return AcceptCReference(commit, threshold, out position);
            foreach (int start in StartupStarts)
                if (commit + start >= threshold) { position = -1 - start; return commit + start; }
            long scan = commit + StartupCycles;
            if (threshold > scan) scan += (threshold - scan) / FrameScheduler.IdleScanCycles * FrameScheduler.IdleScanCycles;
            while (true)
            {
                foreach (int start in FrameScheduler.ScanInstructionStarts)
                    if (scan + start >= threshold) { position = start; return scan + start; }
                scan += FrameScheduler.IdleScanCycles;
            }
        }

        // Waiting slot 0 plus three free slots: FE9C→FE9E, the three taken FEA3→FE98,
        // the final FEA3→FEA5, and FEA5→FE92. The C recompiler polls after each control
        // instruction, not at the ordinary loads/stores between them.
        private static readonly int[] CReferenceScanAccepts = { 0, 15, 28, 36, 49, 57, 70, 78, 90 };
        private static long AcceptCReference(long commit, long threshold, out int position)
        {
            // FF1E JMP FE8F and FE91 JMP FE92 complete at these resume boundaries.
            if (commit + 13 >= threshold) { position = -14; return commit + 13; }
            long scan = commit + StartupCycles;
            if (threshold > scan) scan += (threshold - scan) / FrameScheduler.IdleScanCycles * FrameScheduler.IdleScanCycles;
            while (true)
            {
                foreach (int start in CReferenceScanAccepts)
                    if (scan + start >= threshold) { position = start; return scan + start; }
                scan += FrameScheduler.IdleScanCycles;
            }
        }

        /// <summary>Resume point → the $FEA8 that launches slot 0 with $90 cleared: a startup accept
        /// reaches $FE92 first; a scan accept before $FE94 keeps the pass, $FE96/$FE98 see the NMI's
        /// $90 at $FEAA and rescan, later positions finish the scan and wrap.</summary>
        public static int DispatchCycles(int position)
        {
            if (position < 0) return StartupCycles - (-1 - position) + 16;
            if (position == 0 || position == 2) return 16 - position;
            if (position == 5 || position == 7) return 38 - position;
            return 109 - position;
        }
    }
}
