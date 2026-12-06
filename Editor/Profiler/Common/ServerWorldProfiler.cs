using Unity.Profiling.Editor;
using System;
using UnityEngine;

namespace Unity.NetCode.Editor
{
    /// <summary>
    /// The profiler module for the server world in Netcode for Entities.
    /// </summary>
    [Serializable]
    [ProfilerModuleMetadata("Server World", IconPath = "Packages/com.unity.netcode/EditorIcons/GhostAuthoring.png")]
    class ServerWorldProfiler : ProfilerModule
    {
        public ServerWorldProfiler()
            : base(new[]
            {
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.GhostSnapshotsCounterNameServer, ProfilerMetricsConstants.ServerCategory),
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.GhostInstancesCounterNameServer, ProfilerMetricsConstants.ServerCategory)
            }, ProfilerModuleChartType.Line) { } // TODO: Make it a bar chart once it's available

        public override ProfilerModuleViewController CreateDetailsViewController()
            => new NetcodeForEntitiesProfilerModuleViewController(ProfilerWindow, NetworkRole.Server);
    }
}
