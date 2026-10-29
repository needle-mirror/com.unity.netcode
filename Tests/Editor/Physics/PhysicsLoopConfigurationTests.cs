#pragma warning disable CS0618 // PredictionLoopUpdateMode is deprecated, but its RequirePredictedGhost opt-in still needs coverage.
using System;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Netcode.NetcodeTime;
using Unity.Netcode.Tests;
using Unity.Physics.Systems;
using UnityEngine;

namespace Unity.Netcode.Physics.Tests
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(PhysicsSimulationGroup))]
    partial class PhysicCheck : SystemBase
    {
        public NetworkTick lastTick;
        protected override void OnUpdate()
        {
            lastTick = SystemAPI.GetSingleton<NetworkTime>().ServerTick;
        }
    }

    [DisableAutoCreation]
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    partial class PredictedCheck : SystemBase
    {
        public NetworkTick lastTick;
        protected override void OnUpdate()
        {
            lastTick = SystemAPI.GetSingleton<NetworkTime>().ServerTick;
        }
    }

    //Increment a predicted ghost field inside fixed step prediction group by using the end command buffer.
    //It uses the latest value on SomaData compoent and increment it by one each time the PredictedFixedStepSimulationSystemGroup run.
    [DisableAutoCreation]
    [UpdateInGroup(typeof(PhysicsSimulationGroup))]
    partial class TestCmdBufferUpdate : SystemBase
    {
        protected override void OnUpdate()
        {
            var singleton = SystemAPI.GetSingleton<BeginFixedStepSimulationEntityCommandBufferSystem.Singleton>();
            var cmd = singleton.CreateCommandBuffer(World.Unmanaged);
            var time = SystemAPI.GetSingleton<NetworkTime>();
            foreach (var (data, ent) in SystemAPI.Query<RefRO<SomeData>>().WithEntityAccess())
            {
                var newValue = data.ValueRO;
                newValue.Value += 1;
                cmd.SetComponent(ent, newValue);
            }
        }
    }

    //Increment a predicted ghost field in prediction loop.
    [DisableAutoCreation]
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    partial class TestPredictionLoopSystem : SystemBase
    {
        protected override void OnUpdate()
        {
            foreach (var data in SystemAPI.Query<RefRW<AllPredictedComponentData>>())
            {
                data.ValueRW.Value += 1;
            }
        }
    }

    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(PhysicsSystemGroup))]
    partial struct MovedBeforeISystem : ISystem
    {
    }
    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(PhysicsSystemGroup))]
    partial struct MovedAfterSystem : ISystem
    {
    }
    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(MovedAfterSystem))]
    partial struct MovedIndirectSystem : ISystem
    {
    }

    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    partial struct StayISystem : ISystem
    {
    }

    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(PhysicsSystemGroup))]
    partial class MovedBeforeSystemBase : SystemBase
    {
        protected override void OnUpdate()
        {
        }
    }
    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(PhysicsSystemGroup))]
    partial class MovedAfterSystemBase : SystemBase
    {
        protected override void OnUpdate()
        {
        }
    }
    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(MovedAfterSystemBase))]
    partial class MovedIndirectSystemBase : SystemBase
    {
        protected override void OnUpdate()
        {
        }
    }

    [DisableAutoCreation]
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    partial class StaySystemBase : SystemBase
    {
        protected override void OnUpdate()
        {
        }
    }

    internal class PhysicsLoopConfigurationTests
    {
        [Test]
        public void SystemsAreMovedInThePredictedFixedStepGroup()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.TestSpecificAdditionalAssemblies.Add("Unity.NetCode.Physics,");
            testWorld.TestSpecificAdditionalAssemblies.Add("Unity.Physics,");
            var systemsToMove = new Type[]
            {
                typeof(MovedBeforeISystem),
                typeof(MovedAfterSystem),
                typeof(MovedIndirectSystem),
                typeof(StayISystem),
                typeof(MovedBeforeSystemBase),
                typeof(MovedAfterSystemBase),
                typeof(MovedIndirectSystemBase),
                typeof(StaySystemBase)
            };
            testWorld.Bootstrap(true,systemsToMove);

            testWorld.CreateWorlds(true, 1);
            //check that all these systems has been moved
            var predictedFixedGroup = testWorld.ServerWorld.GetExistingSystemManaged<PredictedFixedStepSimulationSystemGroup>();
            var fixedGroup = testWorld.ServerWorld.GetExistingSystemManaged<FixedStepSimulationSystemGroup>();
            var systems = predictedFixedGroup.GetAllSystems();
            var allFixedSystems = fixedGroup.GetAllSystems();
            Assert.IsTrue(systems.Contains(testWorld.ServerWorld.GetExistingSystem<PhysicsSystemGroup>()), "PhysicsSystemGroup not moved");
            foreach (var s in systemsToMove)
            {
                var shouldBeMoved = s != typeof(StaySystemBase) && s != typeof(StayISystem);
                Assert.AreEqual(shouldBeMoved, systems.Contains(testWorld.ServerWorld.GetExistingSystem(s)), $"{s.Name} not moved into {nameof(PredictedFixedStepSimulationSystemGroup)}");
                Assert.AreEqual(shouldBeMoved, !allFixedSystems.Contains(testWorld.ServerWorld.GetExistingSystem(s)), $"{s.Name} not moved from {nameof(FixedStepSimulationSystemGroup)}");
            }
        }

        class GhostConverter : TestNetCodeAuthoring.IConverter
        {
            public void Bake(GameObject gameObject, IBaker baker)
            {
                var entity = baker.GetEntity(TransformUsageFlags.Dynamic);
                baker.AddComponent(entity, new AllPredictedComponentData());
                baker.AddComponent(entity, new SomeData());
            }
        }

        [Test]
        public void CommandBufferSystems_AreUpdateMultipleTimes()
        {
            using (var testWorld = new NetCodeTestWorld())
            {
                testWorld.TestSpecificAdditionalAssemblies.Add("Unity.NetCode.Physics,");
                testWorld.TestSpecificAdditionalAssemblies.Add("Unity.Physics,");

                testWorld.Bootstrap(true, typeof(TestCmdBufferUpdate), typeof(TestPredictionLoopSystem));
                var cubeGameObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var rb = cubeGameObject.AddComponent<Rigidbody>();
                rb.useGravity = false;
                rb.isKinematic = true;
                var authoringComponent = cubeGameObject.AddComponent<GhostAuthoringComponent>();
                cubeGameObject.AddComponent<TestNetCodeAuthoring>().Converter = new GhostConverter();
                authoringComponent.SupportedGhostModes = GhostModeMask.Predicted;
                testWorld.CreateGhostCollection(cubeGameObject);
                testWorld.CreateWorlds(true, 1);
                var ctr = new ClientServerTickRate();
                ctr.PredictedFixedStepSimulationTickRatio = 2;

                var ent = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
                testWorld.ServerWorld.EntityManager.SetComponentData(ent, ctr);

                testWorld.Connect();
                testWorld.GoInGame();
                for (int i = 0; i < 32; ++i)
                    testWorld.Tick();
                var serverEntity = testWorld.SpawnOnServer(0);
                testWorld.ServerWorld.EntityManager.SetComponentData(serverEntity, new SomeData());
                testWorld.ServerWorld.EntityManager.SetComponentData(serverEntity, new AllPredictedComponentData());
                var prevServerTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
                var prevClientTick = testWorld.GetNetworkTime(testWorld.ClientWorlds[0]).ServerTick;
                for (int i = 0; i < 32; ++i)
                     testWorld.Tick();
                var clientTick = testWorld.GetNetworkTime(testWorld.ClientWorlds[0]).ServerTick;
                var serverTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
                var clientTime = testWorld.GetNetworkTime(testWorld.ClientWorlds[0]);
                var serverPhysicsTicks = ctr.PredictedFixedStepSimulationTickRatio*serverTick.TicksSince(prevServerTick);
                var serverTicks = serverTick.TicksSince(prevServerTick);
                var clientTicks = clientTick.TicksSince(prevClientTick) + clientTick.TicksSince(serverTick);
                var clientPhysicsTicks = ctr.PredictedFixedStepSimulationTickRatio*clientTicks;
                //if the fractional part of the tick is sufficient to let the fixed step group to run, we need to include
                //an extra +1
                if (clientTime.IsPartialTick)
                {
                    if (clientTime.ServerTickFraction < 0.5f)
                    {
                        clientPhysicsTicks -= ctr.PredictedFixedStepSimulationTickRatio;
                    }
                    else
                    {
                        --clientPhysicsTicks;
                    }
                }

                var clientEntity = testWorld.TryGetSingletonEntity<GhostInstance>(testWorld.ClientWorlds[0]);
                Assert.AreNotEqual(Entity.Null, clientEntity);
                Assert.AreEqual(serverPhysicsTicks, testWorld.ServerWorld.EntityManager.GetComponentData<SomeData>(serverEntity).Value);
                Assert.AreEqual(clientPhysicsTicks, testWorld.ClientWorlds[0].EntityManager.GetComponentData<SomeData>(clientEntity).Value);
                Assert.AreEqual(serverTicks, testWorld.ServerWorld.EntityManager.GetComponentData<AllPredictedComponentData>(serverEntity).Value);
                Assert.AreEqual(clientTicks , testWorld.ClientWorlds[0].EntityManager.GetComponentData<AllPredictedComponentData>(clientEntity).Value);
            }
        }

        [Test(Description = "Physics steps on every prediction tick unless UserControlled, whether the run mode is set project-wide or as a scene override, with only a non-predicted physics ghost.")]
        public void PhysicsRunMode_WithoutPredictedGhosts_RunsPerMode([Values] PredictionLoopUpdateMode loopMode,
            [Values(PhysicGroupRunMode.AlwaysRun, PhysicGroupRunMode.InheritOrAuto, PhysicGroupRunMode.UserControlled)] PhysicGroupRunMode runMode,
            [Values] bool lagCompensation,
            [Values] bool sceneOverride)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.TestSpecificAdditionalAssemblies.Add("Unity.NetCode.Physics,");
            testWorld.TestSpecificAdditionalAssemblies.Add("Unity.Physics,");
            testWorld.Bootstrap(true, typeof(PhysicCheck), typeof(PredictedCheck));

            //Static ghost
            var cubeGameObject = new GameObject();
            cubeGameObject.name = "StaticGeo";
            cubeGameObject.isStatic = true;
            cubeGameObject.AddComponent<UnityEngine.BoxCollider>().size = new Vector3(1,1,1);
            Assert.IsTrue(testWorld.CreateGhostCollection(cubeGameObject));

            // A scene override takes precedence, so give the project the other run mode.
            PhysicGroupRunMode projectRunMode;
            PhysicGroupRunMode effectiveRunMode;
            if (runMode == PhysicGroupRunMode.InheritOrAuto)
            {
                projectRunMode = sceneOverride ? PhysicGroupRunMode.UserControlled : PhysicGroupRunMode.InheritOrAuto;
                effectiveRunMode = sceneOverride ? PhysicGroupRunMode.UserControlled : PhysicGroupRunMode.AlwaysRun;
            }
            else
            {
                projectRunMode = sceneOverride
                    ? runMode == PhysicGroupRunMode.UserControlled ? PhysicGroupRunMode.AlwaysRun : PhysicGroupRunMode.UserControlled
                    : runMode;
                effectiveRunMode = runMode;
            }

            // The test world installs its own NetcodeConfig.Global.
            NetcodeConfig.Global.PhysicsRunMode = projectRunMode;
            testWorld.CreateWorlds(true, 1, tickWorldAfterCreation: false);

            {
                var clientTickRate = testWorld.TryGetSingletonEntity<ClientTickRate>(testWorld.ClientWorlds[0]);
                var tickRate = NetworkTimeSystem.DefaultClientTickRate;
                tickRate.PredictionLoopUpdateMode = loopMode;
                testWorld.ClientWorlds[0].EntityManager.SetComponentData(clientTickRate, tickRate);
            }

            if (lagCompensation)
            {
                //for client we need to set the history size
                testWorld.ClientWorlds[0].EntityManager.AddComponentData(testWorld.ClientWorlds[0].EntityManager.CreateEntity(), new LagCompensationConfig
                {
                    ServerHistorySize = 0,
                    ClientHistorySize = 1
                });
                testWorld.ServerWorld.EntityManager.AddComponentData(testWorld.ServerWorld.EntityManager.CreateEntity(), new LagCompensationConfig());
            }

            if (sceneOverride && runMode != PhysicGroupRunMode.InheritOrAuto)
            {
                foreach (var world in new[] { testWorld.ServerWorld, testWorld.ClientWorlds[0] })
                    world.EntityManager.AddComponentData(world.EntityManager.CreateEntity(), new PhysicsGroupConfig { PhysicsRunMode = runMode });
            }

            testWorld.Connect();
            testWorld.GoInGame();
            //create the non replicated world static geometry entity.
            testWorld.SpawnOnServer(0);
            for(int i=0;i<64;++i)
                testWorld.Tick();

            // The scene override exists before the first update, so netcode never moves the physics systems under an effective UserControlled.
            var physicsMoved = effectiveRunMode != PhysicGroupRunMode.UserControlled;
            foreach (var world in new[] { testWorld.ServerWorld, testWorld.ClientWorlds[0] })
            {
                var predictedFixedGroup = world.GetExistingSystemManaged<PredictedFixedStepSimulationSystemGroup>();
                Assert.AreEqual(physicsMoved, predictedFixedGroup.GetAllSystems().Contains(world.GetExistingSystem<PhysicsSystemGroup>()), $"[{world.Name}] PhysicsSystemGroup moved into the prediction loop");
            }
            // Unity Physics then runs on its own in the FixedStepSimulationSystemGroup, outside netcode's control.
            if (!physicsMoved)
                return;

            //On the server the loopMode setting does not matter.
            var serverTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
            var serverPhysicsTick = testWorld.ServerWorld.GetExistingSystemManaged<PhysicCheck>().lastTick;
            Assert.AreEqual(serverTick, serverPhysicsTick, "server physics must run");
            if (lagCompensation)
                Assert.IsTrue(testWorld.GetSingleton<PhysicsWorldHistorySingleton>(testWorld.ServerWorld).LatestStoredTick.IsValid, "history must be recorded on the server, even without ghost");

            //On the client if the loopMode is set to RequirePredictedGhost, the prediction loop does not run
            //in case no predicted ghost is present. And so, no history should be recorded, nor physics loop run, nor prediction has run
            var clientWorld = testWorld.ClientWorlds[0];
            var clientTime = testWorld.GetNetworkTime(clientWorld);
            var clientPhysicsTick = clientWorld.GetExistingSystemManaged<PhysicCheck>().lastTick;
            if (loopMode == PredictionLoopUpdateMode.RequirePredictedGhost)
            {
                Assert.AreEqual(0, clientTime.PredictedTickIndex);
                Assert.IsFalse(clientWorld.GetExistingSystemManaged<PredictedCheck>().lastTick.IsValid, "prediction must not run");
                Assert.IsFalse(clientPhysicsTick.IsValid, "client physics must not run without the prediction loop");
                if (lagCompensation)
                    Assert.IsFalse(testWorld.GetSingleton<PhysicsWorldHistorySingleton>(clientWorld).LatestStoredTick.IsValid, "history should not be recorded without ghost because prediction loop does not run");
                return;
            }

            //if the loopMode is set to AlwaysRun, the prediction loop should have run
            Assert.Greater(clientTime.PredictedTickIndex, 0);
            Assert.AreEqual(clientTime.ServerTick, clientWorld.GetExistingSystemManaged<PredictedCheck>().lastTick, "prediction must run");
            // Physics only runs for full ticks.
            var lastFullTick = clientTime.ServerTick;
            if (clientTime.IsPartialTick)
                lastFullTick.Decrement();
            Assert.AreEqual(lastFullTick, clientPhysicsTick, "client physics must run");
            if (lagCompensation)
                Assert.IsTrue(testWorld.GetSingleton<PhysicsWorldHistorySingleton>(clientWorld).LatestStoredTick.IsValid, "history should be recorded when lag compensation is enabled");
        }
    }
}
