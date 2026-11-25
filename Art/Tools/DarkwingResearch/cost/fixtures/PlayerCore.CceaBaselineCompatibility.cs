namespace Darkwing.Core
{
    // Compile-time compatibility for the shared ZERO-66 exporter. The baseline buffers mode never
    // calls this API; the pre-CCEA runtime deliberately remains otherwise unchanged.
    public sealed partial class PlayerCore
    {
        public bool TryMeasureReachedCceaSliceCycles(byte held, byte pressed, out int cycles, out string unsupported)
        {
            cycles = -1;
            unsupported = "CCEA price unavailable in the pre-CCEA baseline";
            return false;
        }
    }
}
