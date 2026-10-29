using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using Unity.Netcode.NetcodeTime;
using Assert = UnityEngine.Assertions.Assert;

namespace Unity.Netcode.Tests
{
    internal class GhostInputBehaviourTests
    {
        [Test]
        public async Task GatherInput_IsCalledFor_PredictedGhost([Values] bool testInterpolated, [Values] NetcodeConfig.PartialTickMode partialTickMode)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest(partialTickMode: partialTickMode);
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("GatherInput", autoRegister: false).GetComponent<GhostObject>();
            prefab.HasOwner = true;
            prefab.SupportedGhostModes = testInterpolated ? GhostModeMask.Interpolated : GhostModeMask.Predicted;
            prefab.SupportAutoCommandTarget = true;
            prefab.gameObject.AddComponent<TestInputBehaviour>();
            Netcode.RegisterPrefab(prefab.gameObject);

            await testWorld.ConnectAsync(enableGhostReplication: true);

            //Runs for a bit to sync the initial network time etc etc.
            await testWorld.TickMultipleAsync(32); // stabilize ticks
            var serverGo = Object.Instantiate(prefab).gameObject;
            NetworkId clientId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            serverGo.GetComponent<GhostObject>().OwnerNetworkId = clientId;


            NetworkId hostId = NetworkId.Invalid;
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
            {
                hostId = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(NetworkId), typeof(LocalConnection)).GetSingleton<NetworkId>();
                var singleWorldOwnedGhost = Object.Instantiate(prefab).gameObject;
                singleWorldOwnedGhost.GetComponent<GhostObject>().OwnerNetworkId = hostId;
            }

            // Wait for the client side spawn
            await testWorld.TickMultipleAsync(4);
            // Now run a few ticks to let the test do its thing and collect inputs.
            // There should be partial ticks in there, but test logic should be fine with it.
            await testWorld.TickMultipleAsync(16);

            //This should have run for 1 ticks. So we should have as value 16 on the server
            //Same for the client. Client-side we need to get the spawned gameobject that match this one.
            //TODO-release@potentialUX: we need an easier way (in general, not just for sake of test) to map a GameObject to an entity to a Ghost ID. Useful for tools like mppm if we want to ping another ghost in a clone for example or for tools around binary world setup. Only useful for tooling though? Nothing runtime?
            var client = PredictionCallbackHelper.ClientInstances.First(o => o.Ghost.OwnerNetworkId == clientId);
            var clientGo = client.gameObject;
            GameObject hostGo = null;
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
            {
                hostGo = PredictionCallbackHelper.ServerInstances.First(o => o.Ghost.OwnerNetworkId == hostId).gameObject;
            }
            Assert.AreNotEqual(serverGo, clientGo);
            if (testInterpolated)
                Assert.IsFalse(clientGo.WorldExt().EntityManager.HasComponent<PredictedGhost>(clientGo.EntityExt(false)), "sanity check failed, client should not be a predicted ghost");

