using System;

namespace Darkwing.Core
{
    /// <summary>The PPU side of the physical clock: one vblank edge per input poll, from the
    /// cold power-on profile (<see cref="PowerOnContinuation"/>) on. A frame is one PPU dot short
    /// when its pre-render line is odd and rendering is enabled at dot 339. A short NMI can
    /// return to a resident body that changes $2001 before that dot. CPU cycles are counted
    /// on the same axis as the power-on continuation.</summary>
    public sealed class PhysicalFrameClock
    {
        public PhysicalFrameClock(long firstEdgeMaster, int cpuOffset)
        {
            if ((uint)cpuOffset >= PowerOnContinuation.CpuMasterTicks) throw new ArgumentOutOfRangeException(nameof(cpuOffset));
            EdgeMaster = firstEdgeMaster;
            CpuOffset = cpuOffset;
            Ordinal = 1;
        }

        public int CpuOffset { get; }
        /// <summary>Hardware NTSC behaviour by default. The USA C replay oracle currently has no
        /// odd-frame dot skip; its comparison harness explicitly disables it before the first frame.</summary>
        public bool OddFrameDotSkip
        {
            get => _oddFrameDotSkip;
            set
            {
                if (Ordinal != 1) throw new InvalidOperationException("PPU timing cannot change after replay start");
                _oddFrameDotSkip = value;
            }
        }
        private bool _oddFrameDotSkip = true;
        /// <summary>Explicit USA C-reference comparison mode. Its recompiled CPU polls NMI only at
        /// control-flow boundaries; this is not hardware production behaviour.</summary>
        public bool CReferencePolling
        {
            get => _cReferencePolling;
            set
            {
                if (Ordinal != 1) throw new InvalidOperationException("PPU timing cannot change after replay start");
                _cReferencePolling = value;
            }
        }
        private bool _cReferencePolling;
        /// <summary>The C catch-up PPU's scheduled event cycle. With the preserved alignment
        /// EdgeMaster=4*dots+5, its dots_to_cycles(P.dots) is floor((EdgeMaster+3)/12).
        /// Hardware acceptance continues to use <see cref="NmiThreshold"/>.</summary>
        public long PollNmiThreshold => CReferencePolling
            ? (EdgeMaster - CpuOffset + 3) / PowerOnContinuation.CpuMasterTicks
            : NmiThreshold;
        /// <summary>Master tick of the vblank edge that starts the current poll's frame.</summary>
        public long EdgeMaster { get; private set; }
        /// <summary>1-based poll ordinal of the current frame.</summary>
        public long Ordinal { get; private set; }
        /// <summary>Poll ordinal of the frame closed by the last <see cref="CompleteFrame"/>.</summary>
        public long PreviousOrdinal => Ordinal - 1;
        public bool LastSkipped { get; private set; }
        /// <summary>NMI threshold of the frame closed by the last <see cref="CompleteFrame"/>.</summary>
        public long PreviousNmiThreshold { get; private set; } = -1;

        /// <summary>First CPU instruction boundary at which this frame's NMI can be accepted.</summary>
        public long NmiThreshold => Threshold(EdgeMaster);
        // At scanline 241 dot 0 the cold NTSC input callback sees E-12*C = 17, 21 or
        // 25 master ticks. A CPU store ending on C is still in flight at that callback.
        internal long InputSampleCycle => (EdgeMaster - CpuOffset - 17) / PowerOnContinuation.CpuMasterTicks;
        internal bool CanSkipDot => OddFrameDotSkip && (Ordinal & 1) == 0;
        internal long PreRender339Master => EdgeMaster + (20 * 341 + 337) * PowerOnContinuation.PpuMasterTicks;
        /// <summary>The same boundary for the next frame if this frame skips its dot or not.</summary>
        public long NextNmiThreshold(bool renderingAt339) => Threshold(NextEdge(renderingAt339));

        /// <summary>Measured on the original (2066 idle-scan accepts of the city route, edges from
        /// the power-on profile): the first accepting boundary is the CPU cycle that contains the
        /// edge, T = ⌈(E − CpuOffset − 10)/12⌉. Edge residues mod 12 are only 1/5/9 (frame lengths
        /// are multiples of four ticks), where every offset in the measured window −12…−9 agrees.</summary>
        public long Threshold(long edgeMaster) => (edgeMaster - CpuOffset + 1) / PowerOnContinuation.CpuMasterTicks;

        /// <summary>Close the current frame using the mask at pre-render dot 339.</summary>
        public void CompleteFrame(bool renderingAt339)
        {
            long next = NextEdge(renderingAt339);
            PreviousNmiThreshold = NmiThreshold;
            LastSkipped = next != EdgeMaster + PowerOnContinuation.FullFrameMaster;
            EdgeMaster = next;
            Ordinal++;
        }

        private long NextEdge(bool renderingAt339)
        {
            return EdgeMaster + PowerOnContinuation.FullFrameMaster
                - (CanSkipDot && renderingAt339 ? PowerOnContinuation.PpuMasterTicks : 0);
        }
    }
}
