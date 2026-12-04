using System;
using System.Threading;

namespace LAFConfigurator.Services.Infrastructure
{
    /// <summary>
    /// The operator's "Terminate Generation" request, shared between the UI thread and the STA
    /// worker thread the run executes on.
    ///
    /// Cancellation is COOPERATIVE. A run spends most of its time inside single SOLIDWORKS COM
    /// calls that cannot be interrupted - inserting a component, rebuilding a heavy assembly -
    /// so the request is honoured at the next checkpoint rather than instantly. Checkpoints sit
    /// at every phase boundary and inside the long per-item loops (per change part, per module,
    /// per insert/mate), which bounds the wait to roughly one item.
    /// </summary>
    public static class GenerationCancellation
    {
        private static int _requested;

        /// <summary>True once the operator has asked for the run to stop.</summary>
        public static bool IsRequested => Volatile.Read(ref _requested) != 0;

        /// <summary>Clears any previous request. Called at the start of every run.</summary>
        public static void Reset()
        {
            Volatile.Write(ref _requested, 0);
        }

        /// <summary>Asks the running generation to stop at its next checkpoint.</summary>
        public static void Request()
        {
            // Only the first request is worth logging; the operator may click more than once.
            if (Interlocked.Exchange(ref _requested, 1) == 0)
            {
                LoggerService.Warning("GenerationCancellation",
                    ">>> TERMINATE requested by the operator. The run will stop at the next " +
                    "checkpoint - a SOLIDWORKS operation already in progress has to finish first.");
            }
        }

        /// <summary>
        /// Throws <see cref="OperationCanceledException"/> if termination was requested.
        /// Placed at phase boundaries and in per-item loops.
        /// </summary>
        public static void ThrowIfCancelled(string where = null)
        {
            if (!IsRequested)
                return;

            throw new OperationCanceledException(
                string.IsNullOrWhiteSpace(where)
                    ? "Generation terminated by the operator."
                    : "Generation terminated by the operator (at " + where + ").");
        }
    }
}
