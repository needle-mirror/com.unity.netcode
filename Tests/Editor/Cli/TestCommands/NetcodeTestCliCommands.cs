using Unity.Pipeline.Commands;

namespace Unity.Netcode.Tests
{
    /// <summary>
    /// Internal Unity CLI commands for netcode development: group <c>netcode.test</c>. They live in a test assembly,
    /// so they only exist where netcode's tests compile (com.unity.netcode listed as testable, e.g. NetcodeSamples),
    /// never in user projects. With the pipeline's test run, they let an agent run the N4E tests in both single world
    /// host and binary world modes without custom C# that needs approval.
    /// </summary>
    static class NetcodeTestCliCommands
    {
        const string Group = "netcode.test";

        [CliGroupCommand(Group, "Make NetCodeTestWorld tests run in single world host mode (true) or with separate client and server worlds (false), then run them with test run. Same switch as Window > Multiplayer > NetCodeTestWorld Force Use Single World Host.", Tags = new[] { "networking/netcode", "tests" })]
        static object SetSingleWorldHost(
            [CliArg("enable", "true for single world host, false for separate client and server worlds.", Required = true)] bool enable)
        {
            var previous = NetCodeTestWorld.OverrideUseSingleWorldHost;
            NetCodeTestWorld.SetUseSingleWorldHost(enable);
            var current = NetCodeTestWorld.OverrideUseSingleWorldHost;
            return new
            {
                previous,
                singleWorldHost = current,
                // NETCODETESTWORLD_FORCE_SINGLE_WORLD_HOST pins the mode regardless of the setting.
                forcedByDefine = current != enable,
            };
        }
    }
}
