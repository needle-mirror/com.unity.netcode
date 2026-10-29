namespace Unity.Netcode.Tests
{
    internal struct PredictionTestBehaviourTestInput : IInputComponentData
    {
        [GhostField] public int Value;
    }
    internal partial class PredictionTestBehaviour : GhostBehaviour
    {
        GhostInput<PredictionTestBehaviourTestInput> inputRef;
        public int ValueForInput;

        public int PredictedValue;

        public override void PredictionGatherInput(PredictionGatherInputContext context)
        {
            ValueForInput++;
            var inputData = inputRef.PrepareToCapture();
            inputData.Value = ValueForInput;
            inputRef.Capture(inputData);
        }

        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            PredictedValue = this.inputRef.GetForCurrentTick().Value;
        }
    }
}