            //There is the command slack and frame update to consider, so the client will try to stay 3 tick ahead.
            //Considering we are seeing the last update of the server at this point, the delta in between the client
            //and server input value should be 4
            var expectedClientValue = 17;
            if (testInterpolated)
                expectedClientValue = 15;
            else if (partialTickMode == NetcodeConfig.PartialTickMode.FullTicksOnly)
                expectedClientValue = 16; // outside the loop the input struct holds the last full tick's input, the newest gather of a frame ending between two ticks is only in the buffer
            Assert.AreEqual(expectedClientValue, clientGo.GetComponent<TestInputBehaviour>().InputData.GetForCurrentTick().Value);
            Assert.AreEqual(testInterpolated ? 11 : 13, serverGo.GetComponent<TestInputBehaviour>().InputData.GetForCurrentTick().Value);
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
            {
                // host starts doing inputs sooner than an extra client, who's inputs will only update when it's spawned
                // there's no interpolated on hosts for now, so same value
                Assert.AreEqual(19, hostGo.GetComponent<TestInputBehaviour>().InputData.GetForCurrentTick().Value);
            }
        }

        [Test(Description = "On the server, a behaviour reading an input through GhostComponentRef sees what another behaviour on the same ghost captured through GhostInput. Gathers twice per tick: the server must see the last capture of each tick, and an InputEvent set once must be seen exactly once.")]
        public async Task GatherInput_InputSharedWithAnotherBehaviour_ServerSeesCapturedInput([Values(0, 2)] int forcedInputLatencyTicks)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            testWorld.SetForcedInputLatencyTicks((byte)forcedInputLatencyTicks);
            var prefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "PartialTickInput", autoRegister: false, typeof(PartialTickInputBehaviour), typeof(SharedInputReaderBehaviour)).GetComponent<GhostObject>();
            prefab.DefaultGhostMode = GhostMode.Predicted;
            prefab.HasOwner = true;
            prefab.SupportAutoCommandTarget = true;
            Netcode.RegisterPrefab(prefab.gameObject);

            await testWorld.ConnectAsync(enableGhostReplication: true);
            await testWorld.TickMultipleAsync(32); // stabilize ticks
            var clientOwnedGo = Object.Instantiate(prefab).gameObject;
            NetworkId clientId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            clientOwnedGo.GetComponent<GhostObject>().OwnerNetworkId = clientId;

            GameObject hostOwnedGo = null;
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
            {
                var hostId = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(NetworkId), typeof(LocalConnection)).GetSingleton<NetworkId>();
                hostOwnedGo = Object.Instantiate(prefab).gameObject;
                hostOwnedGo.GetComponent<GhostObject>().OwnerNetworkId = hostId;
            }

            // 4 ticks for the client spawn, then enough for the first gathered input (forced latency 2) to be simulated by the server, at two frames per tick
            await testWorld.TickMultipleAsync(24, 1f / 120f);

            var serverTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
            void AssertServerSawGatheredInput(PartialTickInputBehaviour gatherer, SharedInputReaderBehaviour serverReader)
            {
                // 24 gathers over 12 ticks, at least one tick must have gathered more than once
                Assert.IsTrue(gatherer.GatherCountPerTick.Values.Any(c => c > 1), "sanity check failed, expected several GatherInput calls within one tick");
                Assert.IsTrue(gatherer.LastWrittenPerTick.ContainsKey(serverTick), $"sanity check failed, nothing gathered for {serverTick.ToFixedString()}");
                Assert.IsTrue(serverReader.ServerSeenPerTick.ContainsKey(serverTick), $"sanity check failed, server did not simulate {serverTick.ToFixedString()}");
                foreach (var kv in serverReader.ServerSeenPerTick)
                {
                    if (!gatherer.LastWrittenPerTick.TryGetValue(kv.Key, out var written))
                        continue; // simulated before the owner started gathering
                    var seen = kv.Value;
                    Assert.AreEqual(written.Angle, seen.Angle, $"tick {kv.Key.ToFixedString()}");
                    Assert.AreEqual(written.Delta, seen.Delta, $"tick {kv.Key.ToFixedString()}");
                }
                Assert.AreEqual(1, serverReader.ServerSeenPerTick.Values.Count(seen => seen.Event.IsSet), "an InputEvent set once must be seen exactly once by the server");
            }

            var clientGatherer = Object.FindObjectsByType<PartialTickInputBehaviour>(FindObjectsSortMode.None).First(b => !b.Ghost.IsPrefab() && b.Ghost.World == testWorld.ClientWorlds[0] && b.Ghost.OwnerNetworkId == clientId);
            AssertServerSawGatheredInput(clientGatherer, clientOwnedGo.GetComponent<SharedInputReaderBehaviour>());
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                AssertServerSawGatheredInput(hostOwnedGo.GetComponent<PartialTickInputBehaviour>(), hostOwnedGo.GetComponent<SharedInputReaderBehaviour>());
        }

        [Test(Description = "A GhostBehaviour writes the input of another ghost owned by the same connection through its GhostComponentRef. The value must reach the server.")]
        public async Task GatherInput_CanWriteInputOfAnotherOwnedGhost([Values(0, 2)] int forcedInputLatencyTicks)
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            testWorld.SetForcedInputLatencyTicks((byte)forcedInputLatencyTicks);
            var writerPrefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "RemoteInputWriter", autoRegister: false, typeof(RemoteInputWriterTestBehaviour)).GetComponent<GhostObject>();
            writerPrefab.DefaultGhostMode = GhostMode.Predicted;
            writerPrefab.HasOwner = true;
            writerPrefab.SupportAutoCommandTarget = true;
            var targetPrefab = GhostObjectPrefabHelper.CreateGhostBehaviourPrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, "RemoteInputTarget", autoRegister: false, typeof(RemoteInputTargetBehaviour)).GetComponent<GhostObject>();
            targetPrefab.DefaultGhostMode = GhostMode.Predicted;
            targetPrefab.HasOwner = true;
            targetPrefab.SupportAutoCommandTarget = true;
            Netcode.RegisterPrefab(writerPrefab.gameObject);
            Netcode.RegisterPrefab(targetPrefab.gameObject);

            await testWorld.ConnectAsync(enableGhostReplication: true);
            await testWorld.TickMultipleAsync(32); // stabilize ticks
            NetworkId clientId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            var clientOwnedWriter = Object.Instantiate(writerPrefab);
            clientOwnedWriter.OwnerNetworkId = clientId;
            var clientOwnedTarget = Object.Instantiate(targetPrefab);
            clientOwnedTarget.OwnerNetworkId = clientId;

            GhostObject hostOwnedWriter = null;
            GhostObject hostOwnedTarget = null;
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
            {
                var hostId = testWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(NetworkId), typeof(LocalConnection)).GetSingleton<NetworkId>();
                hostOwnedWriter = Object.Instantiate(writerPrefab);
                hostOwnedWriter.OwnerNetworkId = hostId;
                hostOwnedTarget = Object.Instantiate(targetPrefab);
                hostOwnedTarget.OwnerNetworkId = hostId;
            }

            await testWorld.TickMultipleAsync(12); // 4 for the client spawn, then enough for the first gathered input (forced latency 2) to be simulated by the server

            var serverTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
            void AssertTargetReceivedWrittenInput(RemoteInputWriterTestBehaviour writer, GhostObject serverSideTarget)
            {
                Assert.IsNotNull(writer.Target, "sanity check failed, writer never found its target");
                Assert.IsTrue(writer.LastWrittenPerTick.TryGetValue(serverTick, out var written), $"sanity check failed, nothing written for {serverTick.ToFixedString()}");
                var buffer = testWorld.ServerWorld.EntityManager.GetBuffer<InputBufferData<RemoteWrittenInput>>(serverSideTarget.Entity);
                Assert.IsTrue(buffer.GetDataAtTick(serverTick, out var received) && received.Tick == serverTick, $"sanity check failed, no input received for {serverTick.ToFixedString()}");
                Assert.AreEqual(written, received.InternalInput.Value, "the value written from the other ghost must reach the server");
            }

            var clientWriter = Object.FindObjectsByType<RemoteInputWriterTestBehaviour>(FindObjectsSortMode.None).First(b => !b.Ghost.IsPrefab() && b.Ghost.World == testWorld.ClientWorlds[0] && b.Ghost.OwnerNetworkId == clientId);
            AssertTargetReceivedWrittenInput(clientWriter, clientOwnedTarget);
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                AssertTargetReceivedWrittenInput(hostOwnedWriter.GetComponent<RemoteInputWriterTestBehaviour>(), hostOwnedTarget);
        }

        [Test]
        public async Task CanGetCurrentAndPreviousInputData()
        {
            await using var testWorld = new NetCodeTestWorld();
            await testWorld.SetupGameObjectTest();
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("PredictedCube", autoRegister: false).GetComponent<GhostObject>();
            prefab.SupportedGhostModes = GhostModeMask.Predicted;
            prefab.HasOwner = true;
            prefab.SupportAutoCommandTarget = true;
            prefab.gameObject.AddComponent<TestInputBehaviour>();
            Netcode.RegisterPrefab(prefab.gameObject);

            await testWorld.ConnectAsync(enableGhostReplication: true);

            //sync network time, so client does not skip ticks
            await testWorld.TickMultipleAsync(32);
            //We should be 4 ahead the server
            var serverTick = testWorld.GetNetworkTime(testWorld.ServerWorld).ServerTick;
            var clientTick = testWorld.GetNetworkTime(testWorld.ClientWorlds[0]).ServerTick;
            Assert.AreEqual(4, clientTick.TicksSince(serverTick));
            var serverGo = Object.Instantiate(prefab);
            serverGo.GetComponent<GhostObject>().OwnerNetworkId = new NetworkId() { Value = 1 };
            //do some ticks and yield to start all the GhostBehaviours.
            for (int i = 0; i < 16; ++i)
            {
                await Awaitable.NextFrameAsync();
                await testWorld.TickAsync();
            }
        }

        [Test(Description = "make sure input gathering is only called on client, only on owner")]
        public async Task TestInputs_RespectsOwnership()
        {
            await using var testWorld = new NetCodeTestWorld();

            await testWorld.SetupGameObjectTest(clientCount: 2); // one client that owns the ghost, the other that doesn't
            var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab("PredictedCube", autoRegister: false).GetComponent<GhostObject>();
            prefab.HasOwner = true;
            prefab.DefaultGhostMode = GhostMode.Predicted; // both client 0 and 1 predict the ghost, but since only client 0 owns it, only it has input authority
            prefab.SupportAutoCommandTarget = true;
            Netcode.RegisterPrefab(prefab.gameObject);

            await testWorld.ConnectAsync(enableGhostReplication: true);
            var serverGhost = GameObject.Instantiate(prefab);
            serverGhost.OwnerNetworkId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[0]);
            await testWorld.TickUntilClientsHaveAllGhostsAsync();

            var client0Ghost = PredictionCallbackHelper.ClientInstances.First(o => o.Ghost.World == testWorld.ClientWorlds[0]);
            var client1Ghost = PredictionCallbackHelper.ClientInstances.First(o => o.Ghost.World == testWorld.ClientWorlds[1]);

            // client 0 should be the owner and so should have input gathering
            // client 1 and server should not have input gathering

            void InvalidInputGathering(GameObject o)
            {
                Assert.IsFalse(true, "there shouldn't be any input gathering here");
            }
            client1Ghost.OnInputEvent += InvalidInputGathering;
            serverGhost.GetComponent<PredictionCallbackHelper>().OnInputEvent += InvalidInputGathering;
            int validInputCount = 0;
            client0Ghost.OnInputEvent += o =>
            {
                Assert.AreEqual(testWorld.ClientWorlds[0], o.GetComponent<GhostObject>().World);
                validInputCount += 1;
            };

            await testWorld.TickMultipleAsync(1);
            Assert.AreEqual(1, validInputCount);

            // validate if a new ghost that's owned by 1 appears, that ownership is still respected
            var serverGhost_B = GameObject.Instantiate(prefab);
            serverGhost_B.OwnerNetworkId = testWorld.GetSingleton<NetworkId>(testWorld.ClientWorlds[1]);
            await testWorld.TickMultipleAsync(4);
            var client0Ghost_B = PredictionCallbackHelper.ClientInstances.First(o => o != client0Ghost && o.Ghost.World == testWorld.ClientWorlds[0]);
            var client1Ghost_B = PredictionCallbackHelper.ClientInstances.First(o => o != client1Ghost && o.Ghost.World == testWorld.ClientWorlds[1]);

            client0Ghost_B.OnInputEvent += InvalidInputGathering;
            serverGhost_B.GetComponent<PredictionCallbackHelper>().OnInputEvent += InvalidInputGathering;
            var validInputCount_B = 0;
            client1Ghost_B.OnInputEvent += o =>
            {
                validInputCount_B += 1;
            };
            await testWorld.TickMultipleAsync(1);
            Assert.AreEqual(1, validInputCount_B);

            await testWorld.TickMultipleAsync(32); // run multiple ticks, validate there's no error log
        }
    }
}
