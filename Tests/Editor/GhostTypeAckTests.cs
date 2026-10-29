using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.TestTools;

namespace Unity.Netcode.Tests
{
    internal class GhostTypeAckTests
    {
        static Entity CreateGhostPrefab(EntityManager entityManager, string name)
        {
            var prefab = entityManager.CreateEntity();
            entityManager.AddComponentData(prefab, LocalTransform.Identity);
            entityManager.AddComponentData(prefab, new Data());
            GhostPrefabCreation.ConvertToGhostPrefab(entityManager, prefab, new GhostPrefabCreation.Config
            {
                Name = name,
                Importance = 1,
                SupportedGhostModes = GhostModeMask.All,
                DefaultGhostMode = GhostMode.Interpolated,
                OptimizationMode = GhostOptimizationMode.Dynamic,
            });
            return prefab;
        }

        static NativeArray<GhostTypeAck> GetGhostTypeAcks(NetCodeTestWorld testWorld)
        {
            var entityManager = testWorld.ServerWorld.EntityManager;
            using var connectionQuery = entityManager.CreateEntityQuery(ComponentType.ReadOnly<NetworkId>(), ComponentType.ReadOnly<GhostTypeAck>());
            using var connections = connectionQuery.ToEntityArray(Allocator.Temp);
            Assert.AreEqual(1, connections.Length, "expected a single client connection");
            return entityManager.GetBuffer<GhostTypeAck>(connections[0]).ToNativeArray(Allocator.Temp);
        }

        static int CountClientGhostInstances(NetCodeTestWorld testWorld)
        {
            using var ghostQuery = testWorld.ClientWorlds[0].EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Data>());
            return ghostQuery.CalculateEntityCount();
        }

        [Test, Description("The server only acks the ghost types the client has actually loaded.")]
        public void ServerOnlyAcksGhostTypesLoadedByTheClient()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            var serverLoaded = CreateGhostPrefab(testWorld.ServerWorld.EntityManager, "GhostTypeAckLoaded");
            CreateGhostPrefab(testWorld.ServerWorld.EntityManager, "GhostTypeAckMissing");
            CreateGhostPrefab(testWorld.ClientWorlds[0].EntityManager, "GhostTypeAckLoaded");

            testWorld.Connect();
            testWorld.GoInGame();
            testWorld.TickMultiple(16);

