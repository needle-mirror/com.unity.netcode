using System.Collections.Generic;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Shares <see cref="PartialTickInput"/> with <see cref="PartialTickInputBehaviour"/> on the same ghost, but only reads it.
    /// </summary>
    internal partial class SharedInputReaderBehaviour : GhostBehaviour
    {
        internal GhostComponentRef<PartialTickInput> Input;
        internal Dictionary<NetworkTick, PartialTickInput> ServerSeenPerTick = new();

        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            if (Ghost.IsServer)
                ServerSeenPerTick[Ghost.NetworkTime.ServerTick] = Input.Read();
        }
    }
}
