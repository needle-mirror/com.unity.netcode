using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Unity.Netcode.Tests
{
    internal class GhostObjectSpawnTests
    {
        public enum SpawnType
        {
            Predicted,
            Interpolated
        }

        [Test(Description = "Validates assumptions regarding spawn/despawn GameObject timings")]
        public async Task TestSimpleSpawnTimings([Values] SpawnType spawnType)
        {
            var isPredicted = spawnType == SpawnType.Predicted;

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true); // this does a lot of the boilerplate of connecting, ticking, enabling replication
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicData", autoRegister: false);
            prefab.GetComponent<GhostObject>().DefaultGhostMode = isPredicted ? GhostMode.Predicted : GhostMode.Interpolated;
            Netcode.RegisterPrefab(prefab.gameObject);
            await testWorld.TickMultipleAsync(2); // spawning doesn't happen until prefab has been acked, so need to wait two ticks (client sees the ghost type, adds to queue for ghost collection system (1 tick), sends ghost type ack RPC (1 tick)

            int ticksBeforeSpawn = isPredicted ? 3 : 6;
            int ticksBeforeDespawn = isPredicted ? 4 : 6;

            var serverObj = GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(ticksBeforeSpawn); // expect 4 ticks to spawn a predicted ghost client side

            Assert.AreEqual(1, PredictionCallbackHelper.ClientInstances.Count);
            Assert.AreEqual(1, PredictionCallbackHelper.ServerInstances.Count);

            GameObject.Destroy(serverObj.gameObject);
            await testWorld.TickMultipleAsync(ticksBeforeDespawn); // same for despawn, we expect the GO to be gone after 4 ticks
            Assert.AreEqual(0, PredictionCallbackHelper.ClientInstances.Count);
            Assert.AreEqual(0, PredictionCallbackHelper.ServerInstances.Count);
        }

#if UNITY_EDITOR
        [Test]
        public async Task SpawnAnalytics_CountsGhostObjectSpawns([Values] SpawnType spawnType)
        {
            const int k_SpawnCount = 3;

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicData", autoRegister: false);
            prefab.GetComponent<GhostObject>().DefaultGhostMode = spawnType == SpawnType.Predicted ? GhostMode.Predicted : GhostMode.Interpolated;
            Netcode.RegisterPrefab(prefab.gameObject);
            await testWorld.TickMultipleAsync(1);

            for (int i = 0; i < k_SpawnCount; ++i)
                GameObject.Instantiate(prefab);
            await testWorld.TickMultipleAsync(8);
            Assert.AreEqual(k_SpawnCount, PredictionCallbackHelper.ClientInstances.Count);

            testWorld.ServerWorld.EntityManager.CompleteAllTrackedJobs();
            var serverSpawns = testWorld.GetSingleton<GhostSendSystemAnalyticsData>(testWorld.ServerWorld).SpawnAnalytics.Value;
            Assert.AreEqual(k_SpawnCount, serverSpawns.GhostObjectSpawnCount);
            Assert.AreEqual(0, serverSpawns.EcsGhostSpawnCount);

            var clientSpawns = testWorld.GetSingleton<GhostSpawnSystemAnalytics>(testWorld.ClientWorlds[0]);
            Assert.AreEqual(k_SpawnCount, clientSpawns.GhostObjectSpawnCount);
            Assert.AreEqual(k_SpawnCount, clientSpawns.TotalSpawnCount);
        }
#endif

        [Test]
        public async Task TestClientWithThinClients()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

#if UNITY_EDITOR
            Assert.That(MultiplayerPlayModePreferences.RequestedNumThinClients, Is.EqualTo(0), "Sanity check failed, must not have any thin clients configured to run via Multiplayer PlayMode Tools");
#endif
            // Test setup
            await testWorld.CreateWorldsAsync(false, 1, useThinClients:true, throwIfWorldsAlreadyExist: false); // extra world

            await testWorld.ConnectAsync(enableGhostReplication: true); // this does a lot of the boilerplate of connecting, ticking, enabling replication

            // Execute the test
            var cubePrefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "BasicCube", typeof(TestMoveCube)).GetComponent<TestMoveCube>();

            var serverCube = GameObject.Instantiate<TestMoveCube>(cubePrefab);
            serverCube.name = "ServerCube";
            Assert.That(serverCube.isActiveAndEnabled, Is.True);
            Assert.That(serverCube.BelongTo(testWorld.ServerWorld), Is.True);
            Assert.That(serverCube.transform.position, Is.EqualTo(Vector3.zero));

            // tick until cubes are spawned client side
            await testWorld.TickMultipleAsync(7); // 2 ticks for prefab syncing, 3 for spawn, 2 for interpolated spawn

            var foundClient = false;
            var foundServer = false;
            TestMoveCube otherClientCube = null;
            var cubes = GameObject.FindObjectsByType<TestMoveCube>().Where(cube => !cube.Ghost.IsPrefab()).ToArray();
            Assert.That(cubes.Length, Is.EqualTo(2)); // Thin client spawns no ghosts
            foreach (var oneCube in cubes)
            {
                if (oneCube.BelongTo(ClientServerBootstrap.ClientWorld))
                {
                    foundClient = true;
                    otherClientCube = oneCube;
                }

                if (oneCube.BelongTo(ClientServerBootstrap.ServerWorld))
                {
                    foundServer = true;
                }
            }

            Assert.True(foundServer, "couldn't find a server cube belonging to the right server world");
            Assert.True(foundClient, "couldn't find a client cube belonging to the right client world");
            Assert.That(TestMoveCube.CubeInstances, Is.EqualTo(2)); // 1 clients, 1 server. no pseudo prefab, so no noise :)

            // server moves cube
            serverCube.transform.position = Vector3.one;
            await testWorld.TickMultipleAsync(30);

            // client sees the cube interpolated to destination within expected time
            Assert.That(otherClientCube.transform.position, Is.EqualTo(Vector3.one));

            // When not in host mode the client has its own version of the cube and can't move it
            if (!ClientServerBootstrap.ServerWorld.IsHost())
            {
                // cubes are all different instances
                Assert.That(otherClientCube, Is.Not.EqualTo(serverCube));

                // clients can't move its own cube
                otherClientCube.transform.position = Vector3.zero;

                await testWorld.TickMultipleAsync(30);
                Assert.That(otherClientCube.transform.position, Is.EqualTo(Vector3.one));
            }

            Assert.That(testWorld.ServerWorld.AllConnections.Count, Is.EqualTo(2)); // Server sees 2 client connections (thin client did indeed connect)
        }

        [Test(Description = "Test that an inactive prefab can be spawned and activated later")]
        public async Task TestInactivePrefab()
        {
            // Test setup
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true); // this does a lot of the boilerplate of connecting, ticking, enabling replication

            var prefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "Empty", autoRegister: false, typeof(EmptyBehaviour));
            prefab.SetActive(false);
            Netcode.RegisterPrefab(prefab);

            Assert.That(prefab.gameObject.activeInHierarchy, Is.False);

            EmptyBehaviour serverCube = GameObject.Instantiate(prefab).GetComponent<EmptyBehaviour>();
            Assert.IsFalse(serverCube.gameObject.activeSelf, "sanity check failed");
            serverCube.gameObject.SetActive(true); // triggers the ghost initialization
            // TODO-release@pooling the above SetActive isn't synced properly with entities integration. But then, what does it mean to have a Disabled prefab entities side for Netcode? If we instantiate that prefab client side, it'll be disabled and not processed. Should we sync Disabled status as well and make sure if the server side entity is enabled, it's enabled as well client side? How will that mess with pooling if we go that route? We need to come back to this.
            await testWorld.TickMultipleAsync(7); // 2 ticks for prefab syncing, 3 for spawn, 2 for interpolated spawn
            var foundObjects = GameObject.FindObjectsByType<EmptyBehaviour>(FindObjectsInactive.Include).Where(b => !b.Ghost.IsPrefab()).ToArray();
            Assert.That(foundObjects.Length, Is.EqualTo(2), "found object count mismatch, expecting 1 client and 1 server object in total"); // 1 server, 1 client
            EmptyBehaviour clientCube = null;

            foreach (var foundObject in foundObjects)
            {
                if (foundObject.Ghost.World == testWorld.ServerWorld)
                {
                    Assert.That(foundObject, Is.EqualTo(serverCube), $"rogue object found: {foundObject.gameObject.name} entity is {foundObject.Ghost.Entity}");
                }
                else if (foundObject.Ghost.World == testWorld.ClientWorlds[0])
                {
                    clientCube = foundObject;
                    Assert.That(foundObject.gameObject.activeInHierarchy, Is.False);
                }
                else
                {
                    Assert.Fail("found unexpected object");
                }
            }

            clientCube.gameObject.SetActive(true);

            await testWorld.TickMultipleAsync(30); // spend some time

            Assert.That(clientCube.gameObject.activeInHierarchy, Is.True);
            Assert.That(clientCube.Ghost.World, Is.EqualTo(testWorld.ClientWorlds[0]));

            // move cube and make sure it replicates client side
            Assert.That(serverCube.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(clientCube.transform.position, Is.EqualTo(Vector3.zero));
            serverCube.transform.position = Vector3.one;
            await testWorld.TickMultipleAsync(30);
            Assert.That(serverCube.transform.position, Is.EqualTo(Vector3.one));
            Assert.That(clientCube.transform.position, Is.EqualTo(Vector3.one));
            Assert.That(clientCube.Ghost.World, Is.EqualTo(testWorld.ClientWorlds[0]));
            Assert.That(serverCube.Ghost.World, Is.EqualTo(testWorld.ServerWorld));
            Assert.That(clientCube, Is.Not.EqualTo(serverCube));
        }

        [Test]
        public async Task InactiveObjectStaysNonTracked()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true);

            var prefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "BasicCube", typeof(TestMoveCube));

            prefab.gameObject.SetActive(false);
            Assert.IsFalse(prefab.gameObject.activeSelf, "sanity check failed, prefab should be inactive");

            var serverCube = GameObject.Instantiate(prefab);
            Assert.IsFalse(serverCube.gameObject.activeSelf, "sanity check failed, if prefab is inactive, instantiated object should be inactive too");
            await testWorld.TickMultipleAsync(30); // spend some time, make sure it's not spawned client side
            Assert.That(GameObject.FindObjectsByType<GhostObject>(FindObjectsInactive.Include).Where(ghost => !ghost.IsPrefab()).ToArray().Length, Is.EqualTo(1), "found ghost objects count mismatch");
        }

        [Category(NetcodeTestCategories.Foundational)]
        [Test(Description = "Sanity check to see if skipping auto registration works")]
        public async Task Test_SkipAutoRegistration([Values] bool skip)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube", autoRegister: !skip);
            // if skip is false, this should be ignored, the prefab should be already registered and initialized by this point and it should use the default of false
            prefab.GetComponent<GhostObject>().HasOwner = true;
            Netcode.RegisterPrefab(prefab.gameObject); // if skip is false, this should no-op
            var serverObj = GameObject.Instantiate(prefab);
            await testWorld.TickAsync();
            var entityPrefabs = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(GhostCollectionPrefab)).GetSingletonBuffer<GhostCollectionPrefab>();
            Assert.AreEqual(1, entityPrefabs.Length);

            Assert.IsTrue(serverObj.Ghost.World.EntityManager.HasComponent<GhostOwner>(serverObj.Ghost.Entity) == skip, $"skip is {skip}, which means we should{(skip ? "" : "n't")} have been able to customize the prefab before registering.");
        }

        [Category(NetcodeTestCategories.Foundational)]
        [Test(Description = "Sanity check to see if registering prefabs before there is any world to register in works")]
        public async Task Test_RegisterPrefabsBeforeWorldCreation()
        {
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube", autoRegister: false);
            prefab.GetComponent<GhostObject>().HasOwner = true;
            Netcode.RegisterPrefab(prefab.gameObject);

            await using var testWorld = new NetCodeTestWorld(keepExistingNetcodeInstance: true);
            await testWorld.SetupGameObjectTest(cleanGeneratedDirectory: false, keepExistingNetcodeInstance: true);

            await testWorld.ConnectAsync(enableGhostReplication: true);
            var serverObj = GameObject.Instantiate(prefab);
            await testWorld.TickAsync();

            Assert.IsTrue(serverObj.Ghost.World.EntityManager.HasComponent<GhostOwner>(serverObj.Ghost.Entity), $"skipAutoRegistration is true, which means we should have been able to customize the prefab before registering.");
        }

        [Test(Description = "OnDestroy is called even when SetActive is false, so this should work fine, but sanity checking with this test to make sure this assumption holds true.")]
        public async Task GameObjectDespawn_WorksWhen_GOIsInactive()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube");
            GameObject serverObject = GameObject.Instantiate(prefab).gameObject;

            int destroyCount = 0;
            void OnDestroy(GameObject go)
            {
                destroyCount++;
            }

            serverObject.GetComponent<PredictionCallbackHelper>().OnDestroyEvent += OnDestroy;
            await testWorld.TickUntilClientsHaveAllGhostsAsync();
            GameObject clientObject = PredictionCallbackHelper.ClientInstances[0].gameObject;
            clientObject.GetComponent<PredictionCallbackHelper>().OnDestroyEvent += OnDestroy;

            clientObject.gameObject.SetActive(false);
            GameObject.Destroy(serverObject);
            await testWorld.TickMultipleAsync(4);
            var clientGhostQuery = testWorld.ClientWorlds[0].EntityManager.CreateEntityQuery(typeof(GhostInstance));
            var serverGhostQuery = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(GhostInstance));
            Assert.IsTrue(clientGhostQuery.IsEmpty);
            Assert.IsTrue(serverGhostQuery.IsEmpty);
            Assert.IsTrue(clientObject == null, "client object should have been despawned");
            Assert.IsTrue(serverObject == null, "server object should have been despawned");
            Assert.AreEqual(2, destroyCount);
        }

        [Test(Description = "test you can spawn a server ghost from a server system")]
        public async Task TestSpawn_FromSystem()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(userSystems: typeof(BeforePredictionSystem));
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube");
            await testWorld.ConnectAsync(enableGhostReplication: true);
            await testWorld.TickMultipleAsync(4);

            var serverSystem = testWorld.ServerWorld.GetExistingSystemManaged<BeforePredictionSystem>();
            serverSystem.OnUpdateCallback += world =>
            {
                GameObject.Instantiate(prefab);
            };
            await testWorld.TickMultipleAsync(1);
            serverSystem.OnUpdateCallback = null;
            await testWorld.TickMultipleAsync(3);
            Assert.AreEqual(1, PredictionCallbackHelper.ServerInstances.Count);
            Assert.AreEqual(1, PredictionCallbackHelper.ClientInstances.Count);
            Assert.AreNotEqual(PredictionCallbackHelper.ClientInstances[0], PredictionCallbackHelper.ServerInstances[0]);
            //check there's no error after
            await testWorld.TickMultipleAsync(30);
        }

        public enum DisconnectionType
        {
            DisconnectedByServer,
            DisconnectedByClient
        }

        [Test]
        public async Task TestGhostsAreDespawned_WhenDisconnected([Values] DisconnectionType disconnectionType)
        {
            var disconnectedByServer = disconnectionType == DisconnectionType.DisconnectedByServer;
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();

            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube");
            GameObject serverObject = GameObject.Instantiate(prefab).gameObject;
            await testWorld.TickMultipleAsync(6);
            Assert.IsTrue(PredictionCallbackHelper.ClientInstances.Count == 1);
            var clientObj = PredictionCallbackHelper.ClientInstances[0];
            Assert.IsTrue(clientObj.gameObject != serverObject, "sanity check failed");

            if (disconnectedByServer)
            {
                testWorld.ServerWorld.AllConnections[0].RequestDisconnect();
            }
            else
            {
                testWorld.ClientWorlds[0].Shutdown();
            }
            await testWorld.TickMultipleAsync(3);
            var ghostObjects = GameObject.FindObjectsByType<GhostObject>().Where(ghost => !ghost.IsPrefab()).ToArray();
            Assert.AreEqual(1, ghostObjects.Length);
            // client disconnect doesn't destroy server side GO
            Assert.IsTrue(ghostObjects[0].World.IsServer());
            Assert.IsTrue(serverObject == ghostObjects[0].gameObject);
            Assert.AreEqual(0, PredictionCallbackHelper.ClientInstances.Count);
        }

        [Test]
        public async Task TestSpawn_InWrongWorld_HasProperErrors()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(userSystems: typeof(BeforePredictionSystem));
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("BasicCube");
            await testWorld.ConnectAsync(enableGhostReplication: true);
            await testWorld.TickMultipleAsync(4);
            prefab.CallbackHolder.OnAwake += (GameObject o) =>
            {
                // make sure there's no crash when trying to access an uninitialized GhostField
                o.GetComponent<PredictionCallbackHelper>().SomeGhostField.Value = 321;
            };
            prefab.CallbackHolder.OnDestroy += (GameObject o) =>
            {
                // make sure there's no crash when trying to access an uninitialized GhostField
                var val = o.GetComponent<PredictionCallbackHelper>().SomeGhostField;
            };

            var clientSystem = testWorld.ClientWorlds[0].GetExistingSystemManaged<BeforePredictionSystem>();
            clientSystem.OnUpdateCallback += world =>
            {
                // This runs with the client world as the "active world", but outside of prediction, so this is invalid
                GameObject.Instantiate(prefab);

            };
            LogAssert.Expect(new Regex(".*Invalid world Client.* for spawn.*"));
            await testWorld.TickMultipleAsync(1);
            clientSystem.OnUpdateCallback = null;
            // make sure nothing happens after this
            await testWorld.TickMultipleAsync(10);
            Assert.AreEqual(0, GameObject.FindObjectsByType<GhostObject>().Where(ghost => !ghost.IsPrefab()).ToArray().Length, "Found GO ghosts when there should have been no spawn");
        }

        // A predicted ghost takes 3 ticks to reach the client and 4 to disappear again, matching TestSimpleSpawnTimings above.
        const int k_TicksBeforeSpawn = 3;
        const int k_TicksBeforeDespawn = 4;

        [Test(Description = "Validates assumptions regarding spawn/despawn GameObject timings when DelaySpawning=true")]
        public async Task DelayedSpawn_TestSimpleSpawnTimings([Values] SpawnType spawnType)
        {
            var isPredicted = spawnType == SpawnType.Predicted;

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreateDelayedSpawnPredictionCallbackHelperPrefab("DelayedSpawnCube", true, true, isPredicted ? GhostMode.Predicted : GhostMode.Interpolated);

            int ticksBeforeSpawn = isPredicted ? 3 : 6;
            int ticksBeforeDespawn = isPredicted ? 4 : 6;

            var serverObj = Object.Instantiate(prefab);
            var serverGhost = serverObj.GetComponent<GhostObject>();
            await testWorld.TickMultipleAsync(ticksBeforeSpawn);

            Assert.That(serverGhost.IsSpawned, Is.False, "instantiating a DelaySpawning ghost must not spawn it");
            Assert.That(PredictionCallbackHelper.ServerInstances.Count, Is.EqualTo(0), "server ghost should not be spawned yet");
            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(0), "nothing should have replicated to the client yet");

            serverGhost.Spawn();
            await testWorld.TickMultipleAsync(ticksBeforeSpawn);

            Assert.That(serverGhost.IsSpawned, Is.True, "ghost should be spawned after Spawn()");
            Assert.That(PredictionCallbackHelper.ServerInstances.Count, Is.EqualTo(1), "server ghost should be spawned");
            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(1), "ghost should have replicated to the client");
            var clientInstance = PredictionCallbackHelper.ClientInstances[0];
            var clientGhost = clientInstance.GetComponent<GhostObject>();
            Assert.That(serverGhost.IsSpawned, Is.True, "Server IsSpawned should now be true");
            Assert.That(clientGhost.IsSpawned, Is.True, "Client IsSpawned should now be true");

            serverGhost.Despawn();
            await testWorld.TickMultipleAsync(ticksBeforeDespawn);

            Assert.That(serverObj == null, Is.False, "GameObject instance should still exist");
            Assert.That(serverGhost.IsSpawned, Is.False, "ghost should no longer be spawned after Despawn()");
            Assert.That(PredictionCallbackHelper.ServerInstances.Count, Is.EqualTo(0), "server ghost should be spawned");
            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(0), "client ghost should be gone after Despawn()");
            Assert.IsTrue(serverObj != null, "Despawn() must not destroy the server GameObject, unlike Destroy()");
            Assert.IsTrue(clientInstance == null, "Despawn() must destroy the client GameObject");

            Object.Destroy(serverObj);
            await testWorld.TickMultipleAsync(ticksBeforeDespawn); // Wait a few ticks to ensure no errors were thrown on destroy
            Assert.AreEqual(0, PredictionCallbackHelper.ClientInstances.Count);
            Assert.AreEqual(0, PredictionCallbackHelper.ServerInstances.Count);
        }

        public enum PrefabType
        {
            DelayedSpawn,
            ImmediateSpawn,
        }

        [Test(Description = "OnGhostSpawn/OnGhostDespawn fire on the authority for both delay-spawned and regular ghosts")]
        public async Task TestCallbacksFireAsExpected([Values] PrefabType spawnType)
        {
            var delaySpawning = spawnType == PrefabType.DelayedSpawn;

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var serverSpawnCount = 0;
            var serverDespawnCount = 0;
            var clientSpawnCount = 0;
            var clientDespawnCount = 0;

            var prefab = GhostObjectUtils.CreateDelayedSpawnPredictionCallbackHelperPrefab("DelayedSpawnCube", false, delaySpawning);
            prefab.CallbackHolder.OnGhostSpawnEvent += obj =>
            {
                var ghostObj = obj.GetComponent<GhostObject>();
                if (ghostObj.IsServer)
                {
                    serverSpawnCount++;
                    return;
                }
                clientSpawnCount++;
            };
            prefab.CallbackHolder.OnGhostDespawnEvent += obj =>
            {
                var ghostObj = obj.GetComponent<GhostObject>();
                if (ghostObj.IsServer)
                {
                    serverDespawnCount++;
                    return;
                }
                clientDespawnCount++;
            };
            Netcode.RegisterPrefab(prefab.gameObject);

            await testWorld.TickMultipleAsync(2); // wait for server to receive ghost type ack message from client

            var serverObj = Object.Instantiate(prefab);
            var serverGhost = serverObj.GetComponent<GhostObject>();
            await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);

            if (delaySpawning)
            {
                // With delaySpawning, no callbacks should be called from instantiate
                Assert.That(serverSpawnCount, Is.EqualTo(0), "Invalid server OnGhostSpawn count after instantiate");
                Assert.That(clientSpawnCount, Is.EqualTo(0), "Invalid client OnGhostSpawn count after instantiate");

                // Now spawn the ghost
                serverGhost.Spawn();
                await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);
            }

            // All spawns should have fired now
            Assert.That(serverSpawnCount, Is.EqualTo(1), "Server OnGhostSpawn should have been invoked exactly once");
            Assert.That(clientSpawnCount, Is.EqualTo(1), "With only one client, OnGhostSpawn() should have been invoked exactly once");

            // Sanity check
            Assert.That(serverDespawnCount, Is.EqualTo(0), "Server OnGhostDespawn must not have run yet");
            Assert.That(clientDespawnCount, Is.EqualTo(0), "Client OnGhostDespawn must not have run yet");

            // Despawn if needed
            if (delaySpawning)
            {
                serverGhost.Despawn();
                await testWorld.TickMultipleAsync(k_TicksBeforeDespawn);

                Assert.That(serverDespawnCount, Is.EqualTo(1), "Server OnGhostDespawn should have been invoked");
                Assert.That(serverDespawnCount, Is.EqualTo(1), "Client OnGhostDespawn should have been invoked");
            }

            // Now destroy the object
            Object.Destroy(serverObj.gameObject);
            await testWorld.TickMultipleAsync(k_TicksBeforeDespawn);

            Assert.That(serverDespawnCount, Is.EqualTo(1), "Server OnGhostDespawn should have been invoked exactly once");
            Assert.That(clientDespawnCount, Is.EqualTo(1), "With only one client, OnGhostDespawn() should have been invoked exactly once");
        }

        [Test(Description = "Ensures that calling Spawn or Despawn when not allowed logs the expected errors.")]
        public async Task TestSpawnMethodsLogUsefulErrorMessages()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var immediatePrefab = GhostObjectUtils.CreateDelayedSpawnPredictionCallbackHelperPrefab("MisuseImmediate", delaySpawning: false);
            var delayedPrefab = GhostObjectUtils.CreateDelayedSpawnPredictionCallbackHelperPrefab("MisuseDelayed");
            await testWorld.TickMultipleAsync(1);

            var immediateGhost = Object.Instantiate(immediatePrefab).GetComponent<GhostObject>();
            var delayedGhost = Object.Instantiate(delayedPrefab).GetComponent<GhostObject>();
            await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);

            LogAssert.Expect(LogType.Error, new Regex(".*Manual spawning is only valid when DelaySpawning is set.*"));
            immediateGhost.Spawn();

            LogAssert.Expect(LogType.Error, new Regex(".*Despawning is only valid when DelaySpawning is set.*"));
            immediateGhost.Despawn();
            Assert.That(immediateGhost.IsSpawned, Is.True, "a rejected Despawn() must leave the ghost spawned");

            LogAssert.Expect(LogType.Error, new Regex(".*Cannot despawn an object that is not spawned.*"));
            delayedGhost.Despawn();

            delayedGhost.Spawn();
            await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);

            LogAssert.Expect(LogType.Error, new Regex(".*Ghost was already spawned.*"));
            delayedGhost.Spawn();
            Assert.That(delayedGhost.IsSpawned, Is.True, "a rejected double Spawn() must leave the ghost spawned");
        }

        [Test(Description = "The server GhostId is assigned before OnGhostSpawn, replicates to the client and never changes afterwards, even when other ghosts spawn later")]
        public async Task GhostId_AssignedBeforeOnGhostSpawn([Values] PrefabType spawnType)
        {
            var delaySpawning = spawnType == PrefabType.DelayedSpawn;

            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreateDelayedSpawnPredictionCallbackHelperPrefab("GhostIdCube", delaySpawning: delaySpawning);
            await testWorld.TickMultipleAsync(1);

            var serverIdsAtSpawn = new List<int>();
            var clientIdsAtSpawn = new List<int>();
            var serverIdAtAwake = 0;
            prefab.CallbackHolder.OnGhostSpawnEvent += obj =>
            {
                var ghost = obj.GetComponent<GhostObject>();
                if (ghost.IsServer)
                    serverIdsAtSpawn.Add(ghost.GhostId);
                else
                    clientIdsAtSpawn.Add(ghost.GhostId);
            };
            if (!delaySpawning)
            {
                prefab.CallbackHolder.OnAwake += obj =>
                {
                    var ghost = obj.GetComponent<GhostObject>();
                    if (ghost.IsServer)
                        serverIdAtAwake = ghost.GhostId;
                };
            }

            var serverGhost = Object.Instantiate(prefab).GetComponent<GhostObject>();
            if (delaySpawning)
                serverGhost.Spawn();

            Assert.That(serverIdsAtSpawn, Has.Count.EqualTo(1));
            var firstId = serverIdsAtSpawn[0];
            Assert.That(firstId, Is.GreaterThan(0), "GhostId must be assigned before OnGhostSpawn");
            Assert.That(serverGhost.GhostId, Is.EqualTo(firstId));
            if (!delaySpawning)
                Assert.That(serverIdAtAwake, Is.EqualTo(firstId));

            var serverEntityManager = serverGhost.World.EntityManager;
            var ghostOverride = serverEntityManager.GetComponentData<OverrideGhostData>(serverGhost.Entity);
            Assert.That(ghostOverride.GhostId, Is.EqualTo(firstId), "the override handed to GhostSendSystem must carry the id OnGhostSpawn saw");
            Assert.That(ghostOverride.SpawnTick.IsValid, Is.False, "the spawn tick is GhostSendSystem's call, the override must not set it");

            var sameFrameGhost = Object.Instantiate(prefab).GetComponent<GhostObject>();
            if (delaySpawning)
                sameFrameGhost.Spawn();
            Assert.That(sameFrameGhost.GhostId, Is.GreaterThan(0));
            Assert.That(sameFrameGhost.GhostId, Is.Not.EqualTo(firstId), "two spawns in the same frame must get different GhostIds");

            GhostObject clientGhost = null;
            for (var tick = 0; tick < 20; tick++)
            {
                await testWorld.TickMultipleAsync(1);
                Assert.That(serverGhost.GhostId, Is.EqualTo(firstId), $"server GhostId changed at tick {tick}");
                Assert.That(serverEntityManager.HasComponent<OverrideGhostData>(serverGhost.Entity), Is.False, $"GhostSendSystem should have consumed the override by tick {tick}");
                if (clientGhost == null)
                    clientGhost = PredictionCallbackHelper.ClientInstances.FirstOrDefault(c => c.Ghost.GhostId == firstId)?.Ghost;
                if (clientGhost != null)
                    Assert.That(clientGhost.GhostId, Is.EqualTo(firstId), $"client GhostId changed at tick {tick}");
                if (tick == 10)
                {
                    var laterGhost = Object.Instantiate(prefab).GetComponent<GhostObject>();
                    if (delaySpawning)
                        laterGhost.Spawn();
                    Assert.That(laterGhost.GhostId, Is.Not.EqualTo(firstId), "a later spawn must get its own GhostId");
                }
            }
            Assert.That(clientGhost, Is.Not.Null, "the ghost never reached the client");
            Assert.That(clientIdsAtSpawn, Is.EquivalentTo(serverIdsAtSpawn), "client ids must match the server ids");

            var spawnedGhost = new SpawnedGhost(serverGhost.GhostInfo);
            Assert.That(Netcode.ResolveGhostObject(spawnedGhost, serverGhost.World), Is.SameAs(serverGhost));
            Assert.That(Netcode.ResolveGhostObject(spawnedGhost, clientGhost.World), Is.SameAs(clientGhost));
            Assert.That(Netcode.ResolveGhostObject(spawnedGhost), Is.SameAs(serverGhost), "the active world should be the server world");

            if (!delaySpawning)
                return;

            serverGhost.Despawn();
            Assert.Throws<System.InvalidOperationException>(() => _ = serverGhost.GhostId, "GhostId must not be readable after Despawn");
            await testWorld.TickMultipleAsync(k_TicksBeforeDespawn);
            Assert.That(Netcode.ResolveGhostObject(spawnedGhost, testWorld.ServerWorld), Is.Null);
            Assert.That(Netcode.ResolveGhostObject(spawnedGhost, testWorld.ClientWorlds[0]), Is.Null);

            // decoy ghost to trigger netcode's ID reuse. This way a respawn that keeps the same ID is a true invalid case.
            var decoyGhost = Object.Instantiate(prefab).GetComponent<GhostObject>();
            decoyGhost.Spawn();
            serverGhost.Spawn();
            Assert.That(serverIdsAtSpawn, Has.Count.EqualTo(5), "There should be 5 ghosts. First ghost, same-frame ghost, later ghost, decoy, then the first ghost's re-spawn");
            var respawnId = serverIdsAtSpawn[4];
            Assert.That(respawnId, Is.GreaterThan(0), "GhostId must be assigned again before OnGhostSpawn on a re-spawn");
            Assert.That(respawnId, Is.Not.EqualTo(firstId), "the re-spawn kept its old id; the decoy spawned just before should have taken it if it was recycled");
            Assert.That(respawnId, Is.Not.EqualTo(decoyGhost.GhostId));
            Assert.That(serverGhost.GhostId, Is.EqualTo(respawnId));
            await testWorld.TickMultipleAsync(k_TicksBeforeDespawn);
            Assert.That(serverGhost.GhostId, Is.EqualTo(respawnId));
            Assert.That(clientIdsAtSpawn, Is.EquivalentTo(serverIdsAtSpawn), "the re-spawned ghost must replicate with its new GhostId");
        }

        [Test(Description = "Make sure ghost IDs are released correctly if spawn + despawned in the same frame before ghost send system executes.")]
        public async Task GhostId_ReleasedInSameFrame()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("Test");
            var ghost = GameObject.Instantiate(prefab);
            Assert.That(ghost.Ghost.GhostId, Is.Not.EqualTo(0), "sanity check failed");
            var expectedGhostId = ghost.Ghost.GhostId;
            GameObject.Destroy(ghost.gameObject);
            await testWorld.TickMultipleAsync(10);
            Assert.That(testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(GhostInstance)).IsEmpty, "sanity check failed, server ghost shouldn't be here anymore");
            var secondGhost = GameObject.Instantiate(prefab);
            Assert.That(secondGhost.Ghost.GhostId, Is.EqualTo(expectedGhostId), "Ghost IDs are not reusable and are leaking!");
            await testWorld.TickMultipleAsync(10);
            Assert.That(secondGhost.Ghost.GhostId, Is.EqualTo(expectedGhostId), "sanity check failed, ghost ID changed after spawn!");
        }

        [Test(Description = "A client predicted spawn has no GhostId until the server confirms it")]
        public async Task GhostId_ClientPredictedSpawn_ThrowsUntilServerConfirms()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var spawner = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("Spawner");
            var predicted = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("PredictedSpawn");
            await testWorld.TickMultipleAsync(2);

            Object.Instantiate(spawner);
            await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);
            var clientSpawner = PredictionCallbackHelper.ClientInstances[0];

            GhostObject clientPredicted = null;
            clientSpawner.OnPredictionEvent += _ =>
            {
                if (clientPredicted == null && testWorld.GetNetworkTime(clientSpawner.Ghost.World).IsFirstTimeFullyPredictingTick)
                    clientPredicted = Object.Instantiate(predicted).GetComponent<GhostObject>();
            };
            var serverGhost = Object.Instantiate(predicted).GetComponent<GhostObject>();

            await testWorld.TickMultipleAsync(1);

            Assert.That(clientPredicted != null, Is.True, "client predicted spawn should have happened");
            Assert.Throws<System.InvalidOperationException>(() => _ = clientPredicted.GhostId);
            Assert.That(clientPredicted.GhostInfo.ghostId, Is.EqualTo(0));
            Assert.That(serverGhost.GhostId, Is.GreaterThan(0));

            await testWorld.TickMultipleAsync(k_TicksBeforeSpawn);

            Assert.That(clientPredicted != null, Is.True, "the predicted GameObject must be kept once the server confirms it");
            Assert.That(clientPredicted.GhostId, Is.EqualTo(serverGhost.GhostId));
            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(2), "the server ghost must not spawn a second client instance");

            await testWorld.TickMultipleAsync(10);
        }

        [Test(Description = "Canary to make sure if assumptions on how ghost IDs behave, that we get flagged by it.")]
        public async Task GhostId_AssignmentHappensInGhostSendSystem()
        {
            // We assume if we set the ghost ID override component, that we'll use that value to set the GhostInstance's value in the send system.
            // GhostObject sets both, GhostInstance and the override. This means if we change how overrides behave later and for example update the override in a system later,
            // then GhostObject will be desynced.
            // This test checks for this assumption.
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(userSystems: typeof(BeforeGhostSendSystem));
            await testWorld.ConnectAsync(enableGhostReplication: true);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("GhostIdCanary");
            await testWorld.TickMultipleAsync(1);

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            // test both ECS ghost and GO ghost.
            var prefabEntity = serverEntityManager.CreateEntityQuery(typeof(GhostCollectionPrefab)).GetSingletonBuffer<GhostCollectionPrefab>()[0].GhostPrefab;
            var ecsGhost = serverEntityManager.Instantiate(prefabEntity);
            var goGhost = Object.Instantiate(prefab).GetComponent<GhostObject>();

            var captured = false;
            var ecsInstanceBeforeSend = default(GhostInstance);
            var goInstanceBeforeSend = default(GhostInstance);
            var goOverrideBeforeSend = default(OverrideGhostData);
            var ecsHadOverride = false;
            var ecsHadCleanup = false;
            var goHadOverride = false;
            var goHadCleanup = false;
            testWorld.ServerWorld.GetExistingSystemManaged<BeforeGhostSendSystem>().OnUpdateCallback += world =>
            {
                if (captured)
                    return;
                captured = true;
                var em = world.EntityManager;
                ecsInstanceBeforeSend = em.GetComponentData<GhostInstance>(ecsGhost);
                ecsHadOverride = em.HasComponent<OverrideGhostData>(ecsGhost);
                ecsHadCleanup = em.HasComponent<GhostCleanup>(ecsGhost);
                goInstanceBeforeSend = em.GetComponentData<GhostInstance>(goGhost.Entity);
                goHadOverride = em.HasComponent<OverrideGhostData>(goGhost.Entity);
                if (goHadOverride)
                    goOverrideBeforeSend = em.GetComponentData<OverrideGhostData>(goGhost.Entity);
                goHadCleanup = em.HasComponent<GhostCleanup>(goGhost.Entity);
            };

            await testWorld.TickMultipleAsync(1);

            Assert.That(captured, Is.True, "the canary system never ran before GhostSendSystem");
            Assert.That(ecsInstanceBeforeSend.ghostId, Is.EqualTo(0), "an ECS spawn must still have no GhostId right before GhostSendSystem");
            Assert.That(ecsHadOverride, Is.False);
            Assert.That(ecsHadCleanup, Is.False);
            Assert.That(goInstanceBeforeSend.ghostId, Is.EqualTo(goGhost.GhostId), "a GhostObject spawn must already carry its GhostId right before GhostSendSystem");
            Assert.That(goHadOverride, Is.True, "a GhostObject spawn must hand its id to GhostSendSystem through OverrideGhostData");
            Assert.That(goOverrideBeforeSend.GhostId, Is.EqualTo(goInstanceBeforeSend.ghostId), "the override and GhostInstance must agree on the id right before GhostSendSystem");
            Assert.That(goOverrideBeforeSend.SpawnTick, Is.EqualTo(goInstanceBeforeSend.spawnTick), "the override and GhostInstance must agree on the spawn tick right before GhostSendSystem");
            Assert.That(goHadCleanup, Is.False);

            var ecsInstance = serverEntityManager.GetComponentData<GhostInstance>(ecsGhost);
            Assert.That(ecsInstance.ghostId, Is.GreaterThan(0), "GhostSendSystem must have assigned the ECS spawn its GhostId");
            Assert.That(ecsInstance.ghostId, Is.Not.EqualTo(goGhost.GhostId));
            Assert.That(Netcode.ResolveGhostObject(new SpawnedGhost(ecsInstance), testWorld.ServerWorld), Is.Null);
            Assert.That(serverEntityManager.HasComponent<GhostCleanup>(ecsGhost), Is.True);
            Assert.That(serverEntityManager.HasComponent<GhostCleanup>(goGhost.Entity), Is.True);
            Assert.That(serverEntityManager.HasComponent<OverrideGhostData>(goGhost.Entity), Is.False);
        }
    }
}
