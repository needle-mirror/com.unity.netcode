using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Netcode.NetcodeTime;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Unity.Netcode.Tests
{
    internal class PredictionTests
    {
        [Test]
        [Category(NetcodeTestCategories.Foundational)]
        [Category(NetcodeTestCategories.Smoke)]
        public async Task TestPredictionUpdateWithInput()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            // Test if PredictionUpdate is called with the right timings
            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "Prediction", autoRegister: false, typeof(PredictionTestBehaviour));
            var authoring = prefab.GetComponent<GhostObject>();
            authoring.SupportedGhostModes = GhostModeMask.All;
            authoring.DefaultGhostMode = GhostMode.OwnerPredicted;
            authoring.HasOwner = true;
            authoring.SupportAutoCommandTarget = true;
            Netcode.RegisterPrefab(prefab);

            var serverObj = GameObject.Instantiate(prefab).GetComponent<PredictionTestBehaviour>();
            serverObj.Ghost.OwnerNetworkId = testWorld.ClientWorlds[0].LocalConnection.NetworkId;
            serverObj.name = "PredictionObjectForTest";
            await testWorld.TickMultipleAsync(6);
            var clientObj = GameObject.FindObjectsByType<PredictionTestBehaviour>().Where(g => !g.Ghost.IsPrefab()).First(x => x != serverObj);
            Assert.That(clientObj.Ghost.World.IsClient());

            Assert.That(serverObj.Ghost.OwnerNetworkId, Is.EqualTo(testWorld.ClientWorlds[0].LocalConnection.NetworkId));
            Assert.That(clientObj.Ghost.OwnerNetworkId, Is.EqualTo(testWorld.ClientWorlds[0].LocalConnection.NetworkId));

            clientObj.ValueForInput = 0;
            int nbTicks = 10;
            await testWorld.TickMultipleAsync(nbTicks);

            Assert.That(clientObj.ValueForInput, Is.EqualTo(nbTicks));
            // local prediction works. nbTicks - 1: input gathered this frame is first simulated on the next frame's full tick,
            // since the frame's trailing partial tick isn't run (NetcodeConfig.PartialTickMode.FullTicksOnly, the GameObject test default)
            Assert.That(clientObj.PredictedValue, Is.EqualTo(nbTicks - 1));
            // server sees an updated value coming from the input
            Assert.That(serverObj.PredictedValue, Is.EqualTo(nbTicks - 4), "no updates on server side"); // todo does 4 ticks make sense for the input to
            // reach the server and be processed?
        }

        [Test]
        public async Task TestBasicPredictionWorks()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("exception in prediction loop");

            var serverHelper = GameObject.Instantiate(prefab);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientHelper = PredictionCallbackHelper.ClientInstances[0];

            void OnPrediction(GameObject go)
            {
                var callbackHelper = go.GetComponent<PredictionCallbackHelper>();
                callbackHelper.SomeGhostField.Value += 1;
            }

            void OnFixedPrediction(GameObject go)
            {
                go.GetComponent<PredictionCallbackHelper>().SomeBridgedVar.ValueAsRef.value += 1;
            }

            serverHelper.OnPredictionEvent += OnPrediction;
            clientHelper.OnPredictionEvent += OnPrediction;
            serverHelper.OnFixedPredictionEvent += OnFixedPrediction;
            clientHelper.OnFixedPredictionEvent += OnFixedPrediction;

            await testWorld.TickMultipleAsync(30);

            Assert.AreEqual(30, serverHelper.SomeGhostField.Value);
            // would be +4 with partial ticks, the frame's trailing partial tick isn't run with FullTicksOnly (the GameObject test default)
            Assert.AreEqual(30 + 3, clientHelper.SomeGhostField.Value);
            Assert.AreEqual(30, serverHelper.SomeBridgedVar.Read().value);
            Assert.AreEqual(30+3, clientHelper.SomeBridgedVar.Read().value, "fixed step skips partial ticks");

            var secondServerGhost = GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(3);
            var secondClientGhost = PredictionCallbackHelper.ClientInstances[1];

            secondServerGhost.OnPredictionEvent += OnPrediction;
            secondClientGhost.OnPredictionEvent += OnPrediction;
            secondServerGhost.OnFixedPredictionEvent += OnFixedPrediction;
            secondClientGhost.OnFixedPredictionEvent += OnFixedPrediction;

            GameObject.Destroy(serverHelper);
            await testWorld.TickMultipleAsync(30); // make sure destroying one of the predicted ghosts doesn't mess with the other ones.

            Assert.AreEqual(30, secondServerGhost.SomeGhostField.Value);
            Assert.AreEqual(30 + 3, secondClientGhost.SomeGhostField.Value);
            Assert.AreEqual(30, secondServerGhost.SomeBridgedVar.Read().value);
            Assert.AreEqual(30+3, secondClientGhost.SomeBridgedVar.Read().value, "fixed step skips partial ticks");
        }

        [Test(Description = "PredictionUpdate follows the project wide NetcodeConfig.PartialTickModeSelection: with FullTicksOnly (the default for projects created with 7.0+) partial prediction ticks never call into GhostBehaviours, with PartialTicks they do. Refer to NetworkTime.IsPartialTick")]
        public async Task PredictionUpdate_FollowsPartialTickMode([Values] NetcodeConfig.PartialTickMode partialTickMode)
        {
            const int frameRate = 60;
            const float dt = 1f / frameRate;
            const int tickRate = 30; // ticking frames at 1/60 with a 30Hz sim rate makes half the client frames end on a partial tick

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(partialTickMode: partialTickMode);

            var configEntity = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            var clientServerTickRate = new ClientServerTickRate();
            clientServerTickRate.ResolveDefaults();
            clientServerTickRate.SimulationTickRate = tickRate;
            testWorld.ServerWorld.EntityManager.SetComponentData(configEntity, clientServerTickRate);

            // maxSteps bumped since the server only ticks every other frame at this dt/tick rate combination
            await testWorld.ConnectAsync(enableGhostReplication: true, dt: dt, maxSteps: 16);

            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("full ticks only");
            GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(8, dt); // the server only ticks every other frame at 30Hz, 4 frames isn't enough for the ghost to reach the client
            var clientHelper = PredictionCallbackHelper.ClientInstances[0];

            int clientNewFullTicks = 0;
            int clientPartialTicks = 0;
            clientHelper.OnPredictionEvent += go =>
            {
                if (Netcode.Time.IsPartialTick)
                {
                    clientPartialTicks++;
                    Assert.That(Netcode.DeltaTime, Is.LessThan(1f / tickRate), "a partial tick should receive a fraction of the tick deltaTime");
                    return;
                }
                // no prediction step batching in this test (MaxPredictionStepBatchSize defaults are 1), so dt must be exactly one tick.
                // This also catches partial tick deltaTimes leaking in
                Assert.That(Netcode.DeltaTime, Is.EqualTo(1f / tickRate), "PredictionUpdate should receive the full tick deltaTime");
                if (Netcode.Time.IsFirstTimeFullyPredictingTick)
                    clientNewFullTicks++;
            };

            int partialTickFrames = 0;
            const int frameCount = 32;
            for (int i = 0; i < frameCount; i++)
            {
                await testWorld.TickAsync(dt);
                if (testWorld.GetSingleton<NetworkTime>(testWorld.ClientWorlds[0]).IsPartialTick)
                    partialTickFrames++;
                Assert.IsTrue(testWorld.ClientWorlds[0].EntityManager.IsComponentEnabled<Simulate>(clientHelper.Ghost.Entity), $"Simulate should always be re-enabled outside the prediction loop (frame {i})");
            }

            Assert.That(partialTickFrames, Is.GreaterThan(0), "test setup issue: no partial tick frames were produced, so this test isn't testing anything");
            const int expectedNewFullTicks = frameCount * tickRate / frameRate;
            Assert.That(clientNewFullTicks, Is.EqualTo(expectedNewFullTicks), "PredictionUpdate should run exactly once per new full tick");
            if (partialTickMode == NetcodeConfig.PartialTickMode.FullTicksOnly)
                Assert.AreEqual(0, clientPartialTicks, "client PredictionUpdate ran on a partial tick");
            else
                Assert.AreEqual(partialTickFrames, clientPartialTicks, "with partial ticks enabled, every partial tick frame should call PredictionUpdate once for its partial tick");
        }

        [Test]
        public async Task TestExceptionInPredictionLoop()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            // Test if PredictionUpdate has exception, that it fails gracefully
            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("exception in prediction loop", autoRegister: false);
            prefab.GetComponent<GhostObject>().HasOwner = true;

            Netcode.RegisterPrefab(prefab.gameObject);
            var serverObj = GameObject.Instantiate(prefab);
            var serverObj2 = GameObject.Instantiate(prefab);
            serverObj.GetComponent<GhostObject>().OwnerNetworkId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            serverObj2.GetComponent<GhostObject>().OwnerNetworkId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientObj = PredictionCallbackHelper.ClientInstances[0];
            Assert.That(clientObj.Ghost.World.IsClient());
            var clientObj2 = PredictionCallbackHelper.ClientInstances[1];
            Assert.That(clientObj2.Ghost.World.IsClient());
            Assert.That(clientObj, Is.Not.EqualTo(clientObj2));

            var exceptionToExpect = "normal expected exception in prediction loop";
            var executionCount = 0;
            void ExceptionInPrediction(GameObject self)
            {
                if (self.GetComponent<GhostObject>().NetworkTime.IsFirstTimeFullyPredictingTick)
                {
                    executionCount++;
                    throw new Exception(exceptionToExpect);
                }
            }

            void ExceptionInInputLoop(GameObject _)
            {
                executionCount++;
                throw new Exception(exceptionToExpect);
            }
            clientObj.OnPredictionEvent += ExceptionInPrediction;
            clientObj2.OnPredictionEvent += ExceptionInPrediction;
            clientObj.OnInputEvent += ExceptionInInputLoop;
            clientObj2.OnInputEvent += ExceptionInInputLoop;
            serverObj.OnPredictionEvent += ExceptionInPrediction;
            serverObj2.OnPredictionEvent += ExceptionInPrediction;
            int expectedExceptionCount = 6;
            for (int i = 0; i < expectedExceptionCount; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex($".*Exception: {exceptionToExpect}.*"));
            }
            await testWorld.TickAsync();
            Assert.That(executionCount, Is.EqualTo(expectedExceptionCount)); // make sure both predicted update ran and that one exception didn't affect the other object's loop
        }

        [Test(Description = "we have some logic that early returns if there's no Prediction update, so testing this doesn't mess with behaviours that do have an update")]
        public async Task Mix_WithAndWithout_PredictionUpdate_Works()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);

            // 2 GhostBehaviour each with a PredictionUpdate
            var prefabYesYes = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction test yesyes", autoRegister: false);
            prefabYesYes.gameObject.AddComponent<GhostBehaviourA>();

            // 2 GhostBehaviours, only 1 with a PredictionUpdate
            var prefabYesNo = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction test yesno", autoRegister: false);
            prefabYesNo.gameObject.AddComponent<BehaviourAllData>();

            // 1 GhostBehaviour, no PredictionUpdate
            var prefabNo = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction test no", autoRegister: false).gameObject;
            Object.DestroyImmediate(prefabNo.GetComponent<PredictionCallbackHelper>(), allowDestroyingAssets: true);
            prefabNo.gameObject.AddComponent<BehaviourAllData>();

            // No GhostBehaviour, just a GhostObject
            var prefabZeroBehaviour = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction test zero", autoRegister: false).gameObject;
            Object.DestroyImmediate(prefabZeroBehaviour.GetComponent<PredictionCallbackHelper>(), allowDestroyingAssets: true);

            Netcode.RegisterPrefab(prefabYesYes.gameObject);
            Netcode.RegisterPrefab(prefabYesNo.gameObject);
            Netcode.RegisterPrefab(prefabNo.gameObject);
            Netcode.RegisterPrefab(prefabZeroBehaviour.gameObject);

            var serverZero = GameObject.Instantiate(prefabZeroBehaviour);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientZero = GameObject.FindObjectsByType<GhostObject>().Where(ghost => !ghost.IsPrefab()).First(ghost => ghost.IsClient);

            var serverNo = GameObject.Instantiate(prefabNo).GetComponent<BehaviourAllData>();
            await testWorld.TickMultipleAsync(4);
            var clientNo = GameObject.FindObjectsByType<BehaviourAllData>().Where(g => !g.Ghost.IsPrefab()).First(data => data.Ghost.IsClient);

            var serverYesNo = GameObject.Instantiate(prefabYesNo);
            await testWorld.TickMultipleAsync(4);
            var clientYesNo = PredictionCallbackHelper.ClientInstances[0];

            var serverYesYes = GameObject.Instantiate(prefabYesYes);
            await testWorld.TickMultipleAsync(4);
            var clientYesYes = PredictionCallbackHelper.ClientInstances[1];

            void OnPrediction(GameObject go)
            {
                var callbackHelper = go.GetComponent<PredictionCallbackHelper>();
                callbackHelper.SomeGhostField.Value += 1;
            }

            serverYesYes.OnPredictionEvent += OnPrediction;
            serverYesYes.GetComponent<GhostBehaviourA>().OnPredictionEvent += OnPrediction;
            clientYesYes.OnPredictionEvent += OnPrediction;
            clientYesYes.GetComponent<GhostBehaviourA>().OnPredictionEvent += OnPrediction;

            serverYesNo.OnPredictionEvent += OnPrediction;
            clientYesNo.OnPredictionEvent += OnPrediction;

            await testWorld.TickMultipleAsync(30);

            Assert.AreEqual(60, serverYesYes.SomeGhostField.Value);
            // +3 x 2 (two behaviours). Would be +4 with partial ticks, see TestBasicPredictionWorks
            Assert.AreEqual(60 + 6, clientYesYes.SomeGhostField.Value);

            Assert.AreEqual(30, serverYesNo.SomeGhostField.Value);
            Assert.AreEqual(30 + 3, clientYesNo.SomeGhostField.Value);

            var serverZeroGhost = serverZero.GetComponent<GhostObject>();
            Assert.IsFalse(serverZeroGhost.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(serverZeroGhost.Entity));
            Assert.IsFalse(clientZero.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(clientZero.Entity));
            Assert.IsFalse(serverNo.Ghost.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(serverNo.Ghost.Entity));
            Assert.IsFalse(clientNo.Ghost.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(clientNo.Ghost.Entity));
            Assert.IsTrue(serverYesNo.Ghost.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(serverYesNo.Ghost.Entity));
            Assert.IsTrue(clientYesNo.Ghost.World.EntityManager.HasComponent<GhostBehaviour.GhostBehaviourHasUpdate>(clientYesNo.Ghost.Entity));
        }

        [Test(Description = "make sure that enabling a GhostBehaviour mid replay does indeed reenable its prediction update (and that it doesn't stay stuck disabled)")]
        public async Task TestEnableDisable_GhostBehaviour_DifferentTick_SameFrame()
        {
            await using var testWorld = new NetCodeTestWorld();
            testWorld.DriverSimulatedDelay = 100;
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true, maxSteps: 100);

            // 2 GhostBehaviour each with a PredictionUpdate. Pin history to max; the NETCODE_SNAPSHOT_HISTORY_SIZE_* defines would otherwise shift the send cadence.
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("PredHelper", autoRegister: true, snapshotHistorySize: (byte)GhostSystemConstants.MaxSnapshotHistorySize);

            var server1 = GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(30);
            var client1 = PredictionCallbackHelper.ClientInstances[0];
            var server2 = GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(30);
            var client2 = PredictionCallbackHelper.ClientInstances[1];
            client2.enabled = false;

            int ticksToWait = 3;
            client1.OnPredictionEvent += o =>
            {
                if (--ticksToWait <= 0)
                    client2.enabled = true; // enable the other ghost after a few ticks
                client1.SomeGhostField.Value++; // still increment myself for sanity checking
            };
            client2.OnPredictionEvent += o =>
            {
                client2.SomeGhostField.Value++; // only gets executed when client1 enables me
            };
            await testWorld.TickMultipleAsync(1);
            // 17: full resim ticks in the frame (100ms simulated delay), the trailing partial tick isn't run with FullTicksOnly (the GameObject test default)
            Assert.AreEqual(17, client1.SomeGhostField.Value, "sanity check failed, not getting the expected number of ticks");
            Assert.AreEqual(14, client2.SomeGhostField.Value);
        }

        [Test]
        public async Task PredictionUpdateRespectScriptExecutionOrder()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            var prefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "Prediction", autoRegister: false,
                typeof(GhostBehaviourA), typeof(GhostBehaviourB));
            var authoring = prefab.GetComponent<GhostObject>();
            authoring.SupportedGhostModes = GhostModeMask.All;
            authoring.DefaultGhostMode = GhostMode.OwnerPredicted;
            authoring.HasOwner = true;
            authoring.SupportAutoCommandTarget = false;
            Netcode.RegisterPrefab(prefab);
            await testWorld.ConnectAsync(enableGhostReplication: true);

            var update = new List<MonoBehaviour>();
            var predictionUpdate = new List<MonoBehaviour>();
            var serverObjects = new GhostObject[5];
            for (int i = 0; i < 5; ++i)
            {
                var serverObj = GameObject.Instantiate(prefab).GetComponent<GhostBehaviourWithPriority>();
                foreach (var c in serverObj.GetComponents<GhostBehaviourWithPriority>())
                {
                    c.update = update;
                    c.predictionUpdate = predictionUpdate;
                }
                //awake the GhostBehaviours and GhostObject, because mock start as disabled.
                serverObj.Ghost.OwnerNetworkId = testWorld.ClientWorlds[0].LocalConnection.NetworkId;
                serverObj.name = $"Ghost{i}";
                serverObjects[i] = serverObj.Ghost;
            }
            //Run some ticks to get everything stable. So on average the client should do 4 tick of prediction later
            await testWorld.TickMultipleAsync(32);

            var clientUpdate = new List<MonoBehaviour>();
            var clientPredictionUpdate = new List<MonoBehaviour>();
            //we should have 5 ghost client-side
            var clientObjects = GameObject.FindObjectsByType<GhostObject>(FindObjectsInactive.Exclude)
                .Where(go=>!go.World.IsServer() && !go.IsPrefab()).ToArray();
            Assert.AreEqual(5, clientObjects.Length);
            for (int i = 0; i < 5; ++i)
            {
                foreach (var c in clientObjects[i].GetComponents<GhostBehaviourWithPriority>())
                {
                    c.update = clientUpdate;
                    c.predictionUpdate = clientPredictionUpdate;
                }
            }
            for (int i = 0; i < 5; ++i)
            {
                Assert.AreEqual(100, Netcode.Instance.GhostBehaviourTypeManager.GhostBehaviourInfos[typeof(GhostBehaviourA)].ScriptSortOrder);
                Assert.AreEqual(200, Netcode.Instance.GhostBehaviourTypeManager.GhostBehaviourInfos[typeof(GhostBehaviourB)].ScriptSortOrder);
                Assert.AreEqual(100, Netcode.Instance.GhostBehaviourTypeManager.GhostBehaviourInfos[typeof(GhostBehaviourA)].ScriptSortOrder);
                Assert.AreEqual(200, Netcode.Instance.GhostBehaviourTypeManager.GhostBehaviourInfos[typeof(GhostBehaviourB)].ScriptSortOrder);
                //bucket  0 - > default bucket
                //bucket  1 - > first bucket (that in this case is 100)
                //bucket  2 - > first bucket (that in this case is 200)
                int bhvrAIndex = 0;
                int bhvrBIndex = 1;
                var allServerInfo = testWorld.ServerWorld.EntityManager.GetComponentData<GhostBehaviour.GhostBehaviourTracking>(serverObjects[i].Entity).allBehaviourTypeInfo;
                var allClientInfo = testWorld.ClientWorlds[0].EntityManager.GetComponentData<GhostBehaviour.GhostBehaviourTracking>(clientObjects[i].Entity).allBehaviourTypeInfo;

                // TODO-next@sanity this test is flaky, any sample side GhostBehaviour with a sort between 100 and 200 will make this test fail. For our own sanity, we should have a way to only include scripts relevant to a given test. same as we're doing with systems.
                var baseBucket = allServerInfo[bhvrAIndex].UpdateBucket;
                Assert.That(baseBucket, Is.Not.EqualTo(0));
                Assert.AreEqual(baseBucket + 1, allServerInfo[bhvrBIndex].UpdateBucket);
                Assert.AreEqual(baseBucket, allClientInfo[bhvrAIndex].UpdateBucket);
                Assert.AreEqual(baseBucket + 1, allClientInfo[bhvrBIndex].UpdateBucket);
            }
            update.Clear();
            predictionUpdate.Clear();
            clientUpdate.Clear();
            clientPredictionUpdate.Clear();
            await testWorld.TickMultipleAsync(1);

            //server expect: 5 mono1, 5 mono2, 5 mono3
            Assert.AreEqual(5*2, update.Count);
            Assert.AreEqual(5*2, predictionUpdate.Count);
            for (int i = 0; i < update.Count; ++i)
            {
                if(i<5)
                    Assert.IsTrue(update[i].GetType() == typeof(GhostBehaviourA));
                else if(i<10)
                    Assert.IsTrue(update[i].GetType() == typeof(GhostBehaviourB));
            }
            for (int i = 0; i < predictionUpdate.Count; ++i)
            {
                if(i<5)
                    Assert.IsTrue(predictionUpdate[i].GetType() == typeof(GhostBehaviourA));
                else if(i<10)
                    Assert.IsTrue(predictionUpdate[i].GetType() == typeof(GhostBehaviourB));
            }
            Assert.AreEqual(5*2, clientUpdate.Count);
            for (int i = 0; i < update.Count; ++i)
            {
                if(i<5)
                    Assert.IsTrue(clientUpdate[i].GetType() == typeof(GhostBehaviourA));
                else if(i<10)
                    Assert.IsTrue(clientUpdate[i].GetType() == typeof(GhostBehaviourB));

            }
            //expect 3 full prediction ticks (latency + slack). The frame's trailing partial tick isn't run with FullTicksOnly (the GameObject test default)
            Assert.AreEqual(5 * 2 * 3, clientPredictionUpdate.Count);
            for (int i = 0; i < predictionUpdate.Count; ++i)
            {
                if(i<5)
                    Assert.IsTrue(clientPredictionUpdate[i].GetType() == typeof(GhostBehaviourA));
                else if(i<10)
                    Assert.IsTrue(clientPredictionUpdate[i].GetType() == typeof(GhostBehaviourB));
            }
        }

        [Test]
        public async Task TestCanCall_NetworkTime_FromPrediction()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction");
            var serverHelper = GameObject.Instantiate(prefab);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientHelper = PredictionCallbackHelper.ClientInstances[0];

            void OnServerHelperOnOnPredictionEvent(GameObject o)
            {
                var helper = o.GetComponent<PredictionCallbackHelper>();
                var em = helper.Ghost.World.EntityManager;
                var networkTime = em.CreateEntityQuery(typeof(NetworkTime)).GetSingleton<NetworkTime>();
                if (!em.CreateEntityQuery(typeof(ClientTickRate))
                        .TryGetSingleton<ClientTickRate>(out var clientTickRate))
                {
                    clientTickRate = NetcodeConfig.Global.ClientTickRate;
                }
                if (!em.CreateEntityQuery(typeof(ClientServerTickRate))
                        .TryGetSingleton<ClientServerTickRate>(out var clientServerTickRate))
                {
                    clientServerTickRate = NetcodeConfig.Global.ClientServerTickRate;
                }                Assert.AreEqual(networkTime.ServerTick, Netcode.Time.ServerTick);
                Assert.AreEqual(networkTime.ServerTick, Netcode.Tick);
                Assert.AreEqual(networkTime.InterpolationTick, Netcode.InterpolationTick);
                Assert.AreEqual(clientTickRate, Netcode.ClientTickRate);
                Assert.AreEqual(clientServerTickRate, Netcode.ClientServerTickRate);
                Assert.AreEqual(networkTime.IsInPredictionLoop, Netcode.Time.IsInPredictionLoop);
            }

            serverHelper.OnPredictionEvent += OnServerHelperOnOnPredictionEvent;
            clientHelper.OnPredictionEvent += OnServerHelperOnOnPredictionEvent;
            await testWorld.TickMultipleAsync(30);
        }

        [Test]
        public async Task TestDisabledBehaviour_StillWaitsForStart()
        {
            // The didStart check for running prediction means if a GhostBehaviour starts disabled and we enable it in the next prediction update from another ghost behaviour, we'd need to make sure the order is respected there, even if part of the ghost has already been activated. (so for example if GhostObject is enabled already and only this specific behaviour is disabled, we'd need to make sure it's the behaviour's didStart that's checked, and not the GhostObject's)

            await using var testWorld = new NetCodeTestWorld();
            testWorld.DriverSimulatedDelay = 100;
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true, maxSteps: 100);
            var prefabMonobehaviour = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("prediction");
            var activator = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("activator");

            bool serverPredictionCalled = false;
            bool serverStartCalled = false;
            bool clientPredictionCalled = false;
            bool clientStartCalled = false;

            prefabMonobehaviour.CallbackHolder.OnPrediction += o =>
            {
                var ghost = o.GetComponent<GhostObject>();
                if (ghost.IsServer)
                {
                    serverPredictionCalled = true;
                    Assert.IsTrue(serverStartCalled);
                }
                if (ghost.IsClient) // both can be true for host
                {
                    clientPredictionCalled = true;
                    Assert.IsTrue(clientStartCalled);
                }
            };
            prefabMonobehaviour.CallbackHolder.OnStart += o =>
            {
                var ghost = o.GetComponent<GhostObject>();
                if (ghost.IsServer)
                {
                    serverStartCalled = true;
                    Assert.IsFalse(serverPredictionCalled);
                }
                if (ghost.IsClient) // both can be true for host
                {
                    clientStartCalled = true;
                    Assert.IsFalse(clientPredictionCalled);
                }
            };
            prefabMonobehaviour.enabled = false;
            var serverHelper = GameObject.Instantiate(prefabMonobehaviour);
            await testWorld.TickMultipleAsync(32);
            var clientHelper = GameObject.FindObjectsByType<PredictionCallbackHelper>(findObjectsInactive: FindObjectsInactive.Include).Where(ghost => !ghost.Ghost.IsPrefab()).First(o => o.Ghost.IsClient);

            Assert.IsFalse(clientStartCalled);
            Assert.IsFalse(clientPredictionCalled);
            Assert.IsFalse(serverStartCalled);
            Assert.IsFalse(serverPredictionCalled);

            var serverActivator = GameObject.Instantiate(activator);
            await testWorld.TickMultipleAsync(32);
            var clientActivator = PredictionCallbackHelper.ClientInstances[1];
            // another ghost sets this ghost behaviour enabled during prediction.
            clientActivator.OnPredictionEvent += o =>
            {
                clientHelper.enabled = true;
            };

            await testWorld.TickMultipleAsync(2);

            Assert.IsTrue(clientStartCalled);
            Assert.IsTrue(clientPredictionCalled);
        }

        [Test(Description = "GameObject version of the SingleWorldHostTests.SingleWorldHost_Interpolation_Works ECS version")]
        public async Task SingleWorldHost_Interpolation_Works([Values] FullTickSmoothingMode mode)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(serverCount:0, clientCount:0, singleWorldHostCount:1);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("host smooth", autoRegister: false);
            var ghostPrefab = prefab.GetComponent<GhostObject>();
            ghostPrefab.FullTickSmoothing = mode;
            ghostPrefab.DefaultGhostMode = GhostMode.Predicted;
            Netcode.RegisterPrefab(ghostPrefab.gameObject);

            var settingsEntity = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            var clientServerTickRate = new ClientServerTickRate();
            clientServerTickRate.ResolveDefaults();
            clientServerTickRate.SimulationTickRate = 20;
            testWorld.ServerWorld.EntityManager.SetComponentData(settingsEntity, clientServerTickRate);

            await testWorld.ConnectAsync(enableGhostReplication: true, dt: clientServerTickRate.SimulationFixedTimeStep);

            Assert.AreEqual(20, testWorld.GetSingleton<ClientServerTickRate>(testWorld.ServerWorld).SimulationTickRate);

            await testWorld.TickMultipleAsync(3); // position ourselves at the same starting point as the ECS version of the test

            var serverGO = GameObject.Instantiate(prefab);

            serverGO.OnPredictionEvent += o =>
            {
                o.transform.localPosition += Vector3.one * Netcode.DeltaTime;
                o.transform.Rotate(Vector3.up, math.radians(Netcode.DeltaTime));
            };

            var hasSmoothComponent = testWorld.ServerWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(serverGO.Ghost.Entity);
            Assert.That(hasSmoothComponent, Is.EqualTo(mode == FullTickSmoothingMode.Interpolate), $"NetcodeFullTickSmoothLocalToWorld presence should match mode={mode}");

            await SingleWorldHostSharedTest.ValidateHostInterpolation(testWorld, mode, () => serverGO.Ghost.GhostTransform.Read(),
                () => new LocalTransform() { Position = serverGO.transform.position, Rotation = serverGO.transform.rotation});
        }

        [Test(Description = "GameObject version of SingleWorldHostTests.ClientPrediction_FullTickSmoothing_Works. With FullTicksOnly, predicted ghosts only move on full ticks, so client-side predicted ones can opt into smoothing (FullTickSmoothing), which lerps their rendered transform between the last two full ticks. Inside the prediction loop the GameObject transform must stay tick accurate (lerped vs tick transform flip flop).")]
        public async Task ClientPrediction_FullTickSmoothing_Works([Values] FullTickSmoothingMode mode)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            var configEntity = testWorld.TryGetSingletonEntity<ClientServerTickRate>(testWorld.ServerWorld);
            var clientServerTickRate = testWorld.ServerWorld.EntityManager.GetComponentData<ClientServerTickRate>(configEntity);
            clientServerTickRate.ResolveDefaults();
            clientServerTickRate.SimulationTickRate = 30; // ticking frames at 1/60 with a 30Hz sim rate makes half the client frames end on a partial tick
            testWorld.ServerWorld.EntityManager.SetComponentData(configEntity, clientServerTickRate);
            await testWorld.ConnectAsync(enableGhostReplication: true, maxSteps: 16); // the server only ticks every other frame at 30Hz, the handshake needs more than the default 7 steps

            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("client smooth", autoRegister: false);
            prefab.GetComponent<GhostObject>().FullTickSmoothing = mode; // GhostBehaviour.Ghost is only resolved in Awake, not on the prefab asset
            Netcode.RegisterPrefab(prefab.gameObject);

            // Same movement on both sides, hooked up before the spawn so they agree from the ghost's first tick: registering it later makes the client
            // re-predict already simulated ticks with movement, a misprediction the smoothing blends in over the next tick instead of refreshing its targets.
            // CallbackHolder.OnPrediction fires after OnPredictionEvent, so the flip flop check below still sees the pre-move state.
            prefab.CallbackHolder.OnPrediction += o => o.transform.localPosition += Vector3.one * Netcode.DeltaTime;

            var serverGO = GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(8);
            var clientGO = PredictionCallbackHelper.ClientInstances[0];
            var clientWorld = testWorld.ClientWorlds[0];

            Assert.That(clientWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientGO.Ghost.Entity),
                Is.EqualTo(mode == FullTickSmoothingMode.Interpolate), "NetcodeFullTickSmoothLocalToWorld presence on the client entity should match the authoring setting");
            // dedicated servers never render, a host does and smooths its own ghosts with the same component
            Assert.That(testWorld.ServerWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(serverGO.Ghost.Entity),
                Is.EqualTo(mode == FullTickSmoothingMode.Interpolate && testWorld.ServerWorld.IsHost()), "NetcodeFullTickSmoothLocalToWorld presence on the server entity: only a smoothing host has it");

            // flip flop check: inside the prediction loop the GameObject transform must be the tick accurate one, even when the rendered transform is smoothed
            clientGO.OnPredictionEvent += o =>
            {
                var ghost = o.GetComponent<GhostObject>();
                Assert.AreEqual(ghost.Position, o.transform.localPosition, "GameObject transform should be tick accurate inside the prediction loop");
            };

            await SingleWorldHostSharedTest.ValidateClientFullTickSmoothing(testWorld, mode, clientWorld,
                () => clientGO.Ghost.GhostTransform.Read(),
                () => new LocalTransform() { Position = clientGO.transform.position, Rotation = clientGO.transform.rotation });
        }

        [Test(Description = "A server transform correction must reach the GameObject of a moving predicted ghost through rollback, with and without smoothing. " +
                            "Relies on the ECS restore being pushed back to the GameObject before GhostBehaviours resimulate (SmoothingPossible is always present client-side), " +
                            "otherwise the stale GameObject transform would overwrite the correction through the GameObject->entity sync")]
        public async Task ServerCorrection_Reaches_MovingPredictedGhostObject([Values] FullTickSmoothingMode mode)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("correction", autoRegister: false);
            var ghostPrefab = prefab.GetComponent<GhostObject>(); // GhostBehaviour.Ghost is only resolved in Awake, not on the prefab asset
            ghostPrefab.FullTickSmoothing = mode;
            ghostPrefab.DefaultGhostMode = GhostMode.Predicted;
            Netcode.RegisterPrefab(prefab.gameObject);

            var serverGO = GameObject.Instantiate(prefab);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientGO = PredictionCallbackHelper.ClientInstances[0];

            // both sides move the same way, building up prediction history
            void Move(GameObject o) => o.transform.localPosition += Vector3.right * Netcode.DeltaTime;
            serverGO.OnPredictionEvent += Move;
            clientGO.OnPredictionEvent += Move;
            await testWorld.TickMultipleAsync(10);

            // stop moving and teleport server-side. The client can't predict this, it must come in as a snapshot correction
            serverGO.OnPredictionEvent -= Move;
            clientGO.OnPredictionEvent -= Move;
            var teleportPosition = new Vector3(0f, 0f, 40f); // 40 round trips exactly through the position quantization (x1000, then x0.001f)
            if (mode == FullTickSmoothingMode.Interpolate && testWorld.ServerWorld.IsHost())
            {
                // a smoothing host resets the GameObject to the entity transform every frame, the entity is the authority there (see MakeSureTransformChanges_OutsidePrediction_AreStillApplied)
                serverGO.Ghost.Position = teleportPosition;
                serverGO.Ghost.PublishTransform();
            }
            else
                serverGO.transform.position = teleportPosition;

            await testWorld.TickMultipleAsync(4); // enough for the snapshot to arrive and the rollback to resimulate
            Assert.AreEqual(teleportPosition, clientGO.Ghost.Position);
            Assert.AreEqual(teleportPosition, clientGO.transform.position);
        }

        [Test(Description = "There's certain conditions where go transform is overriden by smoothing, but in other cases, the go transform should still be the authority when outside the prediction loop")]
        public async Task MakeSureTransformChanges_OutsidePrediction_AreStillApplied([Values] FullTickSmoothingMode mode)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("ghost", autoRegister: false);

            var ghostPrefab = prefab.GetComponent<GhostObject>();
            ghostPrefab.FullTickSmoothing = mode;
            ghostPrefab.DefaultGhostMode = GhostMode.Predicted;
            Netcode.RegisterPrefab(ghostPrefab.gameObject);

            var server = GameObject.Instantiate(prefab);

            // test is currently right after Update(), so we do an authoritative position change which should "stick" and not get overriden by presentation systems
            server.transform.position = Vector3.one;

            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var client = PredictionCallbackHelper.ClientInstances[0];
            if (mode == FullTickSmoothingMode.Interpolate && testWorld.ServerWorld.IsHost())
            {
                // host smoothing should have overriden the position and reset it back to the authoritative position
                Assert.That(server.transform.position, Is.EqualTo(Vector3.zero), "server position");
                Assert.That(client.transform.position, Is.EqualTo(Vector3.zero), "client position");
            }
            else
            {
                Assert.That(server.transform.position, Is.EqualTo(Vector3.one), "server position");
                Assert.That(client.transform.position, Is.EqualTo(Vector3.one), "client position");
            }

            server.Ghost.Position = Vector3.one * 2;
            // normally the GO transform is the source of truth. So we need to publish manually in order to get that change to stick
            server.Ghost.PublishTransform();
            await testWorld.TickMultipleAsync(3);

            Assert.That(server.transform.position, Is.EqualTo(Vector3.one * 2), "server position");
            Assert.That(client.transform.position, Is.EqualTo(Vector3.one * 2), "client position");
        }

        [Test(Description = "A GhostBehaviour on a child GameObject belongs to the root GhostObject: it must get PredictionUpdate called and its GhostFields replicated exactly like a root behaviour.")]
        public async Task NestedGhostBehaviour_Prediction_Works()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectUtils.CreateNestedPredictionCallbackHelperPrefab("NestedPrediction");

            var serverRoot = Object.Instantiate(prefab);
            var serverHelper = serverRoot.GetComponentInChildren<PredictionCallbackHelper>();
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            var clientHelper = PredictionCallbackHelper.ClientInstances[0];
            var clientRoot = clientHelper.Ghost.gameObject;
            Assert.That(clientHelper.Ghost.World.IsClient());

            // The behaviour really is nested, and its Ghost resolved to this instance's root rather than the prefab's.
            Assert.That(serverHelper.gameObject, Is.Not.SameAs(serverRoot), "server behaviour should be on the child");
            Assert.That(serverHelper.Ghost, Is.SameAs(serverRoot.GetComponent<GhostObject>()), "server nested behaviour should point at its own root");
            Assert.That(clientHelper.gameObject, Is.Not.SameAs(clientRoot), "client behaviour should be on the child");
            Assert.That(clientHelper.Ghost, Is.SameAs(clientRoot.GetComponent<GhostObject>()), "client nested behaviour should point at its own root");

            // The nested behaviour was picked up by GhostObject's GetComponentsInChildren discovery.
            var serverInfo = testWorld.ServerWorld.EntityManager.GetComponentData<GhostBehaviour.GhostBehaviourTracking>(serverHelper.Ghost.Entity).allBehaviourTypeInfo;
            var clientInfo = testWorld.ClientWorlds[0].EntityManager.GetComponentData<GhostBehaviour.GhostBehaviourTracking>(clientHelper.Ghost.Entity).allBehaviourTypeInfo;
            Assert.AreEqual(1, serverInfo.Length, "server should track the nested GhostBehaviour");
            Assert.AreEqual(1, clientInfo.Length, "client should track the nested GhostBehaviour");

            void OnPrediction(GameObject go)
            {
                var callbackHelper = go.GetComponent<PredictionCallbackHelper>();
                callbackHelper.SomeGhostField.Value += 1;
            }

            serverHelper.OnPredictionEvent += OnPrediction;
            clientHelper.OnPredictionEvent += OnPrediction;

            await testWorld.TickMultipleAsync(30);

            // Same counts as TestBasicPredictionWorks: the client runs 3 extra predicted replay ticks
            Assert.AreEqual(30, serverHelper.SomeGhostField.Value);
            Assert.AreEqual(30 + 3, clientHelper.SomeGhostField.Value);

            // GhostFields declared on a nested behaviour still replicate.
            serverHelper.ClearEvents();
            clientHelper.ClearEvents();
            serverHelper.SomeGhostField.Value = 123;
            await testWorld.TickMultipleAsync(8);
            Assert.AreEqual(123, clientHelper.SomeGhostField.Value, "nested GhostField should have replicated to the client");
        }
    }
}