            using var acks = GetGhostTypeAcks(testWorld);
            Assert.AreEqual(1, acks.Length, "the client must only ack the ghost type it has loaded");
            Assert.AreEqual(testWorld.ServerWorld.EntityManager.GetComponentData<GhostType>(serverLoaded), acks[0].GhostType);
        }

        [Test, Description("A client which loads only the second of two ghost types known to the server still receives ghosts of that type.")]
        public void ClientReceivesLoadedGhostTypeWhileEarlierTypeIsMissing()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            // Server "loads" ghost prefabs
            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var serverFirst = CreateGhostPrefab(serverEntityManager, "GhostTypeAckFirst");
            var serverSecond = CreateGhostPrefab(serverEntityManager, "GhostTypeAckSecond");

            testWorld.Connect();
            testWorld.GoInGame();
            testWorld.TickMultiple(4);

            // Verify the first ghost type is indexed where we expect
            var serverPrefabs = testWorld.GetSingletonBuffer<GhostCollectionPrefab>(testWorld.ServerWorld);
            Assert.AreEqual(2, serverPrefabs.Length);
            Assert.AreEqual(serverEntityManager.GetComponentData<GhostType>(serverFirst), serverPrefabs[0].GhostType);

            // Client "loads" second type
            CreateGhostPrefab(testWorld.ClientWorlds[0].EntityManager, "GhostTypeAckSecond");
            testWorld.TickMultiple(4);

            serverEntityManager.Instantiate(serverSecond);
            testWorld.TickMultiple(16);

            // The client can index both types but has only processed the second one.
            var clientSerializers = testWorld.GetSingletonBuffer<GhostCollectionPrefabSerializer>(testWorld.ClientWorlds[0]);
            Assert.AreEqual(2, testWorld.GetSingleton<GhostCollection>(testWorld.ClientWorlds[0]).NumLoadedPrefabs);
            Assert.IsFalse(clientSerializers[0].IsProcessed, "the missing first type must stay unprocessed on the client");
            Assert.IsTrue(clientSerializers[1].IsProcessed, "the loaded second type must be processed on the client");

            Assert.AreEqual(1, CountClientGhostInstances(testWorld), "the ghost of the type the client has loaded must be replicated even though an earlier type in the collection is not loaded");

            // Verify the client doesn't see the first ghost type yet even when spawned
            serverEntityManager.Instantiate(serverFirst);
            testWorld.TickMultiple(16);
            Assert.AreEqual(1, CountClientGhostInstances(testWorld), "ghosts of the type the client has not loaded must not be replicated");

            // Client "loads" second type now and is in sync with server
            CreateGhostPrefab(testWorld.ClientWorlds[0].EntityManager, "GhostTypeAckFirst");
            testWorld.TickMultiple(16);
            Assert.AreEqual(2, CountClientGhostInstances(testWorld), "once the client loads the first type its ghost must be replicated as well");
        }

        [Test, Description("Unloading a ghost prefab on the client stops the server from sending ghosts of that type, without affecting the other types.")]
        public void ServerStopsSendingGhostTypeUnloadedByTheClient()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var clientEntityManager = testWorld.ClientWorlds[0].EntityManager;
            var serverStaysLoaded = CreateGhostPrefab(serverEntityManager, "GhostTypeAckStaysLoaded");
            var serverGetsUnloaded = CreateGhostPrefab(serverEntityManager, "GhostTypeAckGetsUnloaded");
            CreateGhostPrefab(clientEntityManager, "GhostTypeAckStaysLoaded");
            var clientGetsUnloaded = CreateGhostPrefab(clientEntityManager, "GhostTypeAckGetsUnloaded");

            testWorld.Connect();
            testWorld.GoInGame();
            serverEntityManager.Instantiate(serverStaysLoaded);
            serverEntityManager.Instantiate(serverGetsUnloaded);
            testWorld.TickMultiple(16);

            Assert.AreEqual(2, CountClientGhostInstances(testWorld), "both ghosts must be replicated while both prefabs are loaded");
            using (var acks = GetGhostTypeAcks(testWorld))
                Assert.AreEqual(2, acks.Length, "both ghost types must be acked while both prefabs are loaded");

            // "Unload" one of the ghost prefabs on the client, the way unloading a sub-scene would.
            clientEntityManager.DestroyEntity(clientGetsUnloaded);
            testWorld.TickMultiple(8);

            using (var acks = GetGhostTypeAcks(testWorld))
            {
                Assert.AreEqual(1, acks.Length, "the unloaded ghost type must no longer be acked");
                Assert.AreEqual(serverEntityManager.GetComponentData<GhostType>(serverStaysLoaded), acks[0].GhostType);
            }

            // New instances of the unloaded type must not reach the client anymore...
            serverEntityManager.Instantiate(serverGetsUnloaded);
            testWorld.TickMultiple(16);
            Assert.AreEqual(2, CountClientGhostInstances(testWorld), "a ghost of the unloaded type must not be replicated");

            // ...while the type which is still loaded keeps streaming.
            serverEntityManager.Instantiate(serverStaysLoaded);
            testWorld.TickMultiple(16);
            Assert.AreEqual(3, CountClientGhostInstances(testWorld), "ghosts of the still loaded type must keep being replicated");
        }

        [Test, Description("A ghost type whose prefab exists on the client but fails GhostCollectionSystem processing must not be streamed to that client.")]
        public void ServerDoesNotStreamGhostTypeTheClientFailedToProcess()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var clientEntityManager = testWorld.ClientWorlds[0].EntityManager;
            var serverPrefab = CreateGhostPrefab(serverEntityManager, "GhostTypeAckBroken");
            var clientPrefab = CreateGhostPrefab(clientEntityManager, "GhostTypeAckBroken");
            // Corrupt the client prefab so ProcessGhostPrefab bails out every tick: the LinkedEntityGroup gets a child
            // the ghost meta data knows nothing about ("expects 1 child entities but 2 are present").
            var strayChild = clientEntityManager.CreateEntity(typeof(Prefab));
            clientEntityManager.GetBuffer<LinkedEntityGroup>(clientPrefab).Add(strayChild);

            testWorld.Connect();
            testWorld.GoInGame();
            serverEntityManager.Instantiate(serverPrefab);

            // The processing error is reported on every client tick, so collect the errors instead of expecting each.
            var errors = new List<string>();
            void CollectErrors(string condition, string stackTrace, LogType type)
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                    errors.Add(condition);
            }
            Application.logMessageReceived += CollectErrors;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                testWorld.TickMultiple(16);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
                Application.logMessageReceived -= CollectErrors;
            }
            foreach (var error in errors)
                TestContext.WriteLine($"[error] {error}");

            var clientSerializers = testWorld.GetSingletonBuffer<GhostCollectionPrefabSerializer>(testWorld.ClientWorlds[0]);
            Assert.AreEqual(1, clientSerializers.Length);
            Assert.IsFalse(clientSerializers[0].IsProcessed, "sanity: the client must have failed to process the prefab");

            using var acks = GetGhostTypeAcks(testWorld);
            Assert.AreEqual(0, acks.Length, "the client must not ack a ghost type it could not process");
            Assert.AreEqual(0, CountClientGhostInstances(testWorld), "no ghost of the unprocessed type must reach the client");
            foreach (var error in errors)
                Assert.IsTrue(error.StartsWith("The ghost GhostTypeAckBroken expects 1 child entities but 2 are present"), $"unexpected error on the client: {error}");
        }

        [Test, Description("A ghost type which fails GhostCollectionSystem processing on the server is never spawned or sent, while other ghost types keep streaming.")]
        public void ServerDoesNotSendGhostTypeItFailedToProcess()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var clientEntityManager = testWorld.ClientWorlds[0].EntityManager;
            var serverBroken = CreateGhostPrefab(serverEntityManager, "GhostTypeAckBroken");
            var serverValid = CreateGhostPrefab(serverEntityManager, "GhostTypeAckValid");
            // The client doesn't load the broken type
            CreateGhostPrefab(clientEntityManager, "GhostTypeAckValid");
            // Corrupt the GhostTypeAckBroken server prefab so ProcessGhostPrefab bails out every tick and leaves the serializer placeholder unprocessed
            var strayChild = serverEntityManager.CreateEntity(typeof(Prefab));
            serverEntityManager.GetBuffer<LinkedEntityGroup>(serverBroken).Add(strayChild);

            testWorld.Connect();
            testWorld.GoInGame();
            var brokenInstance = serverEntityManager.Instantiate(serverBroken);
            serverEntityManager.Instantiate(serverValid);

            // The GhostTypeAckBroken processing error is reported on every server tick, so collect the errors
            var errors = new List<string>();
            void CollectErrors(string condition, string stackTrace, LogType type)
            {
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                    return;
                lock (errors)
                    errors.Add(condition);
            }
            Application.logMessageReceivedThreaded += CollectErrors;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                testWorld.TickMultiple(16);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
                Application.logMessageReceivedThreaded -= CollectErrors;
            }
            foreach (var error in errors)
                TestContext.WriteLine($"[error] {error}");

            var serverSerializers = testWorld.GetSingletonBuffer<GhostCollectionPrefabSerializer>(testWorld.ServerWorld);
            Assert.AreEqual(2, serverSerializers.Length);
            var brokenIndex = serverSerializers[0].IsProcessed ? 1 : 0;
            Assert.IsFalse(serverSerializers[brokenIndex].IsProcessed, "the server must have failed to process the corrupted prefab");
            Assert.IsTrue(serverSerializers[1 - brokenIndex].IsProcessed, "the server must have processed the valid prefab");

            Assert.AreEqual(0, serverEntityManager.GetComponentData<GhostInstance>(brokenInstance).ghostId, "a ghost of an unprocessed type must not be spawned");
            Assert.AreEqual(1, CountClientGhostInstances(testWorld), "only the ghost of the processed type must reach the client");
            Assert.IsNotEmpty(errors, "the server must report the processing error");
            foreach (var error in errors)
                Assert.IsTrue(error.StartsWith("The ghost GhostTypeAckBroken expects 1 child entities but 2 are present"), $"unexpected error on the server: {error}");
        }

        [Test, Description("Streaming requests received in the same server tick apply in arrival order, so a stop followed by a start leaves the type acked and vice versa.")]
        public void ServerAppliesStreamingRequestsInArrivalOrder()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            NetcodeConfig.Global.GhostPrefabLoadingTimeout = -1;
            testWorld.CreateWorlds(true, 1);

            // We only need this prefab on the server as the client will just be sending the ack/de-ack rpc commands so
            // we can observe the reaction on the server side
            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var serverPrefab = CreateGhostPrefab(serverEntityManager, "GhostTypeAckOrdered");
            var ghostType = serverEntityManager.GetComponentData<GhostType>(serverPrefab);

            testWorld.Connect();
            testWorld.GoInGame();
            testWorld.TickMultiple(4);

            using var connectionQuery = serverEntityManager.CreateEntityQuery(ComponentType.ReadOnly<NetworkId>(), ComponentType.ReadOnly<GhostTypeAck>());
            var connection = connectionQuery.GetSingletonEntity();
            using (var acks = GetGhostTypeAcks(testWorld))
                Assert.AreEqual(0, acks.Length, "nothing is acked while the client does not report");

            // Simulate a stop then a start of the same ghost type arriving in the same frame
            CreateReceivedStreamingRequest(serverEntityManager, connection, ghostType, loaded: false);
            CreateReceivedStreamingRequest(serverEntityManager, connection, ghostType, loaded: true);
            testWorld.Tick();
            using (var acks = GetGhostTypeAcks(testWorld))
            {
                Assert.AreEqual(1, acks.Length, "a stop followed by a start must leave the type acked");
                Assert.AreEqual(ghostType, acks[0].GhostType);
            }

            // Simulate the reverse, a start and then stop should leave the ghost type un-acked on the client connection
            CreateReceivedStreamingRequest(serverEntityManager, connection, ghostType, loaded: true);
            CreateReceivedStreamingRequest(serverEntityManager, connection, ghostType, loaded: false);
            testWorld.Tick();
            using (var acks = GetGhostTypeAcks(testWorld))
                Assert.AreEqual(0, acks.Length, "a start followed by a stop must leave the type un-acked");
        }

        [Test, Description("A ghost group is only sent once the client has loaded the prefabs of every member.")]
        public void ServerWithholdsGhostGroupUntilEveryMemberTypeIsAcked()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            testWorld.CreateWorlds(true, 1);

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var clientEntityManager = testWorld.ClientWorlds[0].EntityManager;
            var serverRoot = CreateGhostGroupPrefab(serverEntityManager, "GhostTypeAckGroupRoot", isRoot: true);
            var serverMember = CreateGhostGroupPrefab(serverEntityManager, "GhostTypeAckGroupMember", isRoot: false);
            // The client has the root's prefab but not the member's.
            CreateGhostGroupPrefab(clientEntityManager, "GhostTypeAckGroupRoot", isRoot: true);

            testWorld.Connect();
            testWorld.GoInGame();
            var root = serverEntityManager.Instantiate(serverRoot);
            var member = serverEntityManager.Instantiate(serverMember);
            serverEntityManager.GetBuffer<GhostGroup>(root).Add(new GhostGroup { Value = member });
            testWorld.TickMultiple(16);

            using (var acks = GetGhostTypeAcks(testWorld))
                Assert.AreEqual(1, acks.Length, "only the root type is acked");
            // Neither the groups root nor the member ghost types have been sent
            Assert.AreEqual(0, CountClientGhostInstances(testWorld), "the group must be withheld while a member's prefab is missing on the client");

            // Load the groups member prefab and the whole group is now sent
            CreateGhostGroupPrefab(clientEntityManager, "GhostTypeAckGroupMember", isRoot: false);
            testWorld.TickMultiple(16);
            using (var acks = GetGhostTypeAcks(testWorld))
                Assert.AreEqual(2, acks.Length, "both types must be acked once both prefabs are loaded");
            Assert.AreEqual(2, CountClientGhostInstances(testWorld), "the root and the member must be replicated once every member type is loaded");
        }

        Entity CreateGhostGroupPrefab(EntityManager entityManager, string name, bool isRoot)
        {
            var prefab = entityManager.CreateEntity();
            entityManager.AddComponentData(prefab, LocalTransform.Identity);
            entityManager.AddComponentData(prefab, new Data());
            if (isRoot)
            {
                entityManager.AddBuffer<GhostGroup>(prefab);
                entityManager.AddComponentData(prefab, default(GhostGroupRoot));
            }
            else
            {
                entityManager.AddComponentData(prefab, default(GhostChildEntity));
            }
            GhostPrefabCreation.ConvertToGhostPrefab(entityManager, prefab, new GhostPrefabCreation.Config
            {
                Name = name,
                Importance = 1,
                SupportedGhostModes = GhostModeMask.All,
                DefaultGhostMode = GhostMode.Interpolated,
                OptimizationMode = GhostOptimizationMode.Dynamic,
            });
            return prefab;
        }

        void CreateReceivedStreamingRequest(EntityManager entityManager, Entity connection, in GhostType ghostType, bool loaded)
        {
            var request = entityManager.CreateEntity();
            entityManager.AddComponentData(request, GhostTypeStreamingRequest.Create(ghostType, loaded));
            entityManager.AddComponentData(request, new ReceiveRpcCommandRequest { SourceConnection = connection });
        }
    }
}
