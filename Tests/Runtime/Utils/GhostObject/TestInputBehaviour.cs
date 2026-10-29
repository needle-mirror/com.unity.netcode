using NUnit.Framework;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Tests that the input value is incrementing as expected each tick and that there's only a diff of +1 between each tick.
    /// This also tests the <see cref="GhostInput{TInput}.TryGetCapturedAtPreviousTick"/> and make sure it's consistent with the provided inputs
    /// </summary>
    internal partial class TestInputBehaviour : GhostBehaviour
    {
        internal GhostInput<TestInput> InputData;
        [System.Serializable]
        public struct TestInput : IInputComponentData
        {
            public int Value;
        }
        int m_GatherCount;
        public override void PredictionGatherInput(PredictionGatherInputContext context)
        {
            m_GatherCount++;
            var input = InputData.PrepareToCapture();
            input.Value = m_GatherCount;
            InputData.Capture(input);
        }

        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            var data = InputData.GetForCurrentTick();
            var currentTick = Ghost.NetworkTime.ServerTick;
            if(data.Value > 4)
            {
                var hasPrevious = InputData.TryGetCapturedAtPreviousTick(out var prevData);
                currentTick.Subtract(3u);
                Assert.IsTrue(hasPrevious, $"should have previous input for tick {currentTick.ToFixedString()}");
                Assert.AreEqual(data.Value-1, prevData.Value, $"{Ghost.World.IsServer()} - previous data does not match");
                var hasDataAtTick = InputData.TryGetCapturedAtTick(currentTick, out var dataAtTick);
                Assert.IsTrue(hasDataAtTick, $"should have input for tick {currentTick.ToFixedString()}");
                Assert.AreEqual(data.Value-3, dataAtTick.Value);
            }
        }
    }
}
