using System.Collections.Generic;
using NUnit.Framework;
using Unity.Entities;
using Unity.Netcode.NetcodeTime;
using UnityEngine;

namespace Unity.Netcode.Tests
{
    internal struct TickAlignmentInput : IInputComponentData
    {
        public InputEvent Input;
    }

    internal class InputEventTickAlignmentConverter : TestNetCodeAuthoring.IConverter
    {
        public void Bake(GameObject gameObject, IBaker baker)
        {
            var entity = baker.GetEntity(TransformUsageFlags.Dynamic);
            baker.AddComponent<TickAlignmentInput>(entity);
        }
    }

    // System produces RemainingInputs input events in TickAlignmentInput every k_TicksBetweenInputs ticks
    [UpdateInGroup(typeof(GhostInputSystemGroup))]
    [DisableAutoCreation]
    internal partial class TickAlignementInputSystem : SystemBase
    {
        internal const int k_TicksBetweenInputs = 10;

        int m_TicksUntilNextInput = k_TicksBetweenInputs;
        NetworkTick m_PreviousFrameTick;
        NetworkTick m_CurrentInputTick;
        public int RemainingInputs;
        // The event is set once, on the first frame of its tick. With this flag it is also kept set on every later
        // frame re-predicting the same tick, like a press held through the whole tick at a high frame rate.
        public bool SetInputOnEveryFrameOfTick;
        public readonly List<NetworkTick> SavedTicks = new List<NetworkTick>();

        protected override void OnCreate()
        {
            RequireForUpdate<TickAlignmentInput>();
            RequireForUpdate<NetworkStreamInGame>();
        }

        protected override void OnUpdate()
        {
            var networkTime = SystemAPI.GetSingleton<NetworkTime>();
            var isFirstFrameOfTick = !networkTime.ServerTick.Equals(m_PreviousFrameTick);
            m_PreviousFrameTick = networkTime.ServerTick;

            if (isFirstFrameOfTick && m_TicksUntilNextInput > 0)
                m_TicksUntilNextInput--;
            var startInput = isFirstFrameOfTick && RemainingInputs > 0 && m_TicksUntilNextInput == 0;
            var repeatInput = SetInputOnEveryFrameOfTick && !isFirstFrameOfTick && networkTime.ServerTick.Equals(m_CurrentInputTick);

            foreach (var inputData in SystemAPI.Query<RefRW<TickAlignmentInput>>().WithAll<GhostOwnerIsLocal>())
            {
                inputData.ValueRW = default;
                if (startInput)
                {
                    inputData.ValueRW.Input.Set();
                    SavedTicks.Add(networkTime.InputTargetTick);
                    m_CurrentInputTick = networkTime.ServerTick;
                    m_TicksUntilNextInput = k_TicksBetweenInputs;
                    RemainingInputs--;
                    startInput = false;
                }
                else if (repeatInput)
                {
                    inputData.ValueRW.Input.Set();
                }
            }
        }
    }

    // Records the tick we get the input set on (for the Update)
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    [DisableAutoCreation]
    internal partial class RecordInputConsumeTickSystem : SystemBase
    {
        public readonly List<NetworkTick> ConsumedTicks = new List<NetworkTick>();

        protected override void OnCreate()
        {
            RequireForUpdate<TickAlignmentInput>();
        }

        protected override void OnUpdate()
        {
            var networkTime = SystemAPI.GetSingleton<NetworkTime>();
            foreach (var input in SystemAPI.Query<RefRO<TickAlignmentInput>>().WithAll<Simulate>())
            {
                if (!input.ValueRO.Input.IsSet)
                    continue;
                // Client rollback replays record the same tick again; only distinct ticks matter.
                if (ConsumedTicks.Count == 0 || !ConsumedTicks[ConsumedTicks.Count - 1].Equals(networkTime.ServerTick))
                    ConsumedTicks.Add(networkTime.ServerTick);
            }
        }
    }

    // Records the tick we get the input set on (for the Fixed Update)
    [UpdateInGroup(typeof(PredictedFixedStepSimulationSystemGroup))]
    [DisableAutoCreation]
    internal partial class RecordInputConsumeTickFixedStepSystem : SystemBase
    {
        public readonly List<NetworkTick> ConsumedTicks = new List<NetworkTick>();

        protected override void OnCreate()
        {
            RequireForUpdate<TickAlignmentInput>();
        }

        protected override void OnUpdate()
        {
            var networkTime = SystemAPI.GetSingleton<NetworkTime>();
            foreach (var input in SystemAPI.Query<RefRO<TickAlignmentInput>>().WithAll<Simulate>())
            {
                if (!input.ValueRO.Input.IsSet)
                    continue;
                if (ConsumedTicks.Count == 0 || !ConsumedTicks[ConsumedTicks.Count - 1].Equals(networkTime.ServerTick))
                    ConsumedTicks.Add(networkTime.ServerTick);
            }
        }
    }

    internal class InputEventTickAlignmentTests
    {
        const int k_TestInputCount = 5;
        const float k_TickDt = 1f / 60f;

        [Test, Description("An InputEvent raised on the client while predicting. Tick T must be consumed by the server at tick T, not T+1. One frame per simulation tick: every command packet is a full tick. Checks both the Update and Fixed Update.")]
        public void InputEvent_IsConsumedByServer_AtTheTickItWasStampedForOnTheClient()
        {
            RunTest(setInputOnEveryFrameOfTick: false, framesPerTick: 1);
        }

