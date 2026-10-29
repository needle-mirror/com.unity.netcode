using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Networking.Transport;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;
using Unity.Netcode.NetcodeTime;

// TODO most of these tests should be useless once we have a global flag for single world host testing
namespace Unity.Netcode.Tests
{
    // little util to make test sequence clearer
    // [AutoStaticsCleanup]
    [DisableAutoCreation]
    internal partial class GenericExecuteOnUpdateSystem : SystemBase
    {
        public delegate void ExecOnUpdateDelegate(World world);

        public static ExecOnUpdateDelegate ExecOnUpdate;

        protected override void OnUpdate()
        {
            ExecOnUpdate?.Invoke(this.World);
        }

        protected override void OnDestroy()
        {
            ExecOnUpdate = null;
        }
    }

    internal class SingleWorldHostTests
    {
        // TODO-release should add tests for
        // GhostOwnerIsLocal behaviour change
        // LocalConnection
        // No NetworkStreamConnection
        // Fake connection event
        // Fake Disconnect events?
        // Check client system executes in same world as server system
        // input tick being +1 vs server tick when in off frames
        // pending RPC for disconnected clients, while disconnecting the host?
        // test passthrough RPCs, with custom serialization
        // test stripping is done appropriately
        // test spawn while in off frame, make sure spawn tick is set correctly


        [Test]
        [TestCase(true, Explicit = true, Reason = "not implemented yet")]
        [TestCase(false)]
        public void SingleWorldHostValueChecks(bool useNetcodeAPI)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true);

