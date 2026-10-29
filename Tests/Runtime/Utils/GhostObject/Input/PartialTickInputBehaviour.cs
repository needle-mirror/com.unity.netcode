using System.Collections.Generic;

namespace Unity.Netcode.Tests
{
    internal struct PartialTickInput : IInputComponentData
    {
        public InputEvent Event; // set once, on the first gather
        public int Angle; // absolute value summed in a behaviour field, never cleared
        public int Delta; // summed in a behaviour field, cleared when InputTargetTick changes
    }

    /// <summary>
    /// Simulates a mouse moving by 1 every frame and a key pressed once, meant to run at a frame rate higher than the tick rate.
    /// Records what it wrote for each InputTargetTick so tests can compare with what the server consumed.
    /// </summary>
    internal partial class PartialTickInputBehaviour : GhostBehaviour
    {
        internal GhostInput<PartialTickInput> Input;
        internal Dictionary<NetworkTick, PartialTickInput> LastWrittenPerTick = new();
        internal Dictionary<NetworkTick, int> GatherCountPerTick = new();
        int m_Angle;
        int m_Delta;
        bool m_HasSetEvent;
        NetworkTick m_LastTargetTick;

        public override void PredictionGatherInput(PredictionGatherInputContext context)
        {
            var tick = Ghost.NetworkTime.InputTargetTick;
            if (tick != m_LastTargetTick)
            {
                m_Delta = 0;
                m_LastTargetTick = tick;
            }
            m_Angle++;
            m_Delta++;
            GatherCountPerTick.TryGetValue(tick, out var count);
            GatherCountPerTick[tick] = count + 1;

            var input = Input.PrepareToCapture();
            if (!m_HasSetEvent)
            {
                m_HasSetEvent = true;
                input.Event.Set();
            }
            input.Angle = m_Angle;
            input.Delta = m_Delta;
            Input.Capture(input);
            LastWrittenPerTick[tick] = input;
        }
    }
}
