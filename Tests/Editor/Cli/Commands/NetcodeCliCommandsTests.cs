using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Unity.Netcode.Editor.Cli;
using Unity.Pipeline.Commands;
using UnityEngine;
using UnityEngine.TestTools;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Covers the netcode [CliGroupCommand] wrappers as the pipeline sees them: what is registered (the wire API) and
    /// what an invocation returns. The logic behind them is covered by NetcodeCliQueriesTests. Like the commands,
    /// this assembly only compiles when com.unity.pipeline is installed.
    /// </summary>
    [Ignore("Loads project ghost prefabs, which then auto register in every later NetCodeTestWorld. Re-enable once the test world isolates itself from them.")]
    internal class NetcodeCliCommandsTests
    {
        const string k_Package = "Unity.NetCode.Editor.CLI";
        const string k_Tag = "networking/netcode";

        // Parameters are wire API: clients bind positionals to required parameters in order, so renaming,
        // reordering or newly requiring one breaks them. A trailing '*' marks a required parameter.
        // Changing this table means changing the API; add new parameters at the end, as optional.
        static readonly Dictionary<string, string[]> k_WireApi = new()
        {
            ["netcode list_worlds"] = new[] { "world_type" },
            ["netcode get_connection_state"] = new[] { "world", "world_type" },
            ["netcode list_ghosts"] = new[] { "source", "world", "folder", "name_contains", "limit", "world_type" },
            ["netcode get_ghost_config"] = new[] { "ghost*", "include_components" },
            ["netcode set_ghost_config"] = new[] { "ghost*", "field*", "value*", "dry_run" },
            ["netcode set_ghost_variant"] = new[] { "ghost*", "component*", "variant*", "game_object", "dry_run" },
            ["netcode audit"] = new[] { "scope", "folder", "limit" },
            ["netcode.ghost list"] = new[] { "world", "world_type", "type_contains", "limit", "predicted_only" },
            ["netcode.ghost get"] = new[] { "ghost_id*", "world", "world_type", "components" },
            ["netcode.ghost diff"] = new[] { "ghost_id*", "components", "tolerance", "limit" },
            ["netcode.playmode get_settings"] = new string[0],
            ["netcode.playmode set"] = new[] { "type", "thin_client_count" },
            ["netcode.config get"] = new string[0],
            ["netcode.config set"] = new[] { "field*", "value*", "dry_run" },
            ["netcode.debug set_log_level"] = new[] { "level*", "dump_packets" },
            ["netcode.debug clear_log_level"] = new string[0],
            ["netcode.debug list_drawers"] = new string[0],
            ["netcode.debug set_drawer"] = new[] { "name*", "enable" },
            ["netcode.profiler get_snapshot_stats"] = new[] { "world", "limit", "world_type", "timeout" },
            ["netcode.profiler get_rollback_metrics"] = new[] { "world", "frames", "rollback_threshold", "top_errors", "timeout", "world_type" },
            ["netcode.profiler stop"] = new[] { "world", "world_type" },
            ["netcode.session disconnect"] = new[] { "world" },
            ["netcode.session reconnect"] = new[] { "world", "require_in_game", "timeout" },
            ["netcode.session kick"] = new[] { "network_id*", "world" },
            ["netcode.session wait_ready"] = new[] { "min_clients", "require_in_game", "world", "world_type", "timeout" },
            ["netcode.simulator get"] = new string[0],
            ["netcode.simulator set"] = new[] { "enable", "preset", "delay_ms", "jitter_ms", "drop_percent" },
            ["netcode.simulator list_presets"] = new string[0],
            ["netcode.simulator lag_spike"] = new[] { "duration_ms", "world" },
            ["netcode.simulator timeout"] = new[] { "enable", "world" },
            ["netcode.tracing set_targets"] = new[] { "systems", "components", "required_components", "replace" },
            ["netcode.tracing start"] = new string[0],
            ["netcode.tracing stop"] = new string[0],
            ["netcode.tracing get_traces"] = new[] { "limit" },
        };

        static readonly string[] k_Groups = { "netcode", "netcode.config", "netcode.debug", "netcode.ghost", "netcode.playmode", "netcode.profiler", "netcode.session", "netcode.simulator", "netcode.tracing" };

        [OneTimeSetUp]
        public void WarmCommandRegistry()
        {
            // Discovery logs an error for each invalid command in other packages (e.g. one written for an older
            // pipeline), which would fail whichever test discovers first. Discover once, ignoring those; the
            // registry caches the result, and the tests check only netcode's commands.
            LogAssert.ignoreFailingMessages = true;
            try
            {
                CommandRegistry.DiscoverCommands();
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }

        static List<CommandInfo> NetcodeCommands() =>
            CommandRegistry.DiscoverCommands().Where(c => c.Package == k_Package).ToList();

        static CommandInfo Command(string name)
        {
            var command = NetcodeCommands().SingleOrDefault(c => c.FullName == name);
            Assert.IsNotNull(command, $"{name} is not registered.");
            return command;
        }

        /// <summary>
        /// Invokes a command's method the way the server does after binding: named arguments by CLI name, every
        /// other parameter at its C# default. Unwraps the reflection exception so tests see the command's own.
        /// </summary>
        static object Invoke(string name, params (string Name, object Value)[] arguments)
        {
            var result = InvokeMethod(name, arguments);
            Assert.IsNotInstanceOf<System.Threading.Tasks.Task>(result, "Use InvokeAsync for async commands.");
            return result;
        }

        static async System.Threading.Tasks.Task<object> InvokeAsync(string name, params (string Name, object Value)[] arguments)
        {
            var result = InvokeMethod(name, arguments);
            Assert.IsInstanceOf<System.Threading.Tasks.Task<object>>(result, "Use Invoke for commands that aren't async.");
            return await (System.Threading.Tasks.Task<object>)result;
        }

        static object InvokeMethod(string name, (string Name, object Value)[] arguments)
        {
            var command = Command(name);
            var methodParameters = command.Method.GetParameters();
            var values = new object[methodParameters.Length];
            for (var i = 0; i < methodParameters.Length; i++)
            {
                var cliName = command.Parameters[i].Name;
                var supplied = arguments.Where(a => a.Name == cliName).ToList();
                values[i] = supplied.Count > 0 ? supplied[0].Value : methodParameters[i].DefaultValue;
            }

            object result;
            try
            {
                result = command.Method.Invoke(command.Target, values);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw e.InnerException;
            }
            return result;
        }

        static Dictionary<string, object> InvokeObject(string name, params (string Name, object Value)[] arguments)
        {
            var result = Invoke(name, arguments);
            Assert.IsInstanceOf<Dictionary<string, object>>(result, $"{name} should return a camelCase object.");
            return (Dictionary<string, object>)result;
        }

        [Test]
        public void Registration_MatchesTheWireApi()
        {
            var commands = NetcodeCommands();

            CollectionAssert.AreEquivalent(k_WireApi.Keys, commands.Select(c => c.FullName), "Registered netcode commands (group name)");
            foreach (var command in commands)
            {
                var actual = command.Parameters.Select(p => p.Required ? p.Name + "*" : p.Name).ToArray();
                CollectionAssert.AreEqual(k_WireApi[command.FullName], actual, $"{command.FullName} parameters (name, order, required)");
            }
        }

        // The internal netcode.test commands, declared in netcode's test assemblies.
        const string k_TestCommandsPackage = "Unity.NetCode.Editor.CLI.TestCommands";
        static readonly Dictionary<string, string[]> k_TestCommandsWireApi = new()
        {
            ["netcode.test set_single_world_host"] = new[] { "enable*" },
        };

        [Test]
        public void TestCommands_MatchTheirWireApi()
        {
            var commands = CommandRegistry.DiscoverCommands().Where(c => c.Package == k_TestCommandsPackage).ToList();

            CollectionAssert.AreEquivalent(k_TestCommandsWireApi.Keys, commands.Select(c => c.FullName));
            foreach (var command in commands)
            {
                var actual = command.Parameters.Select(p => p.Required ? p.Name + "*" : p.Name).ToArray();
                CollectionAssert.AreEqual(k_TestCommandsWireApi[command.FullName], actual, command.FullName);
                CollectionAssert.Contains(command.Tags, k_Tag, command.FullName);
            }
        }

        [Test]
        public void SetSingleWorldHost_SetsTheTestWorldMode()
        {
            var command = CommandRegistry.DiscoverCommands().Single(c => c.FullName == "netcode.test set_single_world_host");
            var previous = NetCodeTestWorld.OverrideUseSingleWorldHost;
            try
            {
                command.Method.Invoke(null, new object[] { !previous });
                Assert.AreEqual(!previous, NetCodeTestWorld.OverrideUseSingleWorldHost);
            }
            finally
            {
                NetCodeTestWorld.SetUseSingleWorldHost(previous);
            }
        }

        [Test]
        public void Registration_EveryCommandIsTaggedAndRunsOnTheMainThread()
        {
            foreach (var command in NetcodeCommands())
            {
                CollectionAssert.Contains(command.Tags, k_Tag, command.FullName);
                CollectionAssert.Contains(k_Groups, command.Group, command.FullName);
                Assert.IsTrue(command.MainThreadRequired, $"{command.FullName} reads ECS worlds and editor state, so it must run on the main thread.");
                Assert.IsNotEmpty(command.Description, command.FullName);
            }
        }

        [Test]
        public void Registration_EnumParametersKeepTheirTypes()
        {
            // Enum types let the pipeline's schema list the accepted values.
            Assert.AreEqual(typeof(ClientServerBootstrap.PlayType?), Command("netcode.playmode set").Parameters.Single(p => p.Name == "type").ParameterType);
            Assert.AreEqual(typeof(string[]), Command("netcode.tracing set_targets").Parameters.Single(p => p.Name == "systems").ParameterType);
            Assert.AreEqual(typeof(NetDebug.LogLevelType), Command("netcode.debug set_log_level").Parameters.Single(p => p.Name == "level").ParameterType);
        }

        [Test]
        public void ConfigGet_ReturnsSnakeCaseFieldPaths()
        {
            var result = InvokeObject("netcode.config get");

            var fields = (Dictionary<string, object>)result["fields"];
            Assert.IsTrue(fields.ContainsKey("client_server_tick_rate.simulation_tick_rate"), "Nested fields keep the paths netcode.config set takes.");
            Assert.IsTrue(fields.ContainsKey("host_world_mode_selection"));
            StringAssert.EndsWith(".asset", (string)result["path"]);
        }

        [Test]
        public void Registration_WaitingCommandsTakeADoubleTimeout()
        {
            // The pipeline only ties the request's timeout to a double timeout parameter; an int would let the
            // request time out before the command stops waiting.
            foreach (var name in new[] { "netcode.profiler get_snapshot_stats", "netcode.profiler get_rollback_metrics", "netcode.session reconnect", "netcode.session wait_ready" })
                Assert.AreEqual(typeof(double), Command(name).Parameters.Single(p => p.Name == "timeout").ParameterType, name);
            Assert.AreEqual(28f, NetcodeCliCommands.WaitSeconds(30), 0.001);
            Assert.AreEqual(600f, NetcodeCliCommands.WaitSeconds(double.PositiveInfinity));
            Assert.LessOrEqual(NetcodeCliCommands.WaitSeconds(0), 0f, "An invalid timeout stays invalid, for the query to reject.");
            Assert.LessOrEqual(NetcodeCliCommands.WaitSeconds(-5), 0f);
        }

        [Test]
        public void Simulator_ListsPresetsAndRefusesLiveActionsOutsidePlayMode()
        {
            var presets = (List<object>)InvokeObject("netcode.simulator list_presets")["presets"];
            Assert.IsNotEmpty(presets);
            var settings = (Dictionary<string, object>)InvokeObject("netcode.simulator get")["settings"];
            Assert.IsTrue(settings.ContainsKey("packetDelayMs"));

            var e = Assert.Throws<InvalidOperationException>(() => Invoke("netcode.simulator lag_spike"));
            StringAssert.Contains("editor.playmode start", e.Message);
            Assert.Throws<ArgumentException>(() => Invoke("netcode.simulator lag_spike", ("duration_ms", 5)));
        }

        [Test]
        public void ListWorlds_WithoutWorlds_ReturnsAnEmptyList()
        {
            var result = InvokeObject("netcode list_worlds");

            Assert.AreEqual(false, result["isPlaying"]);
            CollectionAssert.IsEmpty((List<object>)result["worlds"]);
        }

        [Test]
        public void ListGhosts_AutoWithoutWorlds_ReadsAssets()
        {
            var result = InvokeObject("netcode list_ghosts", ("limit", 1));

            Assert.AreEqual("assets", result["source"]);
            Assert.IsTrue(result.ContainsKey("prefabs"));
            Assert.Throws<ArgumentException>(() => Invoke("netcode list_ghosts", ("source", "everything")));
        }

        [Test]
        public void GetPlayModeSettings_ReturnsTheRequestedSetup()
        {
            var result = InvokeObject("netcode.playmode get_settings");

            Assert.AreEqual(MultiplayerPlayModePreferences.RequestedPlayType.ToString(), result["playType"]);
            Assert.AreEqual(MultiplayerPlayModePreferences.RequestedNumThinClients, result["requestedThinClients"]);
            Assert.IsInstanceOf<string>(result["appliesWhen"]);
        }

        [Test]
        public void PlayModeSet_WithoutSettings_AsksForOne()
        {
            var e = Assert.Throws<ArgumentException>(() => Invoke("netcode.playmode set"));
            StringAssert.Contains("thin_client_count", e.Message);
        }

        [Test]
        public void Audit_ConfigScope_ReportsTheConfig()
        {
            var result = InvokeObject("netcode audit", ("scope", "config"));

            StringAssert.EndsWith(".asset", (string)result["configPath"]);
            Assert.IsNull(result["prefabsScanned"], "Ghost prefabs aren't checked in the config scope.");
            Assert.Throws<ArgumentException>(() => Invoke("netcode audit", ("scope", "everything")));
        }

        [Test]
        public void Errors_NameTheNextStep()
        {
            var noWorlds = Assert.Throws<InvalidOperationException>(() => Invoke("netcode get_connection_state"));
            StringAssert.Contains("editor.playmode start", noWorlds.Message);

            var notPlaying = Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync("netcode.tracing start"));
            StringAssert.Contains("editor.playmode start", notPlaying.Message);

            var unknownGhost = Assert.Throws<ArgumentException>(() => Invoke("netcode get_ghost_config", ("ghost", "NoSuchGhostPrefab")));
            StringAssert.Contains("netcode list_ghosts", unknownGhost.Message);
        }

        [Test]
        public void RuntimeCommands_WithConnectedWorlds_ReturnCamelCaseResults()
        {
            if (NetCodeTestWorld.OverrideUseSingleWorldHost)
                Assert.Ignore("Needs separate client and server worlds.");

            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            var prefab = new GameObject("CliCommandGhost");
            prefab.AddComponent<GhostAuthoringComponent>().DefaultGhostMode = GhostMode.Predicted;
            Assert.IsTrue(testWorld.CreateGhostCollection(prefab));
            testWorld.CreateWorlds(true, 1);
            testWorld.Connect();
            testWorld.GoInGame();
            testWorld.SpawnOnServer(0);
            testWorld.TickUntilClientsHaveAllGhosts();

            var worlds = (List<object>)InvokeObject("netcode list_worlds")["worlds"];
            var worldTypes = worlds.Cast<Dictionary<string, object>>().Select(w => (string)w["worldType"]).ToList();
            CollectionAssert.AreEquivalent(new[] { "server", "client" }, worldTypes);

            var ghosts = InvokeObject("netcode list_ghosts");
            Assert.AreEqual("runtime", ghosts["source"], "auto should read the live worlds when they exist.");

            var predicted = (List<object>)InvokeObject("netcode.ghost list", ("predicted_only", true))["worlds"];
            var clientWorld = (Dictionary<string, object>)predicted.Single();
            Assert.AreEqual(1, clientWorld["total"]);
            var ghost = (Dictionary<string, object>)((List<object>)clientWorld["ghosts"]).Single();
            Assert.AreEqual("CliCommandGhost", ghost["ghostType"]);
            Assert.IsNotNull(ghost["predictionStartTick"]);
        }
    }
}
