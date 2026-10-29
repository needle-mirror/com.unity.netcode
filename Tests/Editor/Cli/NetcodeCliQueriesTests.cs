using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Entities;
using Unity.Netcode.Editor.Cli;
using Unity.Netcode.Editor.Tracing.UI;
using Unity.Netcode.Tracing;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Covers the query layer behind the netcode CLI commands. The commands themselves only compile with
    /// com.unity.pipeline installed, so these tests are what keeps the logic compiled and checked in CI.
    /// </summary>
    [Ignore("Loads project ghost prefabs, which then auto register in every later NetCodeTestWorld. Re-enable once the test world isolates itself from them.")]
    internal class NetcodeCliQueriesTests
    {
        NetCodeTestWorld m_TestWorld;

        [SetUp]
        public void SetUp()
        {
            m_TestWorld = new NetCodeTestWorld();
        }

        [TearDown]
        public void TearDown()
        {
            m_TestWorld?.Dispose();
            m_TestWorld = null;
        }

        void CreateConnectedWorlds(GhostMode ghostMode = GhostMode.Predicted, int ghostCount = 2)
        {
            m_TestWorld.Bootstrap(true);
            var prefab = new GameObject("CliTestGhost");
            var authoring = prefab.AddComponent<GhostAuthoringComponent>();
            authoring.DefaultGhostMode = ghostMode;
            authoring.HasOwner = true;
            Assert.IsTrue(m_TestWorld.CreateGhostCollection(prefab));
            m_TestWorld.CreateWorlds(true, 1);
            m_TestWorld.Connect();
            m_TestWorld.GoInGame();
            var serverEntityManager = m_TestWorld.ServerWorld.EntityManager;
            for (var i = 0; i < ghostCount; i++)
            {
                var ghost = m_TestWorld.SpawnOnServer(0);
                // Owner predicted ghosts must have a valid owner; -1 means "owned by nobody".
                serverEntityManager.SetComponentData(ghost, new GhostOwner { NetworkId = -1 });
            }
            m_TestWorld.TickUntilClientsHaveAllGhosts();
        }

        static void AssumeSeparateWorlds()
        {
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                Assert.Ignore("Needs separate client and server worlds.");
        }

        /// <summary>
        /// Play mode options that keep the domain, so a test's fixture survives entering play mode. Restore the
        /// returned previous options when done.
        /// </summary>
        internal static (bool Enabled, EnterPlayModeOptions Options) KeepDomainInPlayMode()
        {
            var previous = (EditorSettings.enterPlayModeOptionsEnabled, EditorSettings.enterPlayModeOptions);
            EditorSettings.enterPlayModeOptionsEnabled = true;
            EditorSettings.enterPlayModeOptions = EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload;
            return previous;
        }

        internal static void RestorePlayModeOptions((bool Enabled, EnterPlayModeOptions Options) previous)
        {
            EditorSettings.enterPlayModeOptionsEnabled = previous.Enabled;
            EditorSettings.enterPlayModeOptions = previous.Options;
        }

        /// <summary>Disposes the netcode worlds the project's bootstrap created on entering play mode, so the queries see only the test's.</summary>
        internal static void DisposeBootstrapWorlds()
        {
            var bootstrapWorlds = new List<World>();
            foreach (var world in World.All)
            {
                if (world.IsCreated && world.IsNetcode())
                    bootstrapWorlds.Add(world);
            }
            foreach (var world in bootstrapWorlds)
                world.Dispose();
        }

        /// <summary>Ticks the test worlds every editor frame until the task completes, as play mode would tick real worlds.</summary>
        internal static IEnumerator TickUntilDone(NetCodeTestWorld testWorld, Task task, double timeoutSeconds = 20)
        {
            var deadline = EditorApplication.timeSinceStartup + timeoutSeconds;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < deadline)
            {
                testWorld.Tick();
                yield return null;
            }
            Assert.IsTrue(task.IsCompleted, "The query didn't finish.");
            if (task.IsFaulted)
                throw task.Exception.InnerException;
        }

        static Entity ClientConnection(World clientWorld)
        {
            using var query = clientWorld.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<NetworkStreamConnection>());
            return query.GetSingletonEntity();
        }

        [UnityTest]
        public IEnumerator Reconnect_InPlayMode_ConnectsTheClientAgain()
        {
            AssumeSeparateWorlds();
            var options = KeepDomainInPlayMode();
            try
            {
                // The test worlds must be made in play mode, after the bootstrap's own are gone.
                m_TestWorld.Dispose();
                m_TestWorld = null;
                yield return new EnterPlayMode();
                DisposeBootstrapWorlds();
                m_TestWorld = new NetCodeTestWorld();
                CreateConnectedWorlds();
                var clientWorld = m_TestWorld.ClientWorlds[0];
                var firstConnection = ClientConnection(clientWorld);

                // Only the connection is under test, so don't wait for in game.
                var reconnect = NetcodeCliQueries.ReconnectAsync(clientWorld.Name, false, 10);
                yield return TickUntilDone(m_TestWorld, reconnect);
                Assert.IsTrue(reconnect.Result.Ready, reconnect.Result.Reason);
                Assert.AreEqual(1, reconnect.Result.Worlds.Single().Connected);
                Assert.AreNotEqual(firstConnection, ClientConnection(clientWorld), "The client connected again, as a new connection.");

                m_TestWorld.Dispose();
                m_TestWorld = null;
                yield return new ExitPlayMode();
            }
            finally
            {
                RestorePlayModeOptions(options);
            }
        }

        [Test]
        public void ListWorlds_ReportsWorldTypesConnectionsAndGhosts()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var result = NetcodeCliQueries.ListWorlds();

            var server = result.Worlds.Single(w => w.Name == m_TestWorld.ServerWorld.Name);
            var client = result.Worlds.Single(w => w.Name == m_TestWorld.ClientWorlds[0].Name);
            Assert.AreEqual("server", server.WorldType);
            Assert.AreEqual("client", client.WorldType);
            Assert.AreEqual(1, server.InGameConnectionCount);
            Assert.AreEqual(1, client.InGameConnectionCount);
            Assert.AreEqual(2, server.GhostCount);
            Assert.AreEqual(2, client.GhostCount);
            Assert.IsNotNull(server.ServerTick);
        }

        [Test]
        public void WorldTypeFilter_SelectsWorldsByWorldType()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var servers = NetcodeCliQueries.ListWorlds(worldType: "server").Worlds;
            Assert.AreEqual(m_TestWorld.ServerWorld.Name, servers.Single().Name);
            var clients = NetcodeCliQueries.GetConnectionState(null, worldType: "Client").Worlds;
            Assert.AreEqual(m_TestWorld.ClientWorlds[0].Name, clients.Single().World);

            var noHost = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.GetNetcodeWorlds(null, worldType: "host"));
            StringAssert.Contains("world type host", noHost.Message);
            var badWorldType = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.GetNetcodeWorlds(null, worldType: "spectator"));
            StringAssert.Contains("thin_client", badWorldType.Message);
        }

        [Test]
        public void Readiness_ReportsConnectionsInGameAndGhosts()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var ready = NetcodeCliQueries.GetReadiness(null, null, minClients: 1, requireInGame: true);
            Assert.IsTrue(ready.Ready, ready.Reason);
            var client = ready.Worlds.Single(w => w.WorldType == "client");
            Assert.AreEqual(1, client.InGame);
            Assert.AreEqual(2, client.GhostsInstantiated);

            var waitingForTwo = NetcodeCliQueries.GetReadiness(null, "server", minClients: 2, requireInGame: true);
            Assert.IsFalse(waitingForTwo.Ready);
            StringAssert.Contains("1 of 2", waitingForTwo.Reason);
        }

        [Test]
        public void DisconnectAndKick_RequestDisconnects()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();
            var clientId = NetcodeCliQueries.GetConnectionState(null, "client").Worlds.Single().Connections.Single().NetworkId.Value;

            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.Kick(clientId + 100, null));
            var kicked = NetcodeCliQueries.Kick(clientId, null);
            CollectionAssert.AreEqual(new[] { m_TestWorld.ServerWorld.Name }, kicked.AppliedTo);
            m_TestWorld.TickMultiple(8);
            Assert.IsFalse(NetcodeCliQueries.GetReadiness(null, "client", 0, false).Ready, "The kicked client is disconnected.");

            var nothingLeft = NetcodeCliQueries.Disconnect(null);
            Assert.IsTrue(nothingLeft.Skipped.ContainsKey(m_TestWorld.ClientWorlds[0].Name));
        }

        [Test]
        public void SessionWaits_OutsidePlayMode_AskForPlayMode()
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => NetcodeCliQueries.WaitReadyAsync(null, null, 0, true, 5));
            Assert.ThrowsAsync<ArgumentException>(() => NetcodeCliQueries.WaitReadyAsync(null, null, -1, true, 5));
            Assert.ThrowsAsync<ArgumentException>(() => NetcodeCliQueries.WaitReadyAsync(null, null, 0, true, 0));
            Assert.ThrowsAsync<ArgumentException>(() => NetcodeCliQueries.WaitReadyAsync(null, null, 0, true, float.NaN));
            Assert.ThrowsAsync<InvalidOperationException>(() => NetcodeCliQueries.ReconnectAsync(null, true, 5));
        }

        [Test]
        public void Config_SetValidatesSavesAndRestores()
        {
            var config = NetcodeCliQueries.GetConfig();
            Assert.IsTrue(config.Fields.ContainsKey("max_connect_attempts"));
            CollectionAssert.Contains(config.EnumValues["host_world_mode_selection"], "SingleWorld");
            var previous = config.Fields["max_connect_attempts"].ToString();
            var heartbeat = config.Fields["heartbeat_timeout_ms"].ToString();
            var disconnect = config.Fields["disconnect_timeout_ms"].ToString();
            try
            {
                var dryRun = NetcodeCliQueries.SetConfig("max_connect_attempts", "9", dryRun: true);
                Assert.AreEqual(9L, dryRun.Value);
                Assert.AreEqual(previous, NetcodeCliQueries.GetConfig().Fields["max_connect_attempts"].ToString(), "dry_run saves nothing.");

                NetcodeCliQueries.SetConfig("MAX_CONNECT_ATTEMPTS", "9", dryRun: false);
                Assert.AreEqual(9, NetcodeCliQueries.GetGlobalConfig().MaxConnectAttempts);

                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetConfig("max_connect_attempts", "many", false));
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetConfig("host_world_mode_selection", "ThreeWorlds", false));
                var unknown = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetConfig("simulation_tick_rate", "60", false));
                StringAssert.Contains("client_server_tick_rate.simulation_tick_rate", unknown.Message, "An unknown name suggests the full path.");

                NetcodeCliQueries.SetConfig("disconnect_timeout_ms", "1000", false);
                NetcodeCliQueries.SetConfig("heartbeat_timeout_ms", "2000", false);
                var codes = NetcodeCliQueries.ValidateConfig().Issues.Select(i => i.Code).ToList();
                CollectionAssert.Contains(codes, "HEARTBEAT_TIMEOUT");
            }
            finally
            {
                NetcodeCliQueries.SetConfig("max_connect_attempts", previous, false);
                NetcodeCliQueries.SetConfig("heartbeat_timeout_ms", heartbeat, false);
                NetcodeCliQueries.SetConfig("disconnect_timeout_ms", disconnect, false);
            }
        }

        [Test]
        public void ToSnakeCase_KeepsAcronymsTogether()
        {
            Assert.AreEqual("connect_timeout_ms", NetcodeCliQueries.ToSnakeCase("ConnectTimeoutMS"));
            Assert.AreEqual("client_server_tick_rate", NetcodeCliQueries.ToSnakeCase("ClientServerTickRate"));
            Assert.AreEqual("is_global_config", NetcodeCliQueries.ToSnakeCase("m_IsGlobalConfig"));
        }

        [Test]
        public void LogLevel_SetsAndClearsTheEditorOverride()
        {
            var previous = (MultiplayerPlayModePreferences.ApplyLoggerSettings, MultiplayerPlayModePreferences.TargetLogLevel, MultiplayerPlayModePreferences.TargetShouldDumpPackets);
            try
            {
                var set = NetcodeCliQueries.SetLogLevel(NetDebug.LogLevelType.Debug, dumpPackets: true);
                Assert.IsTrue(set.Current.Active);
                Assert.AreEqual("Debug", set.Current.LogLevel);
                Assert.IsNotNull(set.PacketDumpFolder);
                Assert.AreEqual(NetDebug.LogLevelType.Debug, MultiplayerPlayModePreferences.TargetLogLevel);

                var cleared = NetcodeCliQueries.ClearLogLevel();
                Assert.IsFalse(cleared.Current.Active);
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetLogLevel((NetDebug.LogLevelType)42, false));
            }
            finally
            {
                MultiplayerPlayModePreferences.ApplyLoggerSettings = previous.Item1;
                MultiplayerPlayModePreferences.TargetLogLevel = previous.Item2;
                MultiplayerPlayModePreferences.TargetShouldDumpPackets = previous.Item3;
            }
        }

        [Test]
        public void Ghosts_ListGetAndDiffServerAgainstClient()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds(GhostMode.Interpolated, ghostCount: 1);

            var listed = NetcodeCliQueries.ListGhostInstances(null, "server", "CliTestGhost", 10);
            var ghostId = listed.Worlds.Single().Ghosts.Single().GhostId;

            var state = NetcodeCliQueries.GetGhost(ghostId, null, null, null);
            Assert.AreEqual(2, state.Worlds.Count, "Both the server and the client have the ghost.");
            var serverState = state.Worlds.Single(w => w.WorldType == "server");
            Assert.AreEqual("CliTestGhost", serverState.GhostType);
            Assert.IsTrue(serverState.Components.ContainsKey(nameof(Unity.Transforms.LocalTransform)), "LocalTransform is replicated by default.");
            var transform = (Dictionary<string, object>)serverState.Components[nameof(Unity.Transforms.LocalTransform)];
            Assert.IsTrue(transform.ContainsKey("Position.x"));

            var settled = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10);
            Assert.AreEqual(0, settled.Clients.Single().MismatchCount, "A ghost at rest matches.");

            // Move it on the server only, without ticking, so the client still has the old position.
            var serverEntity = m_TestWorld.TryGetSingletonEntity<GhostInstance>(m_TestWorld.ServerWorld);
            var serverEm = m_TestWorld.ServerWorld.EntityManager;
            var moved = serverEm.GetComponentData<Unity.Transforms.LocalTransform>(serverEntity);
            moved.Position.x += 5;
            serverEm.SetComponentData(serverEntity, moved);
            var diff = NetcodeCliQueries.DiffGhost(ghostId, new[] { "LocalTransform" }, 0.001f, 10).Clients.Single();
            var mismatch = diff.Mismatches.Single(m => m.Field == "LocalTransform.Position.x");
            Assert.AreEqual(5.0, mismatch.Delta.Value, 0.01);

            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.GetGhost(ghostId + 1000, null, null, null));
        }

        internal struct CliPartialUInt2
        {
            public uint x;
            [GhostField(SendData = false)] public uint y;
        }

        // Only Sent, Partial.x, Target and SentProperty are replicated.
        internal struct CliReplicatedData : IComponentData
        {
            [GhostField] public int Sent;
            public int NotSent;
            [GhostField] public CliPartialUInt2 Partial;
            [GhostField] public Entity Target;
            [GhostField] public int SentProperty { get; set; }
        }

        // Replicates only its enabled bit.
        [GhostEnabledBit]
        internal struct CliReplicatedFlag : IComponentData, IEnableableComponent
        {
        }

        [GhostComponent(SendTypeOptimization = GhostSendType.AllClients)]
        internal struct CliReplicatedElement : IBufferElementData
        {
            [GhostField] public int Value;
            [GhostField(SendData = false)] public int Local;
        }

        class CliReplicatedConverter : TestNetCodeAuthoring.IConverter
        {
            public void Bake(GameObject gameObject, IBaker baker)
            {
                var entity = baker.GetEntity(TransformUsageFlags.Dynamic);
                baker.AddComponent(entity, new CliReplicatedData());
                baker.AddBuffer<CliReplicatedElement>(entity);
                baker.AddComponent<CliReplicatedFlag>(entity);
            }
        }

        [Test]
        public void Ghosts_GetAndDiffReadOnlyTheFieldsTheGhostSends()
        {
            AssumeSeparateWorlds();
            m_TestWorld.Bootstrap(true);
            var prefab = new GameObject("CliReplicatedGhost");
            prefab.AddComponent<TestNetCodeAuthoring>().Converter = new CliReplicatedConverter();
            prefab.AddComponent<GhostAuthoringComponent>().DefaultGhostMode = GhostMode.Interpolated;
            Assert.IsTrue(m_TestWorld.CreateGhostCollection(prefab));
            m_TestWorld.CreateWorlds(true, 1);
            m_TestWorld.Connect();
            m_TestWorld.GoInGame();
            var serverEntity = m_TestWorld.SpawnOnServer(0);
            var serverEm = m_TestWorld.ServerWorld.EntityManager;
            serverEm.SetComponentData(serverEntity, new CliReplicatedData { Sent = 1, NotSent = 2, Partial = new CliPartialUInt2 { x = 3, y = 4 }, Target = serverEntity, SentProperty = 9 });
            var elements = serverEm.GetBuffer<CliReplicatedElement>(serverEntity);
            elements.Add(new CliReplicatedElement { Value = 5, Local = 6 });
            elements.Add(new CliReplicatedElement { Value = 7, Local = 8 });
            m_TestWorld.TickUntilClientsHaveAllGhosts();
            m_TestWorld.TickMultiple(16);
            var ghostId = serverEm.GetComponentData<GhostInstance>(serverEntity).ghostId;

            var server = NetcodeCliQueries.GetGhost(ghostId, null, "server", null).Worlds.Single();
            var data = (Dictionary<string, object>)server.Components[nameof(CliReplicatedData)];
            CollectionAssert.AreEquivalent(new[] { "Sent", "Partial.x", "Target", "SentProperty" }, data.Keys);
            Assert.AreEqual(9, data["SentProperty"]);
            // A ghost reference reads as the ghost, not the world's local entity, so server and client agree.
            StringAssert.StartsWith($"ghost {ghostId}, spawn tick ", (string)data["Target"]);
            Assert.AreEqual(true, ((Dictionary<string, object>)server.Components[nameof(CliReplicatedFlag)])["enabled"]);
            var buffer = (Dictionary<string, object>)server.Components[nameof(CliReplicatedElement)];
            CollectionAssert.AreEquivalent(new[] { "length", "[0].Value", "[1].Value" }, buffer.Keys);
            Assert.AreEqual(7, buffer["[1].Value"]);
            var named = NetcodeCliQueries.GetGhost(ghostId, null, "server", new[] { nameof(CliReplicatedData) }).Worlds.Single();
            CollectionAssert.Contains(((Dictionary<string, object>)named.Components[nameof(CliReplicatedData)]).Keys, "NotSent", "Named components show every field.");

            // The client never receives NotSent, Partial.y or Local, so they differ but aren't compared.
            var settled = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual(0, settled.MismatchCount, string.Join(", ", settled.Mismatches.Select(m => m.Field)));

            // Change an element on the server only, keeping the length.
            elements = serverEm.GetBuffer<CliReplicatedElement>(serverEntity);
            elements[1] = new CliReplicatedElement { Value = 70, Local = 8 };
            var diff = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual($"{nameof(CliReplicatedElement)}.[1].Value", diff.Mismatches.Single().Field);

            // Disable the flag on the server only: its replicated enabled bit differs.
            elements = serverEm.GetBuffer<CliReplicatedElement>(serverEntity);
            elements[1] = new CliReplicatedElement { Value = 7, Local = 8 };
            serverEm.SetComponentEnabled<CliReplicatedFlag>(serverEntity, false);
            diff = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual($"{nameof(CliReplicatedFlag)}.enabled", diff.Mismatches.Single().Field);

            // A replicated property is compared too.
            serverEm.SetComponentEnabled<CliReplicatedFlag>(serverEntity, true);
            var changed = serverEm.GetComponentData<CliReplicatedData>(serverEntity);
            changed.SentProperty = 10;
            serverEm.SetComponentData(serverEntity, changed);
            diff = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual($"{nameof(CliReplicatedData)}.SentProperty", diff.Mismatches.Single().Field);

            // get previews 32 elements of a long buffer; diff compares every element.
            changed.SentProperty = 9;
            serverEm.SetComponentData(serverEntity, changed);
            elements = serverEm.GetBuffer<CliReplicatedElement>(serverEntity);
            for (var i = elements.Length; i < 40; i++)
                elements.Add(new CliReplicatedElement { Value = i });
            m_TestWorld.TickMultiple(16);
            buffer = (Dictionary<string, object>)NetcodeCliQueries.GetGhost(ghostId, null, "server", null).Worlds.Single().Components[nameof(CliReplicatedElement)];
            Assert.AreEqual(40, buffer["length"]);
            Assert.AreEqual(32, buffer["elements_shown"]);
            settled = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual(0, settled.MismatchCount, string.Join(", ", settled.Mismatches.Select(m => m.Field)));
            elements = serverEm.GetBuffer<CliReplicatedElement>(serverEntity);
            elements[35] = new CliReplicatedElement { Value = 350 };
            diff = NetcodeCliQueries.DiffGhost(ghostId, null, 0.001f, 10).Clients.Single();
            Assert.AreEqual($"{nameof(CliReplicatedElement)}.[35].Value", diff.Mismatches.Single().Field);
        }

        [Test]
        public void AuditGhosts_FindsInspectorErrors()
        {
            const string folder = "Assets/NetcodeCliAuditTests";
            AssetDatabase.CreateFolder("Assets", "NetcodeCliAuditTests");
            try
            {
                var go = new GameObject("CliBadGhost");
                var authoring = go.AddComponent<GhostAuthoringComponent>();
                authoring.DefaultGhostMode = GhostMode.OwnerPredicted;
                authoring.HasOwner = false;
                var badGhost = PrefabUtility.SaveAsPrefabAsset(go, $"{folder}/CliBadGhost.prefab");
                UnityEngine.Object.DestroyImmediate(go);

                // A non-ghost prefab holding a nested ghost prefab instance is valid; it's no ghost itself.
                var container = new GameObject("CliGhostContainer");
                ((GameObject)PrefabUtility.InstantiatePrefab(badGhost)).transform.SetParent(container.transform);
                PrefabUtility.SaveAsPrefabAsset(container, $"{folder}/CliGhostContainer.prefab");
                UnityEngine.Object.DestroyImmediate(container);

                var result = NetcodeCliQueries.AuditGhosts(folder, 10);

                Assert.IsFalse(result.Issues.Any(i => i.Code == "GHOST_NOT_ON_ROOT"), string.Join(" | ", result.Issues.Select(i => i.Message)));
                Assert.AreEqual(1, result.Issues.Count(i => i.Code == "OWNER_PREDICTED_WITHOUT_OWNER"), "The nested instance isn't reported again.");

                // Ghost authoring added to a plain child is still an error.
                var misplaced = new GameObject("CliMisplacedGhost");
                new GameObject("Child").AddComponent<GhostAuthoringComponent>().transform.SetParent(misplaced.transform);
                PrefabUtility.SaveAsPrefabAsset(misplaced, $"{folder}/CliMisplacedGhost.prefab");
                UnityEngine.Object.DestroyImmediate(misplaced);
                Assert.AreEqual($"{folder}/CliMisplacedGhost.prefab", NetcodeCliQueries.AuditGhosts(folder, 10).Issues.Single(i => i.Code == "GHOST_NOT_ON_ROOT").Prefab);
                AssetDatabase.DeleteAsset($"{folder}/CliGhostContainer.prefab");
                AssetDatabase.DeleteAsset($"{folder}/CliMisplacedGhost.prefab");

                Assert.AreEqual(2, result.PrefabsScanned, "The ghost and the container holding it.");
                var issue = result.Issues.Single(i => i.Code == "OWNER_PREDICTED_WITHOUT_OWNER");
                Assert.AreEqual($"{folder}/CliBadGhost.prefab", issue.Prefab);
                Assert.GreaterOrEqual(result.Errors, 1);
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.AuditGhosts("Assets/NoSuchFolder", 10));

                // netcode audit puts the config checks and the ghost checks in one list.
                var all = NetcodeCliQueries.Audit("all", folder, 50);
                Assert.AreEqual(1, all.PrefabsScanned);
                Assert.IsNotNull(all.ConfigPath);
                var ghostIssue = all.Issues.Single(i => i.Code == "OWNER_PREDICTED_WITHOUT_OWNER");
                Assert.AreEqual("ghosts", ghostIssue.Area);
                Assert.AreEqual($"{folder}/CliBadGhost.prefab", ghostIssue.Asset);
                Assert.AreEqual(NetcodeCliQueries.ValidateConfig().Errors + result.Errors, all.Errors);
                Assert.IsFalse(NetcodeCliQueries.Audit("config", folder, 50).Issues.Any(i => i.Area == "ghosts"));
                Assert.IsNull(NetcodeCliQueries.Audit("config", null, 50).PrefabsScanned);
                var limited = NetcodeCliQueries.Audit("ghosts", folder, 1);
                Assert.AreEqual(1, limited.Issues.Count);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void GetGhostConfig_ReadsGhostObjectComponents()
        {
            const string folder = "Assets/NetcodeCliGhostObjectTests";
            AssetDatabase.CreateFolder("Assets", "NetcodeCliGhostObjectTests");
            try
            {
                var go = new GameObject("CliGhostObject");
                go.AddComponent<GhostObject>();
                PrefabUtility.SaveAsPrefabAsset(go, $"{folder}/CliGhostObject.prefab");
                UnityEngine.Object.DestroyImmediate(go);

                var result = NetcodeCliQueries.GetGhostConfig($"{folder}/CliGhostObject.prefab", includeComponents: true);

                Assert.IsNull(result.ComponentsError, result.ComponentsError);
                Assert.IsNotNull(result.Components);
                Assert.IsNull(result.VariantsError, result.VariantsError);
                Assert.AreEqual(nameof(GhostObject), result.AuthoringType);
                Assert.IsTrue(result.Fields.ContainsKey("delay_spawning"), "Serialized auto-properties use the property's name: " + string.Join(", ", result.Fields.Keys));
                Assert.IsFalse(result.Fields.ContainsKey("prefab_id"), "Internal fields aren't settings.");
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void GetNetcodeWorlds_WithoutWorlds_NamesTheNextStep()
        {
            var e = Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.GetNetcodeWorlds(null));
            StringAssert.Contains("editor.playmode start", e.Message);

            m_TestWorld.Bootstrap(true);
            m_TestWorld.CreateWorlds(true, 1);
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.GetNetcodeWorlds("NoWorldIsCalledThis"));
        }

        [Test]
        public void GetConnectionState_ReportsNetworkIdsAndInGame()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var result = NetcodeCliQueries.GetConnectionState(m_TestWorld.ClientWorlds[0].Name);

            var connection = result.Worlds.Single().Connections.Single();
            Assert.AreEqual("Connected", connection.State);
            Assert.IsTrue(connection.InGame);
            Assert.IsNotNull(connection.NetworkId);
            Assert.IsNotNull(connection.EstimatedRttMs);
        }

        [Test]
        public void ListRuntimeGhostTypes_ReportsNamesModesAndInstanceCounts()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds(GhostMode.OwnerPredicted, ghostCount: 3);

            var result = NetcodeCliQueries.ListRuntimeGhostTypes(m_TestWorld.ServerWorld.Name);

            // The collection can also hold ghost types from whatever scene the editor has open, so find ours by name.
            var ghostType = result.Worlds.Single().GhostTypes.Single(g => g.Name == "CliTestGhost");
            Assert.AreEqual(nameof(GhostMode.OwnerPredicted), ghostType.DefaultMode);
            Assert.AreEqual(3, ghostType.InstanceCount);
            Assert.AreEqual(true, ghostType.Loaded);
        }

        [Test]
        public void ListGhostInstances_PredictedOnly_ListsClientPredictedGhostsAndRespectsLimit()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds(GhostMode.Predicted, ghostCount: 3);

            var result = NetcodeCliQueries.ListGhostInstances(null, null, null, limit: 2, predictedOnly: true);

            var world = result.Worlds.Single();
            Assert.AreEqual(m_TestWorld.ClientWorlds[0].Name, world.World, "Only client worlds predict.");
            Assert.AreEqual(3, world.Total);
            Assert.AreEqual(2, world.Ghosts.Count);
            Assert.IsTrue(result.Truncated);
            Assert.AreEqual("CliTestGhost", world.Ghosts[0].GhostType);
            Assert.IsNotNull(world.Ghosts[0].PredictionStartTick);
        }

        [Test]
        public void ListGhostInstances_PredictedOnly_InterpolatedGhosts_ReturnsNone()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds(GhostMode.Interpolated);

            var result = NetcodeCliQueries.ListGhostInstances(null, null, null, limit: 10, predictedOnly: true);
            Assert.AreEqual(0, result.Worlds.Single().Total);

            var all = NetcodeCliQueries.ListGhostInstances(null, "client", null, limit: 10);
            var ghost = all.Worlds.Single().Ghosts.First();
            Assert.AreEqual(false, ghost.Predicted);
            Assert.IsNull(ghost.PredictionStartTick);
            Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.ListGhostInstances(null, "server", null, 10, predictedOnly: true));
        }

        [Test]
        public void GetSnapshotStats_FirstCallStartsCollection_ThenReportsSizes()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var first = NetcodeCliQueries.GetSnapshotStats(null, limit: 10);
            Assert.IsTrue(first.MonitorStarted);
            Assert.IsNotNull(first.Hint);

            m_TestWorld.SpawnOnServer(0);
            m_TestWorld.TickMultiple(16);
            var second = NetcodeCliQueries.GetSnapshotStats(m_TestWorld.ServerWorld.Name, limit: 10);

            Assert.IsFalse(second.MonitorStarted);
            var server = second.Worlds.Single();
            Assert.Greater(server.TotalSizeInBits, 0u);
            Assert.AreEqual("CliTestGhost", server.GhostTypes.Single().Name);
            Assert.IsNotNull(second.Note, "The result should say collection stays on.");
        }

        [Test]
        public void GetSnapshotStatsAsync_OutsidePlayMode_ReturnsWithoutWaiting()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            // Test worlds tick manually, not with play mode, so there is nothing to wait for.
            var task = NetcodeCliQueries.GetSnapshotStatsAsync(null, 10, null, 5);
            Assert.IsTrue(task.IsCompleted);
            Assert.IsTrue(task.Result.MonitorStarted);
            Assert.IsNotNull(task.Result.Hint);
            Assert.ThrowsAsync<ArgumentException>(() => NetcodeCliQueries.GetSnapshotStatsAsync(null, 10, null, 0));
        }

        [Test]
        public void Simulator_PresetsAndLiveActions()
        {
            var presets = NetcodeCliQueries.ListSimulatorPresets();
            Assert.IsNotEmpty(presets.Presets);
            Assert.IsFalse(presets.Presets.Any(p => p.Name == SimulatorPreset.k_CustomProfileKey), "The custom entry isn't a preset.");
            Assert.AreEqual(presets.Presets.Count, presets.Presets.Select(p => p.Name).Distinct().Count());

            var status = NetcodeCliQueries.GetSimulatorStatus();
            CollectionAssert.IsEmpty(status.Clients);
            StringAssert.Contains("next play mode", status.AppliesWhen);

            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.StartLagSpike(1, null));
            Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.StartLagSpike(500, null));
            Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.SetTimeoutSimulation(true, null));
        }

        [Test]
        public void SimulatorStatus_IncludesThinClients()
        {
            AssumeSeparateWorlds();
            m_TestWorld.Bootstrap(true, typeof(Unity.Netcode.Editor.MultiplayerClientPlayModeConnectionSystem));
            m_TestWorld.CreateWorlds(true, 1);
            m_TestWorld.CreateAdditionalClientWorlds(1, useThinClients: true);
            var thinClient = m_TestWorld.ClientWorlds.Single(w => w.IsThinClient());

            var clients = NetcodeCliQueries.GetSimulatorStatus().Clients.Select(c => c.World).ToList();

            CollectionAssert.AreEquivalent(new[] { m_TestWorld.ClientWorlds[0].Name, thinClient.Name }, clients);
        }

        [Test]
        public void StopMetricsCollection_RemovesOnlyTheMonitorsTheCliCreated()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();
            // A monitor created by game code (or the Profiler) in the client world must survive.
            var clientEntityManager = m_TestWorld.ClientWorlds[0].EntityManager;
            clientEntityManager.CreateEntity(typeof(GhostMetricsMonitor));
            NetcodeCliQueries.GetSnapshotStats(null, limit: 10);

            var result = NetcodeCliQueries.StopMetricsCollection(null);

            CollectionAssert.AreEqual(new[] { m_TestWorld.ServerWorld.Name }, result.StoppedWorlds);
            CollectionAssert.AreEqual(new[] { m_TestWorld.ClientWorlds[0].Name }, result.KeptWorlds);
            using var serverQuery = m_TestWorld.ServerWorld.EntityManager.CreateEntityQuery(typeof(GhostMetricsMonitor));
            using var clientQuery = clientEntityManager.CreateEntityQuery(typeof(GhostMetricsMonitor));
            Assert.AreEqual(0, serverQuery.CalculateEntityCount());
            Assert.AreEqual(1, clientQuery.CalculateEntityCount());
        }

        [Test]
        public void GetSnapshotStats_SeveralMonitorsInAWorld_Throws()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();
            var serverEntityManager = m_TestWorld.ServerWorld.EntityManager;
            serverEntityManager.CreateEntity(typeof(GhostMetricsMonitor));
            serverEntityManager.CreateEntity(typeof(GhostMetricsMonitor));

            var e = Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.GetSnapshotStats(m_TestWorld.ServerWorld.Name, limit: 10));
            StringAssert.Contains("2 GhostMetricsMonitor", e.Message);
        }

        [Test]
        public void RollbackSampler_CollectsPredictedTicksPerFrame()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();

            var sampler = new NetcodeCliQueries.RollbackSampler(null, rollbackThreshold: 2);
            for (var i = 0; i < 10; i++)
            {
                m_TestWorld.Tick();
                sampler.Sample(dedupeByFrame: false);
            }
            var result = sampler.Build(topErrors: 5);

            var world = result.Worlds.Single();
            Assert.AreEqual(10, world.FramesSampled);
            Assert.GreaterOrEqual(world.MaxPredictedTicksPerFrame, 1);
            Assert.AreEqual(10, world.PredictedTicksHistogram.Values.Sum());
            Assert.IsNotEmpty(result.Notes);
        }

        [Test]
        public void RollbackSampler_WithoutClientWorld_Throws()
        {
            m_TestWorld.Bootstrap(true);
            m_TestWorld.CreateWorlds(true, 0);

            Assert.Throws<InvalidOperationException>(() => new NetcodeCliQueries.RollbackSampler(null, 2));
        }

        [Test]
        public void ConfigTickRate_AppliesToRunningServersAndCallsOutConnectedClients()
        {
            AssumeSeparateWorlds();
            CreateConnectedWorlds();
            var tickRate = new ClientServerTickRate { SimulationTickRate = 30 };
            tickRate.ResolveDefaults();
            var warnings = new List<string>();

            var applied = NetcodeCliQueries.ApplyTickRateToServers(tickRate, warnings);

            CollectionAssert.AreEqual(new[] { m_TestWorld.ServerWorld.Name }, applied);
            Assert.AreEqual(30, m_TestWorld.GetSingleton<ClientServerTickRate>(m_TestWorld.ServerWorld).SimulationTickRate);
            Assert.IsTrue(warnings.Any(w => w.Contains("handshake")), "Connected clients should be called out.");
            Assert.IsTrue(warnings.Any(w => w.Contains("MaxSendRate")), "Loaded ghost types keep their old send interval.");
        }

        [Test]
        public void ConfigSet_InvalidTickRate_Warns()
        {
            // Netcode refuses a handshake approval timeout under a second.
            var result = NetcodeCliQueries.SetConfig("client_server_tick_rate.handshake_approval_timeout_ms", "500", dryRun: true);

            Assert.IsTrue(result.Warnings.Any(w => w.StartsWith("client_server_tick_rate:")), string.Join(" | ", result.Warnings));
        }

        [Test]
        public void ConfigSet_OutOfRangeInteger_Throws()
        {
            // A byte and a uint field: SerializedProperty.longValue wraps them silently.
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetConfig("client_tick_rate.forced_input_latency_ticks", "300", dryRun: true));
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetConfig("client_tick_rate.max_predict_ahead_time_ms", "-1", dryRun: true));
            Assert.AreEqual(200L, NetcodeCliQueries.SetConfig("client_tick_rate.forced_input_latency_ticks", "200", dryRun: true).Value);
        }

        [Test]
        public void PlayModeSettings_SetAndReport()
        {
            var previousType = MultiplayerPlayModePreferences.RequestedPlayType;
            var previousThinClients = MultiplayerPlayModePreferences.RequestedNumThinClients;
            try
            {
                var typeResult = NetcodeCliQueries.SetPlayModeSettings(ClientServerBootstrap.PlayType.Client, null);
                Assert.AreEqual(previousType.ToString(), typeResult.PreviousPlayType);
                Assert.AreEqual(nameof(ClientServerBootstrap.PlayType.Client), NetcodeCliQueries.GetPlayModeSettings().PlayType);
                Assert.AreEqual(previousThinClients, MultiplayerPlayModePreferences.RequestedNumThinClients, "An omitted setting stays.");

                var bothResult = NetcodeCliQueries.SetPlayModeSettings(ClientServerBootstrap.PlayType.ClientAndServer, 3);
                Assert.AreEqual(3, bothResult.RequestedThinClients);
                Assert.AreEqual(nameof(ClientServerBootstrap.PlayType.ClientAndServer), bothResult.PlayType);
                Assert.AreEqual(previousThinClients, bothResult.PreviousRequestedThinClients);

                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetPlayModeSettings(ClientServerBootstrap.PlayType.Client, -1));
                Assert.AreEqual(ClientServerBootstrap.PlayType.ClientAndServer, MultiplayerPlayModePreferences.RequestedPlayType, "A rejected call changes nothing.");
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetPlayModeSettings(null, null));
            }
            finally
            {
                MultiplayerPlayModePreferences.RequestedPlayType = previousType;
                MultiplayerPlayModePreferences.RequestedNumThinClients = previousThinClients;
            }
        }

        [Test]
        public void FindVariantType_MatchesTheBakedVariantHash()
        {
            // Take the hash netcode itself assigns to the default transform variant, and look it up with a
            // display name that matches nothing, so only the hash can find it.
            m_TestWorld.Bootstrap(true);
            m_TestWorld.CreateWorlds(true, 0);
            var serializers = m_TestWorld.GetSingleton<GhostComponentSerializerCollectionData>(m_TestWorld.ServerWorld);
            var localTransform = ComponentType.ReadWrite<Unity.Transforms.LocalTransform>();
            var strategy = serializers.SerializationStrategies.AsArray()
                .Single(s => s.Component.TypeIndex == localTransform.TypeIndex && s.DisplayName.ToString() == "Transform - 3D");

            var type = NetcodeCliQueries.FindVariantType(typeof(Unity.Transforms.LocalTransform), strategy.Hash, "no such display name", out var name);

            Assert.AreEqual(typeof(TransformDefaultVariant), type);
            Assert.AreEqual("Transform - 3D", name);
        }

        [Test]
        public void Setters_RejectUndefinedEnumValues()
        {
            // Arguments bind numbers to enums unchecked; nothing may be written for an undefined value.
            var previousType = MultiplayerPlayModePreferences.RequestedPlayType;
            var e = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetPlayModeSettings((ClientServerBootstrap.PlayType)7, null));
            StringAssert.Contains(nameof(ClientServerBootstrap.PlayType.ClientAndServer), e.Message);
            Assert.AreEqual(previousType, MultiplayerPlayModePreferences.RequestedPlayType);
        }

        [Test]
        public void SampleRollbackMetrics_RejectsOutOfRangeArguments()
        {
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SampleRollbackMetricsAsync(null, frames: 10, rollbackThreshold: 2, topErrors: 5, timeoutSeconds: 0));
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SampleRollbackMetricsAsync(null, frames: 0, rollbackThreshold: 2, topErrors: 5, timeoutSeconds: 10));
        }

        [Test]
        public void SetNetworkSimulator_AppliesPresetsAndValuesAndRejectsBadInput()
        {
            var previous = (MultiplayerPlayModePreferences.SimulatorEnabled, MultiplayerPlayModePreferences.CurrentNetworkSimulatorPreset,
                MultiplayerPlayModePreferences.PacketDelayMs, MultiplayerPlayModePreferences.PacketJitterMs, MultiplayerPlayModePreferences.PacketDropPercentage);
            try
            {
                var preset = NetcodeCliQueries.GetSimulatorPresets().First(p => !p.IsCustom && p.PacketDelayMs > 0);
                var fromPreset = NetcodeCliQueries.SetNetworkSimulator(true, preset.Name.ToUpperInvariant(), -1, -1, -1);
                Assert.AreEqual(preset.Name, fromPreset.Current.Preset, "Preset names match case-insensitively.");
                Assert.AreEqual(preset.PacketDelayMs, fromPreset.Current.PacketDelayMs);
                Assert.IsTrue(fromPreset.Current.Enabled);
                StringAssert.Contains("next play mode", fromPreset.AppliesWhen);

                // Explicit values win over the preset and make it custom; unspecified values stay.
                var custom = NetcodeCliQueries.SetNetworkSimulator(true, null, 150, -1, 5);
                Assert.AreEqual(150, custom.Current.PacketDelayMs);
                Assert.AreEqual(fromPreset.Current.PacketJitterMs, custom.Current.PacketJitterMs);
                Assert.AreEqual(5, custom.Current.PacketDropPercent);
                Assert.AreEqual(SimulatorPreset.k_CustomProfileKey, custom.Current.Preset);
                Assert.AreEqual(150, NetcodeCliQueries.GetSimulatorStatus().Settings.PacketDelayMs);

                var e = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetNetworkSimulator(true, "No Such Preset", -1, -1, -1));
                StringAssert.Contains(preset.Name, e.Message, "An unknown preset lists the valid ones.");
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetNetworkSimulator(true, null, 5000, -1, -1));
                Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetNetworkSimulator(true, null, -1, -1, 101));
                Assert.AreEqual(150, MultiplayerPlayModePreferences.PacketDelayMs, "A rejected call changes nothing.");
            }
            finally
            {
                MultiplayerPlayModePreferences.SimulatorEnabled = previous.Item1;
                MultiplayerPlayModePreferences.CurrentNetworkSimulatorPreset = previous.Item2;
                MultiplayerPlayModePreferences.PacketDelayMs = previous.Item3;
                MultiplayerPlayModePreferences.PacketJitterMs = previous.Item4;
                MultiplayerPlayModePreferences.PacketDropPercentage = previous.Item5;
            }
        }

        [Test]
        public void Drawers_ListAndToggle()
        {
            var drawers = NetcodeCliQueries.ListDrawers().Drawers;
            var boundingBoxes = drawers.Single(d => d.Name == "Bounding Boxes");
            var previous = boundingBoxes.Enabled;
            try
            {
                var result = NetcodeCliQueries.SetDrawer("bounding_boxes", !previous);
                Assert.AreEqual("Bounding Boxes", result.Changed, "Names match ignoring case, spaces and underscores.");
                Assert.AreEqual(previous, result.Previous);
                Assert.AreEqual(!previous, result.Drawers.Single(d => d.Name == "Bounding Boxes").Enabled);

                var e = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetDrawer("No Such Drawer", true));
                StringAssert.Contains("Bounding Boxes", e.Message, "An unknown name lists the drawers.");
            }
            finally
            {
                NetcodeCliQueries.SetDrawer("Bounding Boxes", previous);
            }
        }

        [Test]
        public void ToWire_UsesCamelCaseEnumNamesAndKeepsNulls()
        {
            var wire = (Dictionary<string, object>)NetcodeCliOutput.ToWire(new GhostConfigSetResult
            {
                PrefabPath = "Assets/A.prefab",
                Previous = null,
                Applied = true,
                Warnings = new List<string> { "w" },
            });

            Assert.AreEqual("Assets/A.prefab", wire["prefabPath"]);
            Assert.IsTrue(wire.ContainsKey("previous"), "Nulls stay explicit, as in the pipeline's results.");
            Assert.IsNull(wire["previous"]);
            Assert.AreEqual(true, wire["applied"]);
            CollectionAssert.AreEqual(new object[] { "w" }, (List<object>)wire["warnings"]);
            Assert.AreEqual("Predicted", NetcodeCliOutput.ToWire(GhostMode.Predicted));
            Assert.AreEqual("predictedTicksHistogram", NetcodeCliOutput.ToCamelCase("PredictedTicksHistogram"));
        }
    }

    /// <summary>Ghost authoring commands work on prefab assets, so these tests create and delete one.</summary>
    [Ignore("Loads project ghost prefabs, which then auto register in every later NetCodeTestWorld. Re-enable once the test world isolates itself from them.")]
    internal class NetcodeCliGhostAuthoringTests
    {
        const string k_Folder = "Assets/NetcodeCliTestTemp";
        string m_PrefabPath;

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(k_Folder))
                AssetDatabase.CreateFolder("Assets", "NetcodeCliTestTemp");
            var go = new GameObject("NetcodeCliTestGhost");
            var authoring = go.AddComponent<GhostAuthoringComponent>();
            go.AddComponent<AddLocalTransformToGhostBaker>();
            authoring.DefaultGhostMode = GhostMode.Interpolated;
            authoring.SupportedGhostModes = GhostModeMask.All;
            authoring.Importance = 7;
            m_PrefabPath = $"{k_Folder}/NetcodeCliTestGhost.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, m_PrefabPath);
            UnityEngine.Object.DestroyImmediate(go);
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(k_Folder);
        }

        [Test]
        public void ListGhostPrefabs_FindsGhostPrefabsInFolder()
        {
            var result = NetcodeCliQueries.ListGhostPrefabs(k_Folder, null, 10);

            var ghost = result.Prefabs.Single();
            Assert.AreEqual("assets", result.Source);
            Assert.AreEqual(m_PrefabPath, ghost.PrefabPath);
            Assert.AreEqual(AssetDatabase.AssetPathToGUID(m_PrefabPath), ghost.GhostType);
            Assert.AreEqual(7, ghost.Importance);
        }

        [Test]
        public void ResolveGhostPrefab_AcceptsPathGuidAndName()
        {
            Assert.IsNotNull(NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _));
            Assert.IsNotNull(NetcodeCliQueries.ResolveGhostPrefab(AssetDatabase.AssetPathToGUID(m_PrefabPath), out _));
            Assert.IsNotNull(NetcodeCliQueries.ResolveGhostPrefab("NetcodeCliTestGhost", out var path));
            Assert.AreEqual(m_PrefabPath, path);
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.ResolveGhostPrefab("NoSuchGhostPrefab", out _));
        }

        [Test]
        public void GetGhostConfig_ReportsSettingsAndBakedComponents()
        {
            // HasOwner adds GhostOwner, whose NetworkId is a replicated GhostField.
            var settings = NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _);
            settings.HasOwner = true;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings.gameObject);

            var result = NetcodeCliQueries.GetGhostConfig(m_PrefabPath, includeComponents: true);

            Assert.AreEqual(nameof(GhostAuthoringComponent), result.AuthoringType);
            Assert.AreEqual(nameof(GhostMode.Interpolated), result.Fields["default_ghost_mode"]);
            Assert.AreEqual(7L, result.Fields["importance"]);
            CollectionAssert.Contains(result.EnumValues["default_ghost_mode"], nameof(GhostMode.OwnerPredicted));
            Assert.IsNull(result.ComponentsError, result.ComponentsError);
            Assert.IsNull(result.VariantsError, result.VariantsError);
            var transform = result.Variants.Single(v => v.Component == typeof(Unity.Transforms.LocalTransform).FullName);
            Assert.AreEqual("NetcodeCliTestGhost", transform.GameObject);
            Assert.Greater(transform.Available.Count, 1);
            Assert.AreEqual(transform.Default, transform.Current);
            Assert.IsFalse(transform.Overridden);
            var summary = string.Join("; ", result.Components.Select(c => $"{c.Component} variant={c.Variant} fields={c.Fields.Count}"));
            var owner = result.Components.SingleOrDefault(c => c.Component == typeof(GhostOwner).FullName);
            Assert.IsNotNull(owner, $"GhostOwner should be replicated. Got: {summary}");
            Assert.IsTrue(owner.Fields.Any(f => f.Field == nameof(GhostOwner.NetworkId)), summary);
            Assert.IsFalse(result.Components.Any(c => c.Component == typeof(GhostPrefabMetaData).FullName), "Non-serialized components should be left out.");
        }

        [Test]
        public void SetGhostConfig_DryRunThenApply()
        {
            var dryRun = NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "default_ghost_mode", "Predicted", dryRun: true);
            Assert.IsFalse(dryRun.Applied);
            Assert.AreEqual(nameof(GhostMode.Predicted), dryRun.Value);
            Assert.AreEqual(GhostMode.Interpolated, NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _).DefaultGhostMode);

            var applied = NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "DEFAULT_GHOST_MODE", "predicted", dryRun: false);
            Assert.IsTrue(applied.Applied);
            Assert.AreEqual(nameof(GhostMode.Interpolated), applied.Previous);
            Assert.AreEqual(GhostMode.Predicted, NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _).DefaultGhostMode);

            NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "importance", "50", dryRun: false);
            NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "optimization_mode", "Static", dryRun: false);
            var settings = NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _);
            Assert.AreEqual(50, settings.Importance);
            Assert.AreEqual(GhostOptimizationMode.Static, settings.OptimizationMode);

            var unchanged = NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "importance", "50", dryRun: false);
            Assert.IsFalse(unchanged.Applied);
        }

        [Test]
        public void SetGhostConfig_RejectsWhatBakingRejects()
        {
            var e = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "default_ghost_mode", "OwnerPredicted", dryRun: false));
            StringAssert.Contains("has_owner", e.Message);

            NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "supported_ghost_modes", "Interpolated", dryRun: false);
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "default_ghost_mode", "Predicted", dryRun: false));
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "importance", "0", dryRun: false));
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "max_send_rate", "300", dryRun: false), "max_send_rate is a byte.");
            var unknown = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostConfig(m_PrefabPath, "send_rate", "10", dryRun: false));
            StringAssert.Contains("max_send_rate", unknown.Message, "An unknown name suggests similar fields.");

            var settings = NetcodeCliQueries.ResolveGhostPrefab(m_PrefabPath, out _);
            Assert.AreEqual(GhostMode.Interpolated, settings.DefaultGhostMode);
            Assert.AreEqual(7, settings.Importance);
            Assert.AreEqual(0, settings.MaxSendRate);
        }

        [Test]
        public void SetGhostVariant_SavesAnInspectionOverrideAndDefaultRemovesIt()
        {
            var transform = NetcodeCliQueries.GetGhostConfig(m_PrefabPath, true).Variants.Single(v => v.Component == typeof(Unity.Transforms.LocalTransform).FullName);
            var other = transform.Available.First(v => v != transform.Default);

            var dryRun = NetcodeCliQueries.SetGhostVariant(m_PrefabPath, "LocalTransform", other, null, dryRun: true);
            Assert.IsFalse(dryRun.Applied);
            Assert.IsNotEmpty(dryRun.Notes, "The dry run says it adds an inspection component.");
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(m_PrefabPath).GetComponent<GhostAuthoringInspectionComponent>());

            var applied = NetcodeCliQueries.SetGhostVariant(m_PrefabPath, "LocalTransform", other.ToUpperInvariant(), null, dryRun: false);
            Assert.IsTrue(applied.Applied);
            Assert.IsTrue(applied.AddedInspectionComponent);
            Assert.AreEqual(other, applied.Variant);
            var inspection = AssetDatabase.LoadAssetAtPath<GameObject>(m_PrefabPath).GetComponent<GhostAuthoringInspectionComponent>();
            Assert.IsNotNull(inspection);
            Assert.AreEqual(1, inspection.OverrideCount);
            var changed = NetcodeCliQueries.GetGhostConfig(m_PrefabPath, true).Variants.Single(v => v.Component == typeof(Unity.Transforms.LocalTransform).FullName);
            Assert.AreEqual(other, changed.Current);
            Assert.IsTrue(changed.Overridden);

            var reset = NetcodeCliQueries.SetGhostVariant(m_PrefabPath, "LocalTransform", "default", null, dryRun: false);
            Assert.IsTrue(reset.Applied);
            Assert.AreEqual(transform.Default, reset.Variant);
            Assert.AreEqual(0, inspection.OverrideCount);

            var e = Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostVariant(m_PrefabPath, "LocalTransform", "No Such Variant", null, false));
            StringAssert.Contains(transform.Default, e.Message, "An unknown variant lists the variants.");
            Assert.Throws<ArgumentException>(() => NetcodeCliQueries.SetGhostVariant(m_PrefabPath, "LocalTransform", other, "NoSuchChild", false));
        }
    }

    [Ignore("Loads project ghost prefabs, which then auto register in every later NetCodeTestWorld. Re-enable once the test world isolates itself from them.")]
    internal class NetcodeCliTracingTests
    {
        // Tracing records what systems in the prediction loop do to the traced components.
        [DisableAutoCreation]
        [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
        internal partial struct CliTracedPredictionSystem : ISystem
        {
            public void OnUpdate(ref SystemState state) { }
        }

        List<(Type Type, bool Required)> m_PreviousSelection;

        [SetUp]
        public void SetUp()
        {
            m_PreviousSelection = TracingTargetStore.Targets
                .Where(t => t.Selected)
                .Select(t => (t.Id.Type, t.Required))
                .ToList();
        }

        [TearDown]
        public void TearDown()
        {
            // The selection persists in user settings; put back what the developer had.
            TracingTargetStore.SetSelected(TracingTargetStore.Targets.Where(t => t.Selected).Select(t => t.Id.Type).ToList(), false);
            foreach (var (type, required) in m_PreviousSelection)
            {
                if (TracingTargetId.Of(type).IsSystem)
                    TracingTargetStore.SetSelected(type, true);
                else
                    TracingTargetStore.SetRequired(type, required);
            }
            TracingDataAccess.Config.Data.EnableTracing = false;
        }

        [Test]
        public void SetTracingTargets_ResolvesShortAndFullNames()
        {
            var result = NetcodeCliQueries.SetTracingTargets(
                new[] { nameof(GhostUpdateSystem) },
                new[] { typeof(GhostOwner).FullName },
                new[] { nameof(PredictedGhost) },
                replace: true);

            CollectionAssert.AreEqual(new[] { typeof(GhostUpdateSystem).FullName }, result.Systems);
            CollectionAssert.AreEqual(new[] { typeof(GhostOwner).FullName }, result.OptionalComponents);
            CollectionAssert.AreEqual(new[] { typeof(PredictedGhost).FullName }, result.RequiredComponents);
            Assert.IsTrue(result.HasValidSelection);
        }

        [Test]
        public void SetTracingTargets_UnknownName_FailsWithoutChangingSelection()
        {
            NetcodeCliQueries.SetTracingTargets(new[] { nameof(GhostUpdateSystem) }, new[] { nameof(GhostOwner) }, null, replace: true);

            var e = Assert.Throws<ArgumentException>(() =>
                NetcodeCliQueries.SetTracingTargets(new[] { "NoSuchSystemType" }, null, null, replace: true));

            StringAssert.Contains("NoSuchSystemType", e.Message);
            CollectionAssert.AreEqual(new[] { typeof(GhostUpdateSystem).FullName }, NetcodeCliQueries.GetTracingTargets().Systems);
        }

        [Test]
        public void SetTracingTargets_WithNoArguments_ReadsTheSelection()
        {
            NetcodeCliQueries.SetTracingTargets(new[] { nameof(GhostUpdateSystem) }, new[] { nameof(GhostOwner) }, null, replace: true);

            var result = NetcodeCliQueries.SetTracingTargets(null, null, null, replace: false);

            CollectionAssert.AreEqual(new[] { typeof(GhostUpdateSystem).FullName }, result.Systems);
            CollectionAssert.AreEqual(new[] { typeof(GhostOwner).FullName }, result.OptionalComponents);
        }

        [UnityTest]
        public IEnumerator StartAndStop_InPlayMode_RecordTraces()
        {
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                Assert.Ignore("Prediction tracing doesn't support single world host.");

            var options = NetcodeCliQueriesTests.KeepDomainInPlayMode();
            NetCodeTestWorld testWorld = null;
            try
            {
                yield return new EnterPlayMode();
                NetcodeCliQueriesTests.DisposeBootstrapWorlds();
                TracingDataAccess.ResetStaticState();
                NetcodeCliQueries.SetTracingTargets(new[] { nameof(CliTracedPredictionSystem) }, null, new[] { nameof(Unity.Transforms.LocalTransform) }, replace: true);
                testWorld = new NetCodeTestWorld();
                testWorld.Bootstrap(true, typeof(CliTracedPredictionSystem));
                var prefab = new GameObject("CliTracedGhost");
                prefab.AddComponent<GhostAuthoringComponent>().DefaultGhostMode = GhostMode.Predicted;
                testWorld.CreateGhostCollection(prefab);
                testWorld.CreateWorlds(true, 1);
                testWorld.Connect();
                testWorld.GoInGame();
                testWorld.SpawnOnServer(0);
                testWorld.TickUntilClientsHaveAllGhosts();

                var start = NetcodeCliQueries.StartPredictionTracingAsync();
                yield return NetcodeCliQueriesTests.TickUntilDone(testWorld, start);
                Assert.IsTrue(start.Result.Enabled);
                Assert.IsTrue(start.Result.IsPlaying);
                Assert.IsTrue(NetcodeCliQueries.GetTracingState().Enabled);
                testWorld.TickMultiple(8);

                var stopped = NetcodeCliQueries.StopPredictionTracing();
                Assert.IsFalse(stopped.Enabled);
                var traces = NetcodeCliQueries.GetPredictionTracesAsync(10);
                yield return NetcodeCliQueriesTests.TickUntilDone(testWorld, traces);
                Assert.Greater(traces.Result.ClientFrameCount, 0, "start recorded the traced system.");

                testWorld.Dispose();
                testWorld = null;
                TracingDataAccess.DisposeAllWorldData();
                yield return new ExitPlayMode();
            }
            finally
            {
                testWorld?.Dispose();
                TracingDataAccess.DisposeAllWorldData();
                NetcodeCliQueriesTests.RestorePlayModeOptions(options);
            }
        }

        [Test]
        public void StartPredictionTracing_OutsidePlayMode_NamesTheNextStep()
        {
            var e = Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.StartPredictionTracingAsync());
            StringAssert.Contains("editor.playmode start", e.Message);
        }

        [Test]
        public async Task GetPredictionTraces_SummarisesRecordedTraces()
        {
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                Assert.Ignore("Prediction tracing doesn't support single world host.");

            var testWorld = new NetCodeTestWorld();
            try
            {
                TracingDataAccess.ResetStaticState();
                TracingDataAccess.Config.Data.AddRequiredTypeToTrace(ComponentType.ReadOnly<Unity.Transforms.LocalTransform>());
                TracingDataAccess.Config.Data.AddSystemTypeToTrace(TypeManager.GetSystemTypeIndex(typeof(CliTracedPredictionSystem)));
                testWorld.Bootstrap(true, typeof(CliTracedPredictionSystem));
                var prefab = new GameObject("CliTracedGhost");
                prefab.AddComponent<GhostAuthoringComponent>().DefaultGhostMode = GhostMode.Predicted;
                testWorld.CreateGhostCollection(prefab);
                testWorld.CreateWorlds(true, 1);
                testWorld.Connect();
                testWorld.GoInGame();
                testWorld.SpawnOnServer(0);
                testWorld.TickUntilClientsHaveAllGhosts();

                TracingDataAccess.Config.Data.EnableTracing = true;
                testWorld.TickMultiple(8);
                Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.GetPredictionTracesAsync(10).GetAwaiter().GetResult(),
                    "Reading while recording should be refused.");
                TracingDataAccess.Config.Data.EnableTracing = false;

                var result = await NetcodeCliQueries.GetPredictionTracesAsync(10);

                Assert.Greater(result.ClientFrameCount, 0);
                Assert.Greater(result.ServerTickCount, 0);
                Assert.LessOrEqual(result.Diffs.Count, 10);
            }
            finally
            {
                testWorld.Dispose();
                TracingDataAccess.DisposeAllWorldData();
            }
        }

        [Test]
        public async Task ClearPreviousRecording_DropsTracesAndUnblocksRecording()
        {
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                Assert.Ignore("Prediction tracing doesn't support single world host.");

            var testWorld = new NetCodeTestWorld();
            try
            {
                TracingDataAccess.ResetStaticState();
                TracingDataAccess.Config.Data.AddRequiredTypeToTrace(ComponentType.ReadOnly<Unity.Transforms.LocalTransform>());
                TracingDataAccess.Config.Data.AddSystemTypeToTrace(TypeManager.GetSystemTypeIndex(typeof(CliTracedPredictionSystem)));
                testWorld.Bootstrap(true, typeof(CliTracedPredictionSystem));
                var prefab = new GameObject("CliTracedGhost");
                prefab.AddComponent<GhostAuthoringComponent>().DefaultGhostMode = GhostMode.Predicted;
                testWorld.CreateGhostCollection(prefab);
                testWorld.CreateWorlds(true, 1);
                testWorld.Connect();
                testWorld.GoInGame();
                testWorld.SpawnOnServer(0);
                testWorld.TickUntilClientsHaveAllGhosts();
                TracingDataAccess.Config.Data.EnableTracing = true;
                testWorld.TickMultiple(8);
                TracingDataAccess.Config.Data.EnableTracing = false;
                // Reading the traces without releasing them, as with the window open, blocks the next recording.
                Assert.IsNotNull(await TracingDataAccess.GetProcessedWorldsData());
                Assert.IsTrue(TracingDataAccess.Config.Data.m_IsReadingRawTraces);

                await NetcodeCliQueries.ClearPreviousRecordingAsync();

                Assert.IsFalse(TracingDataAccess.Config.Data.m_IsReadingRawTraces, "A new recording can start.");
                Assert.Throws<InvalidOperationException>(() => NetcodeCliQueries.GetPredictionTracesAsync(10).GetAwaiter().GetResult(),
                    "The previous recording's traces are gone.");
            }
            finally
            {
                testWorld.Dispose();
                TracingDataAccess.DisposeAllWorldData();
            }
        }
    }
}