            // if (useNetcodeAPI)
            // {
            //     Netcode.Server.StartAsHost(NetworkEndpoint.AnyIpv4.WithPort(9999), hostWorldMode: NetcodeConfig.HostWorldMode.SingleWorld);
            // }
            // else
            {
                testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);
                testWorld.Connect(withConnectionState: true);
            }

            Assert.That(ClientServerBootstrap.ClientWorld, Is.Not.Null);
            Assert.That(ClientServerBootstrap.ClientWorld.IsClient(), Is.True);
            Assert.That(ClientServerBootstrap.ClientWorld.IsServer(), Is.True);
            Assert.That(ClientServerBootstrap.ServerWorld, Is.Not.Null);
            Assert.That(ClientServerBootstrap.ServerWorld.IsClient(), Is.True);
            Assert.That(ClientServerBootstrap.ServerWorld.IsServer(), Is.True);
            Assert.That(ClientServerBootstrap.ClientWorld.IsHost(), Is.True);
            Assert.That(ClientServerBootstrap.ServerWorld.IsHost(), Is.True);
            Assert.That(ClientServerBootstrap.ServerWorld, Is.EqualTo(ClientServerBootstrap.ClientWorld));
            Assert.That(ClientServerBootstrap.ClientWorlds.Count, Is.EqualTo(1));
            if (useNetcodeAPI)
            {
                // Assert.That(Netcode.Server.Connections.Count, Is.EqualTo(1));
                // Assert.That(Netcode.Client.Connection, Is.EqualTo(Netcode.Server.Connections[0]));
                // Assert.That(Netcode.Client.Connection.IsValid);
                // Assert.That(Netcode.Client.Connection.GetConnectionState(), Is.EqualTo(ConnectionState.State.Connected));
                // Assert.That(Netcode.IsClientRole, Is.True);
                // Assert.That(Netcode.IsServerRole, Is.True);
                // Assert.That(Netcode.IsActive, Is.True);
            }
            else
            {
                var serverConnectionQuery = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(NetworkId));
                Assert.AreEqual(1, serverConnectionQuery.CalculateEntityCount());
            }
        }

        // TODO-next@RPCs RPCs + GhostObject needed: uncomment once we have ghost object backported
        // [UnityTest]
        // public IEnumerator SimpleTest([Values] bool useSingleWorld, [Values] bool useRemotes)
        // {
        //     using var testWorld = new NetCodeTestWorld();
        //     using var _ = new TestRPCSend(); // for auto static cleaning
        //     testWorld.Bootstrap(includeNetCodeSystems: true, userSystems: typeof(SimpleMessageHandler));
        //     testWorld.CreateWorlds(server: !useSingleWorld, numClients: useSingleWorld ? 0 : 1, numHostWorlds: useSingleWorld ? 1 : 0);
        //     testWorld.Connect(isHost: useSingleWorld);
        //
        //     var firstNetworkId = Netcode.Client.Connection.NetworkId;
        //
        //     if (useRemotes)
        //     {
        //         TestRPCSend.SendTestMessage(123);
        //         testWorld.RunTicks(3);
        //         yield return testWorld.RunYieldUpdates(3); // requires yield since currently remotes don't update in systems, but using the internal main loop
        //         Assert.That(TestRPCSend.TestMessageReceivedCount, Is.EqualTo(1));
        //     }
        //     else
        //     {
        //         var clientWorld = testWorld.ClientWorlds[0];
        //         var serverWorld = testWorld.ServerWorld;
        //
        //         TestMessageExchange(clientWorld, serverWorld, testWorld);
        //     }
        //
        //     testWorld.CreateAdditionalClientWorlds(1);
        //     World pureClientWorld = testWorld.ClientWorlds[1];
        //     testWorld.GetSingletonRW<NetworkStreamDriver>(pureClientWorld).ValueRW.Connect(NetworkEndpoint.LoopbackIpv4.WithPort(7979));
        //     testWorld.TickUntilConnected(pureClientWorld);
        //
        //     // TODO remotes aren't built for multi world testing. reenable this once they do
        //     // if (useRemotes)
        //     // {
        //     //     testWorld.GoInGame(pureClientWorld); // todo not required?
        //     //     TestRPCSend.SendToClientsMessage(123);
        //     //     testWorld.RunTicks(3);
        //     //     yield return testWorld.RunYieldUpdates(3);
        //     //     Assert.That(TestRPCSend.TestMessageReceivedCountFromServer, Is.EqualTo(2), "wrong server to client remote call count");
        //     // }
        //     // else
        //     {
        //         TestMessageExchange(ClientServerBootstrap.ServerWorld, pureClientWorld, testWorld);
        //     }
        //
        //     Assert.That(Netcode.Client.Connection.NetworkId, Is.EqualTo(firstNetworkId), "Netcode.Client.Connection should be always the same on a single world host and shouldn't change when other clients connect");
        // }

        public struct TestRPC : IRpcCommand
        {
            public int value;
        }

        [Test]
        public void RPCs_InSingleWorldHost_WorksTheSame([Values] bool useSingleWorld)
        {
            // makes sure RPCs work the same way with both modes
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true);
            testWorld.CreateWorlds(server: !useSingleWorld, numClients: useSingleWorld ? 0 : 1, numHostWorlds: useSingleWorld ? 1 : 0);
            testWorld.Connect();

            int valueToTest = 123;

            var serverEntity = testWorld.ServerWorld.EntityManager.CreateEntity(typeof(TestRPC), typeof(SendRpcCommandRequest));
            testWorld.ServerWorld.EntityManager.SetComponentData(serverEntity, new TestRPC(){value = valueToTest});
            testWorld.TickMultiple(2);

            World worldToCheck;
            if (useSingleWorld)
                worldToCheck = testWorld.ServerWorld;
            else
                worldToCheck = testWorld.ClientWorlds[0];
            var clientQuery = worldToCheck.EntityManager.CreateEntityQuery(typeof(TestRPC), typeof(ReceiveRpcCommandRequest));
            Assert.AreEqual(valueToTest, clientQuery.GetSingleton<TestRPC>().value);
        }

        [Test, Description("Sanity check to make sure the test world setup is as expected")]
        public void NetcodeTestWorld_SanityCheck_WhenUsingSingleWorld()
        {
            var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(GenericExecuteOnUpdateSystem));
            testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);
            // Assert.That(testWorld.ServerWorld, Is.EqualTo(testWorld.ClientWorlds[0]));

            // Validate that there's no system duplicates
            var allServerSystems = testWorld.ServerWorld.Unmanaged.GetAllSystems(Allocator.Temp);
            HashSet<SystemHandle> systemSet = new HashSet<SystemHandle>(allServerSystems);
            Assert.That(systemSet.Count, Is.EqualTo(allServerSystems.Length), "duplicate found!");

            // check that a system ticks only once
            var updateCount = 0;

            void CountUpdates(World _)
            {
                updateCount++;
            }

            GenericExecuteOnUpdateSystem.ExecOnUpdate += CountUpdates;
            testWorld.Tick();
            GenericExecuteOnUpdateSystem.ExecOnUpdate -= CountUpdates;
            Assert.That(updateCount, Is.EqualTo(1));
            testWorld.Dispose();
            // make sure this is cleaned up correctly
            Assert.AreEqual(0, ClientServerBootstrap.ServerWorlds.Count);
            Assert.AreEqual(0, ClientServerBootstrap.ClientWorlds.Count);
        }

        [Test(Description = "Single world host's obviously don't need to send ghosts to themselves, so we test here that ghost instances appear on the 'client' at the same time on single vs binary worlds.")]
        public void SingleWorldHost_PartialSnapshot_Works([Values] bool useSingleWorld)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(GenericExecuteOnUpdateSystem));

            var ghostGameObject = new GameObject("Ghost");
            ghostGameObject.AddComponent<TestNetCodeAuthoring>().Converter = new GhostValueSerializerConverter();
            Assert.IsTrue(testWorld.CreateGhostCollection(ghostGameObject));
            testWorld.CreateWorlds(server: !useSingleWorld, numClients: 1, numHostWorlds: useSingleWorld ? 1 : 0);
            var prefabCollection = testWorld.TryGetSingletonEntity<NetCodeTestPrefabCollection>(testWorld.ServerWorld);
            var prefab = testWorld.ServerWorld.EntityManager.GetBuffer<NetCodeTestPrefab>(prefabCollection)[0].Value;
            testWorld.Connect(maxSteps: 16);
            testWorld.GoInGame();
            testWorld.TickMultiple(100); // stabilize

            int ghostCount = 200;
            using var entities = testWorld.ServerWorld.EntityManager.Instantiate(prefab, ghostCount, Allocator.Persistent);

            testWorld.TickMultiple(3);
            var clientGhosts = testWorld.ClientWorlds[0].EntityManager.CreateEntityQuery(typeof(GhostInstance)).ToEntityArray(Allocator.Temp);
            Assert.IsTrue(clientGhosts.Length < ghostCount);
            Assert.IsTrue(0 < clientGhosts.Length);
            testWorld.Tick();
            clientGhosts = testWorld.ClientWorlds[0].EntityManager.CreateEntityQuery(typeof(GhostInstance)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(ghostCount, clientGhosts.Length);
        }

        [Test(Description = "Single world host's need to interpolate LocalToWorld's when the SimulationTickRate doesn't match the render rate, so this test ensures it does so (by moving a ghost instance via the prediction group).")]
        public async Task SingleWorldHost_Interpolation_Works([Values] FullTickSmoothingMode mode)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(UpdateInPredictionSystem));

            var ghostGameObject = new GameObject("Ghost");
            var ghostAuthoringComponent = ghostGameObject.AddComponent<GhostAuthoringComponent>();
            ghostAuthoringComponent.FullTickSmoothing = mode;
            ghostAuthoringComponent.DefaultGhostMode = GhostMode.Predicted;
            ghostGameObject.AddComponent<TestNetCodeAuthoring>().Converter = new GhostValueSerializerConverter();
            Assert.IsTrue(testWorld.CreateGhostCollection(ghostGameObject));

            testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);
            var clientServerTickRate = new ClientServerTickRate();
            clientServerTickRate.ResolveDefaults();
            clientServerTickRate.SimulationTickRate = 20;
            var ent = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            testWorld.ServerWorld.EntityManager.SetComponentData(ent, clientServerTickRate);

            var prefabCollection = testWorld.TryGetSingletonEntity<NetCodeTestPrefabCollection>(testWorld.ServerWorld);
            var prefab = testWorld.ServerWorld.EntityManager.GetBuffer<NetCodeTestPrefab>(prefabCollection)[0].Value;
            testWorld.Connect(dt: clientServerTickRate.SimulationFixedTimeStep);
            testWorld.GoInGame();

            var serverEnt = testWorld.ServerWorld.EntityManager.Instantiate(prefab);
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world =>
            {
                var localTransform = world.EntityManager.GetComponentData<LocalTransform>(serverEnt);
                localTransform.Position += world.Time.DeltaTime;
                localTransform = localTransform.RotateY(math.radians(world.Time.DeltaTime));
                world.EntityManager.SetComponentData(serverEnt, localTransform);
            };

            await SingleWorldHostSharedTest.ValidateHostInterpolation(testWorld, mode, () =>
                {
                    return testWorld.ServerWorld.EntityManager.GetComponentData<LocalTransform>(serverEnt);
                },
                () =>
                {
                    var l2w = testWorld.ServerWorld.EntityManager.GetComponentData<LocalToWorld>(serverEnt);
                    return new LocalTransform() { Position = l2w.Position, Rotation = l2w.Rotation };
                }
            );
        }

        [Test(Description = "Frames longer than the host's tick budget leave unsimulated time behind, full tick smoothing must not extrapolate past the last simulated tick with it.")]
        public void SingleWorldHost_FullTickSmoothing_NeverExtrapolatesPastTickBudget()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(UpdateInPredictionSystem));
            testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);
            var entityManager = testWorld.ServerWorld.EntityManager;
            var entity = entityManager.CreateEntity(typeof(GhostInstance), typeof(LocalTransform), typeof(LocalToWorld), typeof(NetcodeFullTickSmoothLocalToWorld));
            entityManager.SetComponentData(entity, LocalTransform.Identity);
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world =>
            {
                var localTransform = world.EntityManager.GetComponentData<LocalTransform>(entity);
                localTransform.Position.x += world.Time.DeltaTime;
                world.EntityManager.SetComponentData(entity, localTransform);
            };

            // no batching: one tick per frame, and frames three ticks long leave the host two ticks further behind every frame
            var tickRateEntity = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            var tickRate = entityManager.GetComponentData<ClientServerTickRate>(tickRateEntity);
            tickRate.ResolveDefaults();
            tickRate.MaxSimulationStepsPerFrame = 1;
            tickRate.MaxSimulationStepBatchSize = 1;
            entityManager.SetComponentData(tickRateEntity, tickRate);
            var previousTick = testWorld.GetSingleton<NetworkTime>(testWorld.ServerWorld).ServerTick;
            var previousSimulated = 0f;
            for (int frame = 0; frame < 16; frame++)
            {
                testWorld.Tick(3 * tickRate.SimulationFixedTimeStep);
                var networkTime = testWorld.GetSingleton<NetworkTime>(testWorld.ServerWorld);
                var context = $"frame {frame}, {networkTime.ToFixedString()}";
                Assert.AreEqual(1, networkTime.ServerTick.TicksSince(previousTick), $"test setup issue: every frame should simulate exactly one tick. {context}");
                previousTick = networkTime.ServerTick;
                var simulated = entityManager.GetComponentData<LocalTransform>(entity).Position.x;
                var smoothed = entityManager.GetComponentData<LocalToWorld>(entity).Position.x;
                if (frame > 0) // the first frame seeds the cache
                    Assert.That(smoothed, Is.InRange(previousSimulated, simulated), $"the smoothed transform should sit between the last two simulated ticks, never past the newest. {context}");
                previousSimulated = simulated;
            }
        }

        [Test(Description = "The smoothed transform must sit one tick behind real time however many full ticks a frame completes (25 fps completes up to three, past the one tick distance limit).")]
        public void FullTickSmoothing_DisplaysOneTickBehind([Values] bool isHost, [Values(25, 40, 60, 90)] int renderRate)
        {
            const float unitsPerTick = 2f;
            using var testWorld = isHost ? CreateHostWorld() : CreateClientFullTickSmoothingTestWorld(FullTickSmoothingMode.Interpolate, GhostMode.Predicted, simulationTickRate: 60, out _);
            var world = isHost ? testWorld.ServerWorld : testWorld.ClientWorlds[0];
            void MoveOnFullTicks(World updatedWorld)
            {
                if (testWorld.GetSingleton<NetworkTime>(updatedWorld).IsPartialTick)
                    return;
                foreach (var ghost in updatedWorld.EntityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp))
                {
                    var localTransform = updatedWorld.EntityManager.GetComponentData<LocalTransform>(ghost);
                    localTransform.Position.x += unitsPerTick * 60f * updatedWorld.Time.DeltaTime;
                    updatedWorld.EntityManager.SetComponentData(ghost, localTransform);
                }
            }
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += MoveOnFullTicks;
            if (isHost)
                testWorld.ServerWorld.EntityManager.SetComponentData(testWorld.ServerWorld.EntityManager.CreateEntity(typeof(GhostInstance), typeof(LocalTransform), typeof(LocalToWorld), typeof(NetcodeFullTickSmoothLocalToWorld)), LocalTransform.Identity);
            else
            {
                world.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += MoveOnFullTicks;
                testWorld.SpawnOnServer(0);
            }
            var frameDt = 1f / renderRate;
            testWorld.TickMultiple(32, frameDt); // spawn, seed the smoothing and let the client time sync settle

            var entity = world.EntityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).GetSingletonEntity();
            for (int frame = 0; frame < 24; frame++)
            {
                testWorld.Tick(frameDt);
                var networkTime = testWorld.GetSingleton<NetworkTime>(world);
                var fraction = isHost ? networkTime.InterpolationTickFraction : networkTime.IsPartialTick ? networkTime.ServerTickFraction : 0f;
                var simulated = world.EntityManager.GetComponentData<LocalTransform>(entity).Position.x;
                // within an ulp: clients come out one ulp off the analytic expectation, hosts exact
                Assert.That(world.EntityManager.GetComponentData<LocalToWorld>(entity).Position.x, Is.EqualTo(simulated - unitsPerTick * (1f - fraction)).Within(1).Ulps,
                    $"smoothed position should be one tick behind real time. frame {frame}, {networkTime.ToFixedString()}");
            }

            static NetCodeTestWorld CreateHostWorld()
            {
                var hostWorld = new NetCodeTestWorld();
                hostWorld.Bootstrap(includeNetCodeSystems: true, typeof(UpdateInPredictionSystem));
                hostWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);
                return hostWorld;
            }
        }

        static NetCodeTestWorld CreateClientFullTickSmoothingTestWorld(FullTickSmoothingMode smoothingMode, GhostMode ghostMode, int simulationTickRate, out Entity prefab, NetcodeConfig.PartialTickMode partialTickMode = NetcodeConfig.PartialTickMode.FullTicksOnly)
        {
            var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(UpdateInPredictionSystem));

            var ghostGameObject = new GameObject("Ghost");
            var ghostAuthoringComponent = ghostGameObject.AddComponent<GhostAuthoringComponent>();
            ghostAuthoringComponent.FullTickSmoothing = smoothingMode;
            ghostAuthoringComponent.DefaultGhostMode = ghostMode; // SupportedGhostModes stays All so instances can switch
            ghostGameObject.AddComponent<TestNetCodeAuthoring>().Converter = new GhostValueSerializerConverter();
            Assert.IsTrue(testWorld.CreateGhostCollection(ghostGameObject));

            testWorld.SetPartialTickMode(partialTickMode); // client smoothing only exists with FullTicksOnly
            testWorld.CreateWorlds(server: true, numClients: 1);
            var tickRateEntity = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            var clientServerTickRate = testWorld.ServerWorld.EntityManager.GetComponentData<ClientServerTickRate>(tickRateEntity);
            clientServerTickRate.ResolveDefaults();
            clientServerTickRate.SimulationTickRate = simulationTickRate;
            testWorld.ServerWorld.EntityManager.SetComponentData(tickRateEntity, clientServerTickRate);

            var prefabCollection = testWorld.TryGetSingletonEntity<NetCodeTestPrefabCollection>(testWorld.ServerWorld);
            prefab = testWorld.ServerWorld.EntityManager.GetBuffer<NetCodeTestPrefab>(prefabCollection)[0].Value;
            testWorld.Connect();
            testWorld.GoInGame();
            return testWorld;
        }

        // Same movement on both worlds, on full ticks only: this smoothing is meant for ghosts that don't move on partial ticks (like GhostBehaviour ghosts).
        // Register before the spawn so both sides agree from the ghost's first tick: registering later makes the client re-predict already
        // simulated ticks with movement, a correction the smoothing blends in over the next tick, which the exact checks wouldn't tolerate
        static void MoveGhostsOnFullTicks(NetCodeTestWorld testWorld, World world)
        {
            if (testWorld.GetSingleton<NetworkTime>(world).IsPartialTick)
                return;
            using var ghosts = world.EntityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp);
            foreach (var ghost in ghosts)
            {
                var localTransform = world.EntityManager.GetComponentData<LocalTransform>(ghost);
                localTransform.Position += world.Time.DeltaTime;
                world.EntityManager.SetComponentData(ghost, localTransform);
            }
        }

        [Test(Description = "With FullTicksOnly, client-side predicted ghosts only move on full ticks and can opt into visual smoothing (FullTickSmoothing). LocalToWorld should lerp between the last two fully predicted ticks on partial tick frames while LocalTransform stays tick accurate.")]
        public async Task ClientPrediction_FullTickSmoothing_Works([Values] FullTickSmoothingMode mode)
        {
            // ticking frames at 1/60 with a 30Hz sim rate makes half the client frames end on a partial tick
            using var testWorld = CreateClientFullTickSmoothingTestWorld(mode, GhostMode.Predicted, simulationTickRate: 30, out var prefab);
            var clientWorld = testWorld.ClientWorlds[0];
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);
            clientWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);

            testWorld.ServerWorld.EntityManager.Instantiate(prefab);
            testWorld.TickMultiple(16); // let the ghost spawn client-side and timings stabilize

            var clientGhosts = clientWorld.EntityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(1, clientGhosts.Length);
            var clientEnt = clientGhosts[0];

            Assert.That(clientWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt), Is.EqualTo(mode == FullTickSmoothingMode.Interpolate), "NetcodeFullTickSmoothLocalToWorld presence on the client entity should match the authoring setting");

            await SingleWorldHostSharedTest.ValidateClientFullTickSmoothing(testWorld, mode, clientWorld,
                () => clientWorld.EntityManager.GetComponentData<LocalTransform>(clientEnt),
                () =>
                {
                    var l2w = clientWorld.EntityManager.GetComponentData<LocalToWorld>(clientEnt);
                    return new LocalTransform() { Position = l2w.Position, Rotation = l2w.Rotation };
                });
        }

        [Test(Description = "With partial ticks enabled, prediction already moves the ghost every frame, so the per prefab FullTickSmoothing has no effect on clients: " +
                            "NetcodeFullTickSmoothLocalToWorld is stripped from client prefabs at runtime, instances never carry it (not even through a prediction switch) and LocalToWorld follows LocalTransform. " +
                            "Leaving it on would take the entity out of LocalToWorldSystem through its WriteGroup.")]
        public void ClientPrediction_FullTickSmoothing_NoEffectWithPartialTicks()
        {
            using var testWorld = CreateClientFullTickSmoothingTestWorld(FullTickSmoothingMode.Interpolate, GhostMode.Interpolated, simulationTickRate: 30, out var prefab, NetcodeConfig.PartialTickMode.PartialTicks);
            var clientWorld = testWorld.ClientWorlds[0];
            var entityManager = clientWorld.EntityManager;
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);
            clientWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);

            testWorld.ServerWorld.EntityManager.Instantiate(prefab);
            testWorld.TickMultiple(16);
            using var clientGhosts = entityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(1, clientGhosts.Length);
            var clientEnt = clientGhosts[0];
            using var smoothingPrefabs = entityManager.CreateEntityQuery(new EntityQueryBuilder(Allocator.Temp).WithAll<GhostPrefabMetaData, Prefab, NetcodeFullTickSmoothLocalToWorld>().WithOptions(EntityQueryOptions.IncludePrefab)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(0, smoothingPrefabs.Length, "partial ticks aren't known at conversion time, the client prefab is stripped at runtime instead");

            // switch to predicted: prediction switching only adds what the prefab still carries
            testWorld.GetSingletonRW<GhostPredictionSwitchingQueues>(clientWorld).ValueRW.ConvertToPredictedQueue.Enqueue(new ConvertPredictionEntry { TargetEntity = clientEnt, TransitionDurationSeconds = 0f });
            testWorld.Tick();
            Assert.IsTrue(entityManager.HasComponent<PredictedGhost>(clientEnt));
            int partialTickFrames = 0;
            for (int i = 0; i < 16; i++)
            {
                testWorld.Tick();
                var networkTime = testWorld.GetSingleton<NetworkTime>(clientWorld);
                if (networkTime.IsPartialTick)
                    partialTickFrames++;
                Assert.IsFalse(entityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt), $"predicted instances must not carry the smoothing component with partial ticks enabled. frame {i}");
                Assert.AreEqual(entityManager.GetComponentData<LocalTransform>(clientEnt).Position, entityManager.GetComponentData<LocalToWorld>(clientEnt).Position, $"LocalToWorld should follow the partial tick LocalTransform. frame {i}");
            }
            Assert.That(partialTickFrames, Is.GreaterThan(0), "test setup issue: no partial tick frames were produced");
        }

        [Test(Description = "A server correction rolls the client back and re-predicts ticks that were already captured as smoothing targets. Smoothing means the visual never jumps, " +
                            "so the targets are not refreshed for the re-predicted ticks: the next new full tick starts from the old Current (where the visual was heading) and blends " +
                            "towards the corrected state over one tick. Teleports above the Capture snap distance are the exception.")]
        public void ClientPrediction_FullTickSmoothing_BlendsCorrections()
        {
            using var testWorld = CreateClientFullTickSmoothingTestWorld(FullTickSmoothingMode.Interpolate, GhostMode.Predicted, simulationTickRate: 30, out var prefab);
            var clientWorld = testWorld.ClientWorlds[0];
            var serverEnt = testWorld.ServerWorld.EntityManager.Instantiate(prefab);
            testWorld.TickMultiple(16);

            using var clientGhosts = clientWorld.EntityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(1, clientGhosts.Length);
            var clientEnt = clientGhosts[0];
            Assert.IsTrue(clientWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt));

            // both sides move the same way for a while, building up captured smoothing targets away from the origin
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);
            clientWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);
            testWorld.TickMultiple(8);

            // stop moving and teleport server-side. The client can't predict this, it comes in as a rollback.
            // Below the 5m smoothing snap distance so the stale targets get lerped instead of snapped, and 4 round trips exactly through the 1/1000 position quantization
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback = null;
            clientWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback = null;
            var teleportPosition = new float3(0f, 0f, 4f);
            testWorld.ServerWorld.EntityManager.SetComponentData(serverEnt, LocalTransform.FromPosition(teleportPosition));

            float3 TickAccurate() => clientWorld.EntityManager.GetComponentData<LocalTransform>(clientEnt).Position;
            float3 Rendered() => clientWorld.EntityManager.GetComponentData<LocalToWorld>(clientEnt).Position;

            // the frame the correction lands on depends on the connection handshake timing (not stable run to run), so search for it, bounded.
            // The mover already stopped, so the tick accurate position before landing is the last full tick, where the visual was heading: the blend must start from there
            var preCorrectionPosition = TickAccurate();
            int frame = 0;
            for (; frame < 8 && !TickAccurate().Equals(teleportPosition); frame++)
                testWorld.Tick();
            Assert.That(frame, Is.LessThan(8), "test setup issue: the correction never reached the client");
            Assert.AreNotEqual(teleportPosition, preCorrectionPosition, "test setup issue: the correction landed before the teleport");

            // the rendered position keeps interpolating towards the pre-correction position until the next new full tick, then blends from there to the correction over one tick.
            // Same fraction choice as FullTickSmoothingSystem: a full tick frame displays the previous full tick
            int blendingFrames = 0;
            for (frame = 0; !Rendered().Equals(teleportPosition); frame++)
            {
                Assert.That(frame, Is.LessThan(6), "the blend should be over after the next two new full ticks");
                var rendered = Rendered();
                if (rendered.z > preCorrectionPosition.z)
                {
                    var networkTime = testWorld.GetSingleton<NetworkTime>(clientWorld);
                    Assert.AreEqual(math.lerp(preCorrectionPosition, teleportPosition, networkTime.IsPartialTick ? networkTime.ServerTickFraction : 0f), rendered, $"the rendered position should blend from the pre-correction position towards the correction. frame {frame}");
                    blendingFrames++;
                }
                else
                    Assert.AreEqual(0, blendingFrames, $"the rendered position should not go back once the blend started. frame {frame}");
                testWorld.Tick();
            }
            Assert.That(blendingFrames, Is.GreaterThan(0), "the blend should have been visible on at least one frame: the correction should not snap in");
        }

        [Test(Description = "NetcodeFullTickSmoothLocalToWorld is PredictedClient only: interpolated instances of a prefab with FullTickSmoothing enabled must not carry it " +
                            "(its LocalToWorld WriteGroup would take them out of LocalToWorldSystem for nothing), prediction switching adds and removes it. " +
                            "Prediction switching smoothing is a decaying offset on top of the ghost's base visual. With FullTickSmoothing that base is the interpolated LocalToWorld, " +
                            "not LocalTransform, and the transition starts from what was rendered last frame. Otherwise both switch directions hop by up to one tick of movement.")]
        public void ClientPrediction_FullTickSmoothing_ComposesWithPredictionSwitching()
        {
            using var testWorld = CreateClientFullTickSmoothingTestWorld(FullTickSmoothingMode.Interpolate, GhostMode.Interpolated, simulationTickRate: 60, out var prefab);
            var clientWorld = testWorld.ClientWorlds[0];
            var entityManager = clientWorld.EntityManager;
            testWorld.ServerWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);
            clientWorld.GetExistingSystemManaged<UpdateInPredictionSystem>().OnUpdateCallback += world => MoveGhostsOnFullTicks(testWorld, world);

            testWorld.ServerWorld.EntityManager.Instantiate(prefab);
            testWorld.TickMultiple(16);
            using var clientGhosts = entityManager.CreateEntityQuery(typeof(GhostInstance), typeof(LocalTransform)).ToEntityArray(Allocator.Temp);
            Assert.AreEqual(1, clientGhosts.Length);
            var clientEnt = clientGhosts[0];
            Assert.IsFalse(entityManager.HasComponent<PredictedGhost>(clientEnt), "test setup issue: the ghost should spawn interpolated");
            Assert.IsFalse(entityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt), "interpolated instances must not carry the full tick smoothing component");
            // without the component (and its WriteGroup), LocalToWorldSystem owns LocalToWorld
            Assert.AreEqual(entityManager.GetComponentData<LocalTransform>(clientEnt).Position, entityManager.GetComponentData<LocalToWorld>(clientEnt).Position, "LocalToWorld of an interpolated instance should follow its LocalTransform");

            // what FullTickSmoothingSystem displays this frame for a predicted instance
            float3 InterpolatedBase()
            {
                var networkTime = testWorld.GetSingleton<NetworkTime>(clientWorld);
                var cache = entityManager.GetComponentData<NetcodeFullTickSmoothLocalToWorld>(clientEnt);
                return math.lerp(cache.LastPosition, cache.CurrentPosition, networkTime.IsPartialTick ? networkTime.ServerTickFraction : 0f);
            }
            // SwitchPredictionSmoothingJob: base minus the decaying offset. InitialPosition holds the offset once the transition started (CurrentFactor > 0)
            float3 SwitchSmoothed(float3 basePosition)
            {
                var smoothing = entityManager.GetComponentData<SwitchPredictionSmoothing>(clientEnt);
                return basePosition - math.lerp(smoothing.InitialPosition, float3.zero, smoothing.CurrentFactor);
            }

            ref var switchingQueues = ref testWorld.GetSingletonRW<GhostPredictionSwitchingQueues>(clientWorld).ValueRW;

            // interpolated -> predicted: the transition must start from the rendered position and sit on top of our interpolation until it fades out
            var renderedBeforeSwitch = entityManager.GetComponentData<LocalToWorld>(clientEnt).Position;
            switchingQueues.ConvertToPredictedQueue.Enqueue(new ConvertPredictionEntry { TargetEntity = clientEnt, TransitionDurationSeconds = 0.25f });
            testWorld.Tick();
            Assert.IsTrue(entityManager.HasComponent<PredictedGhost>(clientEnt));
            Assert.IsTrue(entityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt), "switching to predicted should add the full tick smoothing component");
            Assert.IsTrue(entityManager.HasComponent<SwitchPredictionSmoothing>(clientEnt));
            // GhostUpdateSystem bumps GhostUpdateVersion after the switch and before TransformSystemGroup, so SkipVersion doesn't skip the switch frame
            Assert.That(entityManager.GetComponentData<SwitchPredictionSmoothing>(clientEnt).CurrentFactor, Is.GreaterThan(0f), "the transition should start on the switch frame");
            // the offset was computed against our interpolated base, starting from what was on screen before the switch
            Assert.AreEqual(InterpolatedBase() - renderedBeforeSwitch, entityManager.GetComponentData<SwitchPredictionSmoothing>(clientEnt).InitialPosition, "switch smoothing should start from the rendered position, offset from the interpolated base");
            int transitionFrames = 0;
            while (entityManager.HasComponent<SwitchPredictionSmoothing>(clientEnt))
            {
                Assert.AreEqual(SwitchSmoothed(InterpolatedBase()), entityManager.GetComponentData<LocalToWorld>(clientEnt).Position, $"switch smoothing should apply its offset on top of the interpolated base. transition frame {transitionFrames}");
                Assert.That(transitionFrames, Is.LessThan(60), "test setup issue: the transition never ended");
                testWorld.Tick();
                transitionFrames++;
            }
            // handed over: nothing to hop to, the visual is exactly our interpolation
            Assert.AreEqual(InterpolatedBase(), entityManager.GetComponentData<LocalToWorld>(clientEnt).Position, "after the transition the visual should be exactly the full tick smoothing");
            testWorld.TickMultiple(4);

            // predicted -> interpolated: our component goes away, the base is LocalTransform again, and the transition starts from our last rendered position
            renderedBeforeSwitch = entityManager.GetComponentData<LocalToWorld>(clientEnt).Position;
            switchingQueues.ConvertToInterpolatedQueue.Enqueue(new ConvertPredictionEntry { TargetEntity = clientEnt, TransitionDurationSeconds = 0.25f });
            testWorld.Tick();
            Assert.IsFalse(entityManager.HasComponent<PredictedGhost>(clientEnt));
            Assert.IsFalse(entityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientEnt), "switching back to interpolated should remove the full tick smoothing component");
            Assert.IsTrue(entityManager.HasComponent<SwitchPredictionSmoothing>(clientEnt));
            Assert.That(entityManager.GetComponentData<SwitchPredictionSmoothing>(clientEnt).CurrentFactor, Is.GreaterThan(0f), "the transition should start on the switch frame");
            Assert.AreEqual(entityManager.GetComponentData<LocalTransform>(clientEnt).Position - renderedBeforeSwitch, entityManager.GetComponentData<SwitchPredictionSmoothing>(clientEnt).InitialPosition, "switch smoothing should start from the rendered position, offset from LocalTransform");
            Assert.AreEqual(SwitchSmoothed(entityManager.GetComponentData<LocalTransform>(clientEnt).Position), entityManager.GetComponentData<LocalToWorld>(clientEnt).Position);
        }

        [Test]
        public void SingleWorldHost_ErrorOnHostConnect()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(GenericExecuteOnUpdateSystem));
            testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);

            Assert.IsTrue(testWorld.ServerWorld.IsHost());

            var driver = testWorld.GetSingletonRW<NetworkStreamDriver>(testWorld.ServerWorld).ValueRW;
            var endpoint = NetworkEndpoint.LoopbackIpv4.WithPort(7979);

            try
            {
                driver.Connect(testWorld.ServerWorld.EntityManager, endpoint);
                Assert.Fail("Connecting a host world should throw an exception");
            }
            catch (InvalidOperationException e)
            {
                Assert.IsTrue(e.Message.Contains("You cannot call Connect on a NetworkStreamDriver in a server or host world."), $"invalid exception message, got '{e.Message}'");
            }

            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void SingleWorldHost_ErrorOnHostDisconnect()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(includeNetCodeSystems: true, typeof(GenericExecuteOnUpdateSystem));
            testWorld.CreateWorlds(server: false, numClients: 0, numHostWorlds: 1);

            Assert.IsTrue(testWorld.ServerWorld.IsHost());

            var driver = testWorld.GetSingletonRW<NetworkStreamDriver>(testWorld.ServerWorld).ValueRW;

            try
            {
                driver.Disconnect(testWorld.ServerWorld.EntityManager, Entity.Null);
                Assert.Fail("Disconnecting a host world should throw an exception");
            }
            catch (InvalidOperationException e)
            {
                Assert.IsTrue(
                    e.Message.Contains("Note that in host worlds, there is no NetworkStreamConnection"),
                    "Unexpected error message: " + e.Message);
            }

            LogAssert.NoUnexpectedReceived();
        }
    }
}
