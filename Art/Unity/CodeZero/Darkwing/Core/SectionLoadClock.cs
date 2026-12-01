using System;
using System.Collections.Generic;

namespace Darkwing.Core
{
    /// <summary>CPU ownership of the inline $E38D/$DE86 section loader. The preceding $C251
    /// yield returns through the scheduler and $FECF/$C162 before the measured $E38D entry.
    /// Slot 0 stays Running until the separate $E3ED JSR $FF06, so every NMI only advances
    /// the current instruction stream by its measured publication/timer/bank/audio service.
    /// Every admissible scheduler phase is retained; none is selected from a reference trace.
    /// Candidates may be interrupted at different PCs. DarkwingGame replays the already recorded
    /// common instruction stream for a lagging candidate without repeating its semantic writes.</summary>
    public sealed class SectionLoadClock
    {
        private readonly PhysicalFrameClock _frames;
        private static readonly byte[] RunningSlot0 = { FrameScheduler.Running, 0, 0, 0 };
        private static readonly byte[] TimerOne = { 1, 0, 0, 0 };
        private long[] _streamCycles = Array.Empty<long>();
        private int[] _publications = Array.Empty<int>();
        private bool[] _nmiReached = Array.Empty<bool>();
        private byte[] _switchDepths = Array.Empty<byte>();
        private byte[] _deferredAudio = Array.Empty<byte>();
        private bool[] _deferredTailPending = Array.Empty<bool>();

        public SectionLoadClock(PhysicalFrameClock frames)
        {
            _frames = frames ?? throw new ArgumentNullException(nameof(frames));
        }

        public bool Active { get; private set; }
        public string Unsupported { get; private set; }
        public long ResumeCycle { get; private set; } = -1;
        public long StreamCycle
        {
            get
            {
                if (_streamCycles.Length == 0) return 0;
                long minimum = _streamCycles[0];
                for (int index = 1; index < _streamCycles.Length; index++)
                    minimum = Math.Min(minimum, _streamCycles[index]);
                return minimum;
            }
        }
        public long StreamCycleMax
        {
            get
            {
                if (_streamCycles.Length == 0) return 0;
                long maximum = _streamCycles[0];
                for (int index = 1; index < _streamCycles.Length; index++)
                    maximum = Math.Max(maximum, _streamCycles[index]);
                return maximum;
            }
        }
        public int Candidates => _streamCycles.Length;
        public long CandidateCycle(int index) => _streamCycles[index];
        public bool CandidateReachedNmi(int index) => _nmiReached[index];
        public long CommitCycle { get; private set; } = -1;
        public ushort InterruptedPc { get; private set; }
        public int LastNmiServiceCycles { get; private set; } = -1;
        public int LastPublicationCycles { get; private set; } = -1;
        public int FramesStreamed { get; private set; }

        /// <summary>All candidate NMIs use one immediate audio evaluation. A candidate interrupted
        /// with F5!=0 and F6!=FF instead receives the exact deferred path's net 38-cycle premium:
        /// its NMI is 14+26 rather than 36+A, and $FF74…$FF76 costs A+34 more than the common path.
        /// No candidate is discarded and no audio tick is duplicated. The premium is folded into
        /// that NMI only until the common $FF76; an intervening NMI is explicitly unsupported.</summary>
        public bool CanonicalImmediateNmiAudio { get; private set; }

        public long BudgetCycles
        {
            get
            {
                if (!Active) return 0;
                long budget = _frames.PollNmiThreshold - StreamCycle;
                return budget > 0 ? budget : 0;
            }
        }

        public bool Begin(long resumeCycle, in ResetResidentTiming.BodyWork prelude) =>
            Begin(new[] { resumeCycle }, prelude);

        public bool Begin(IReadOnlyList<long> resumeCycles, in ResetResidentTiming.BodyWork prelude)
        {
            if (Active) throw new InvalidOperationException("Section loader is already streaming");
            if (resumeCycles == null) throw new ArgumentNullException(nameof(resumeCycles));
            if (resumeCycles.Count == 0 || prelude.Cycles < 0)
                return Refuse("Section NMI resume or prelude price unsupported");
            var streams = new SortedSet<long>();
            for (int index = 0; index < resumeCycles.Count; index++)
            {
                if (resumeCycles[index] < 0) return Refuse("Section NMI resume or prelude price unsupported");
                streams.Add(checked(resumeCycles[index] + prelude.Cycles));
            }
            ResumeCycle = streams.Count == 1 ? resumeCycles[0] : -1;
            _streamCycles = new List<long>(streams).ToArray();
            _switchDepths = new byte[_streamCycles.Length];
            _deferredAudio = new byte[_streamCycles.Length];
            _deferredTailPending = new bool[_streamCycles.Length];
            _nmiReached = new bool[_streamCycles.Length];
            CommitCycle = -1;
            FramesStreamed = 0;
            CanonicalImmediateNmiAudio = false;
            Unsupported = null;
            foreach (long stream in _streamCycles)
                if (stream >= _frames.PollNmiThreshold)
                    return Refuse("Section prelude needs an NMI continuation before $DE86");
            Active = true;
            return true;
        }

