using Unity.Profiling.Editor;
using System;

namespace Unity.NetCode.Editor
{
    /// <summary>
    /// The profiler module for the client world in Netcode for Entities.
    /// </summary>
    [Serializable]
    [ProfilerModuleMetadata("Client World", IconPath = "Packages/com.unity.netcode/EditorIcons/GhostAuthoring.png")]
    class ClientWorldProfiler : ProfilerModule
    {
        public ClientWorldProfiler()
            : base(new[]
            {
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.GhostSnapshotsCounterNameClient, ProfilerMetricsConstants.ClientCategory),
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.GhostInstancesCounterNameClient, ProfilerMetricsConstants.ClientCategory),
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.JitterCounterName, ProfilerMetricsConstants.ClientCategory),
                new ProfilerCounterDescriptor(ProfilerMetricsConstants.RTTCounterName, ProfilerMetricsConstants.ClientCategory),
            }, ProfilerModuleChartType.Line) { } // TODO: Make it a bar chart once it's available

        public override ProfilerModuleViewController CreateDetailsViewController()
            => new NetcodeForEntitiesProfilerModuleViewController(ProfilerWindow, NetworkRole.Client);
    }
}