        [Test, Description("Same alignment requirement, but the client runs four frames per simulation tick and the event stays set on every frame re-predicting its tick - a press held through the whole tick at a frame rate above the tick rate.")]
        public void InputEvent_SetOnEveryFrameOfPredictedTick_IsConsumedByServerAtStampedTick()
        {
            RunTest(setInputOnEveryFrameOfTick: true, framesPerTick: 4);
        }

        static void RunTest(bool setInputOnEveryFrameOfTick, int framesPerTick)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true, typeof(TickAlignementInputSystem), typeof(RecordInputConsumeTickSystem), typeof(RecordInputConsumeTickFixedStepSystem));

            var ghostGameObject = new GameObject();
            ghostGameObject.AddComponent<TestNetCodeAuthoring>().Converter = new InputEventTickAlignmentConverter();
            var ghostConfig = ghostGameObject.AddComponent<GhostAuthoringComponent>();
            ghostConfig.DefaultGhostMode = GhostMode.OwnerPredicted;
            ghostConfig.HasOwner = true;
            ghostConfig.SupportAutoCommandTarget = true;
            Assert.IsTrue(testWorld.CreateGhostCollection(ghostGameObject));

            testWorld.CreateWorlds(true, 1);
            testWorld.Connect();
            testWorld.GoInGame();

            var clientConnectionEnt = testWorld.TryGetSingletonEntity<NetworkId>(testWorld.ClientWorlds[0]);
            var netId = testWorld.ClientWorlds[0].EntityManager.GetComponentData<NetworkId>(clientConnectionEnt).Value;
            var serverEnt = testWorld.SpawnOnServer(ghostGameObject);
            testWorld.ServerWorld.EntityManager.SetComponentData(serverEnt, new GhostOwner { NetworkId = netId });

            var frameDt = k_TickDt / framesPerTick;
            for (int i = 0; i < 16 * framesPerTick; ++i)
                testWorld.Tick(frameDt);
            Assert.AreNotEqual(Entity.Null, testWorld.TryGetSingletonEntity<TickAlignmentInput>(testWorld.ClientWorlds[0]), "Client never spawned the ghost");

            var gather = testWorld.ClientWorlds[0].GetExistingSystemManaged<TickAlignementInputSystem>();
            var serverRecorder = testWorld.ServerWorld.GetExistingSystemManaged<RecordInputConsumeTickSystem>();
            var clientRecorder = testWorld.ClientWorlds[0].GetExistingSystemManaged<RecordInputConsumeTickSystem>();
            var serverFixedRecorder = testWorld.ServerWorld.GetExistingSystemManaged<RecordInputConsumeTickFixedStepSystem>();
            var clientFixedRecorder = testWorld.ClientWorlds[0].GetExistingSystemManaged<RecordInputConsumeTickFixedStepSystem>();

            gather.SetInputOnEveryFrameOfTick = setInputOnEveryFrameOfTick;
            gather.RemainingInputs = k_TestInputCount;
            // One extra input interval of slack for the last command's transit to the server.
            var maxFrames = TickAlignementInputSystem.k_TicksBetweenInputs * (k_TestInputCount + 1) * framesPerTick;
            for (int i = 0; i < maxFrames; ++i)
            {
                testWorld.Tick(frameDt);
                if (clientRecorder.ConsumedTicks.Count >= k_TestInputCount &&
                    serverRecorder.ConsumedTicks.Count >= k_TestInputCount &&
                    clientFixedRecorder.ConsumedTicks.Count >= k_TestInputCount &&
                    serverFixedRecorder.ConsumedTicks.Count >= k_TestInputCount)
                    break;
            }

            Assert.AreEqual(k_TestInputCount, gather.SavedTicks.Count, $"Not every input was saved. Saved: {gather.SavedTicks.Count} Expected: {k_TestInputCount}");
            AssertAligned("client PredictedSimulationSystemGroup", clientRecorder.ConsumedTicks, gather.SavedTicks);
            AssertAligned("server PredictedSimulationSystemGroup", serverRecorder.ConsumedTicks, gather.SavedTicks);
            AssertAligned("client PredictedFixedStepSimulationSystemGroup", clientFixedRecorder.ConsumedTicks, gather.SavedTicks);
            AssertAligned("server PredictedFixedStepSimulationSystemGroup", serverFixedRecorder.ConsumedTicks, gather.SavedTicks);
        }

        static void AssertAligned(string group, List<NetworkTick> consumedTicks, List<NetworkTick> stampedTicks)
        {
            Assert.AreEqual(stampedTicks.Count, consumedTicks.Count, $"{group}: consumed {consumedTicks.Count} inputs, expected {stampedTicks.Count}{GenerateReport(stampedTicks, consumedTicks)}");

            for (int i = 0; i < stampedTicks.Count; ++i)
            {
                Assert.AreEqual(stampedTicks[i], consumedTicks[i], $"{group}: input {i} was stamped for tick {stampedTicks[i].ToFixedString()} but consumed at tick {consumedTicks[i].ToFixedString()}{GenerateReport(stampedTicks, consumedTicks)}");
            }
        }

        static string GenerateReport(List<NetworkTick> stampedTicks, List<NetworkTick> consumedTicks)
        {
            return "\nstamped : " + FormatTicks(stampedTicks) + "\nconsumed: " + FormatTicks(consumedTicks);
        }

        static string FormatTicks(List<NetworkTick> ticks)
        {
            var text = "";
            foreach (var tick in ticks)
                text += (text.Length > 0 ? " " : "") + (tick.IsValid ? tick.TickIndexForValidTick.ToString() : "invalid");
            return text;
        }
    }
}