        /// <summary>Only candidates that reached the preceding instruction boundary accept this NMI.
        /// The others continue their interrupted stream in the body. Bank/audio state is tracked per
        /// candidate, so an interruption on opposite sides of $FF59/$FF70 does not force a choice.</summary>
        public bool BeginNmi(int publicationEven, int publicationOdd)
        {
            if (!Active) return false;
            CanonicalImmediateNmiAudio = false;
            long threshold = _frames.PollNmiThreshold;
            bool any = false;
            for (int index = 0; index < _streamCycles.Length; index++)
            {
                _nmiReached[index] = _streamCycles[index] >= threshold;
                if (!_nmiReached[index]) continue;
                any = true;
                if (_deferredTailPending[index])
                    return Refuse("Section NMI inside a canonical deferred-audio tail at poll=" + _frames.Ordinal);
                if (!_frames.CReferencePolling && _streamCycles[index] > threshold + 6)
                    return Refuse("Section loader lacks a reached NMI instruction boundary");
            }
            if (!any) return Refuse("Section loader has no candidate at its NMI boundary");
            if (publicationEven < 0 || publicationOdd < 0)
                return Refuse("Section NMI publication price unsupported");
            _publications = new int[_streamCycles.Length];
            bool same = true;
            int first = -1;
            for (int index = 0; index < _streamCycles.Length; index++)
            {
                if (!_nmiReached[index]) continue;
                _publications[index] = ((_streamCycles[index] + FrameScheduler.NmiEntryCycles) & 1) == 0
                    ? publicationEven : publicationOdd;
                if (first < 0) first = _publications[index];
                else if (_publications[index] != first) same = false;
            }
            LastPublicationCycles = same ? first : -1;
            CanonicalImmediateNmiAudio = true;
            return true;
        }

        public bool CompleteNmi(int audioServiceCycles)
        {
            if (!Active) return false;
            if (audioServiceCycles < 0) return Refuse("Section NMI audio price unsupported");
            int timers = NmiTiming.ProcessTimerCycles(RunningSlot0, TimerOne);
            bool same = true;
            int firstService = -1;
            for (int index = 0; index < _streamCycles.Length; index++)
            {
                if (!_nmiReached[index]) continue;
                byte depth = _switchDepths[index];
                byte deferred = _deferredAudio[index];
                int bank = NmiTiming.BankGateCycles(depth, deferred, out bool audioRuns);
                int audio = audioRuns ? audioServiceCycles : NmiTiming.ReturnWithoutBankRestoreCycles;
                long service = (long)FrameScheduler.NmiEntryCycles + _publications[index]
                    + timers + bank + audio;
                if (!audioRuns)
                {
                    // Deferred $FF74=3 + bank3 head 30 + (A−57) + tail 11 + restore 47
                    // + $FF74/$FF76=8, minus the common $FF74/$FF76=8: A+34 after this NMI.
                    service += (long)audioServiceCycles + 34;
                    _deferredTailPending[index] = true;
                }
                if (depth != 0) _deferredAudio[index] = unchecked((byte)(deferred + 1));
                if (service > int.MaxValue) return Refuse("Section NMI service exceeds its clock range");
                if (firstService < 0) firstService = (int)service;
                else if (firstService != (int)service) same = false;
                _streamCycles[index] += service;
            }
            LastNmiServiceCycles = same ? firstService : -1;
            FramesStreamed++;
            return true;
        }

        /// <summary>Advance one candidate along the common instruction history. Bank/deferred
        /// state changes on replay too, although the corresponding semantic write runs only once.</summary>
        public void AdvanceCandidate(int index, int cycles, ushort nextPc, ushort executedPc)
        {
            if (!Active) throw new InvalidOperationException("Section loader is not streaming");
            if ((uint)index >= (uint)_streamCycles.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if (cycles < 0) throw new ArgumentOutOfRangeException(nameof(cycles));
            long finish = checked(_streamCycles[index] + cycles);
            if (!_frames.CReferencePolling && finish > _frames.PollNmiThreshold + 6)
                throw new InvalidOperationException("Section loader crossed its next NMI edge: start="
                    + _streamCycles[index] + " cycles=" + cycles + " finish=" + finish + " threshold="
                    + _frames.PollNmiThreshold + " nextPc=" + nextPc.ToString("X4"));
            _streamCycles[index] = finish;
            switch (executedPc)
            {
                case 0xFF59: _switchDepths[index] = unchecked((byte)(_switchDepths[index] + 1)); break;
                case 0xFF70: _switchDepths[index] = 0; break;
                case 0xFFAB: _deferredAudio[index] = 0; break;
            }
            if (executedPc == 0xFF76 && _deferredTailPending[index])
            {
                _deferredTailPending[index] = false;
                _deferredAudio[index] = 0; // the folded $FF8C…$FFAB tail is now complete
            }
            InterruptedPc = nextPc;
        }

        public bool StopCandidateSplit(string reason) => Refuse(reason);

        public bool Complete(int completionCycles)
        {
            if (!Active) throw new InvalidOperationException("Section loader is not streaming");
            if (completionCycles < 0) return Refuse("Section loader completion price unsupported");
            foreach (bool pending in _deferredTailPending)
                if (pending) return Refuse("Section loader completed inside a canonical deferred-audio tail");
            long commit = -1;
            bool same = true;
            foreach (long stream in _streamCycles)
            {
                long finish = checked(stream + completionCycles);
                if (finish >= _frames.PollNmiThreshold)
                    return Refuse("Section loader completion needs an NMI continuation before $E3ED");
                if (commit < 0) commit = finish;
                else if (commit != finish) same = false;
            }
            CommitCycle = same ? commit : -1;
            Active = false;
            return true;
        }

        private bool Refuse(string reason)
        {
            Unsupported = reason;
            Active = false;
            CanonicalImmediateNmiAudio = false;
            return false;
        }
    }
}
