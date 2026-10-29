using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Has no input of its own, writes into the input of another ghost owned by the same connection.
    /// </summary>
    internal partial class RemoteInputWriterTestBehaviour : GhostBehaviour
    {
        public RemoteInputTargetBehaviour Target;
        internal Dictionary<NetworkTick, int> LastWrittenPerTick = new();
        int m_GatherCount;

        public override void PredictionGatherInput(PredictionGatherInputContext context)
        {
            m_GatherCount++;
            if (Target == null)
            {
                // the target is a separate ghost, it can spawn a bit after this one
                Target = FindObjectsByType<RemoteInputTargetBehaviour>(FindObjectsSortMode.None)
                    .FirstOrDefault(b => !b.Ghost.IsPrefab() && b.Ghost.World == Ghost.World && b.Ghost.OwnerNetworkId == Ghost.OwnerNetworkId);
                if (Target == null)
                    return;
            }
            var input = Target.Input.Read();
            input.Value = m_GatherCount;
            Target.Input.Write(input);
            LastWrittenPerTick[Ghost.NetworkTime.InputTargetTick] = m_GatherCount;
        }
    }
}
