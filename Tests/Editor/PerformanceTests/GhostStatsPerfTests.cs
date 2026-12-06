#if UNITY_EDITOR && !NETCODE_NDEBUG && UNITY_6000_0_OR_NEWER
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Entities;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.PerformanceTesting;
using Unity.Profiling;
using Unity.Transforms;
using UnityEditorInternal;
using UnityEngine.Profiling;

namespace Unity.NetCode.Tests.Performance
{
    internal class GhostStatsPerfTests
    {
        const int k_WarmupTicks = 32;
        const int k_MeasuredTicks = 128;

        static readonly ComponentType[] k_GhostTypes =
        {
            ComponentType.ReadWrite<LocalTransform>(),
            ComponentType.ReadWrite<EnableableComponent_0>(),
            ComponentType.ReadWrite<EnableableComponent_1>(),
            ComponentType.ReadWrite<EnableableComponent_2>(),
            ComponentType.ReadWrite<EnableableComponent_3>(),
            ComponentType.ReadWrite<EnableableComponent_4>(),
            ComponentType.ReadWrite<EnableableComponent_5>(),
            ComponentType.ReadWrite<EnableableComponent_6>(),
            ComponentType.ReadWrite<EnableableComponent_7>(),
            ComponentType.ReadWrite<EnableableComponent_8>(),
            ComponentType.ReadWrite<EnableableComponent_9>(),
        };

        bool m_PrevProfilerEnabled;
        bool[] m_PrevAreaEnabled;

        [SetUp]
        public void SetUp()
        {
            m_PrevProfilerEnabled = ProfilerDriver.enabled;
            ProfilerDriver.enabled = false;
            m_PrevAreaEnabled = ProfilerFrameRecorder.DisableNonEssentialAreas();
        }

        [TearDown]
        public void TearDown()
        {
            ProfilerDriver.enabled = m_PrevProfilerEnabled;
            ProfilerFrameRecorder.RestoreAreas(m_PrevAreaEnabled);
        }

        [Test, Performance]
        public void GhostStats_CostPerTick_ScalesWithGhostTypes([Values(10, 100, 500)] int ghostTypeCount, [Values] bool profilerEnabled)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            testWorld.CreateWorlds(true, 1);

            var serverPrefabs = new Entity[ghostTypeCount];
            for (int i = 0; i < ghostTypeCount; ++i)
            {
                serverPrefabs[i] = CreatePrefab($"StatsPerfGhost-{i}", testWorld.ServerWorld.EntityManager);
                CreatePrefab($"StatsPerfGhost-{i}", testWorld.ClientWorlds[0].EntityManager);
            }

            testWorld.Connect();
            testWorld.GoInGame();

            var serverEntityManager = testWorld.ServerWorld.EntityManager;
            var instances = new Entity[ghostTypeCount];
            for (int i = 0; i < ghostTypeCount; ++i)
                instances[i] = serverEntityManager.Instantiate(serverPrefabs[i]);

            Profiler.enabled = profilerEnabled;
            for (int i = 0; i < k_WarmupTicks; ++i)
                TickWithChanges(testWorld, instances, i);

            var serverWorld = testWorld.ServerWorld;
            var clientWorld = testWorld.ClientWorlds[0];
            var recorders = new List<PerfTestRecorder.SampleRecorder>();
            recorders.AddRange(PerfTestRecorder.CreateRecorders(serverWorld, serverWorld.GetExistingSystem<GhostStatsCollectionSystem>()));
            recorders.AddRange(PerfTestRecorder.CreateRecorders(clientWorld, clientWorld.GetExistingSystem<GhostStatsCollectionSystem>()));
            recorders.Add(CreateManagedSystemRecorder(serverWorld, serverWorld.GetExistingSystem<ProfilerMetricsCollector>()));
            recorders.Add(CreateManagedSystemRecorder(clientWorld, clientWorld.GetExistingSystem<ProfilerMetricsCollector>()));
            recorders.AddRange(PerfTestRecorder.CreateRecorders(serverWorld, serverWorld.GetExistingSystem<GhostSendSystem>()));
            recorders.AddRange(PerfTestRecorder.CreateRecorders(clientWorld, clientWorld.GetExistingSystem<GhostReceiveSystem>()));
            var recorderArray = recorders.ToArray();

            PerfTestRecorder.StartRecording(recorderArray);
            for (int i = 0; i < k_MeasuredTicks; ++i)
                TickWithChanges(testWorld, instances, k_WarmupTicks + i);
            PerfTestRecorder.StopRecording(recorderArray);
            Profiler.enabled = false;

            foreach (var r in recorderArray)
            {
                var totalNs = r.Recorder.GetSample(0).Value;
                Measure.Custom(new SampleGroup($"{r.SampleName} per tick", SampleUnit.Millisecond), totalNs / 1e6 / k_MeasuredTicks);
                r.Recorder.Dispose();
            }
            Measure.Custom(new SampleGroup("JobsUtility.ThreadIndexCount", SampleUnit.Undefined), JobsUtility.ThreadIndexCount);
        }

        static void TickWithChanges(NetCodeTestWorld testWorld, Entity[] instances, int tick)
        {
            var entityManager = testWorld.ServerWorld.EntityManager;
            foreach (var instance in instances)
                entityManager.SetComponentData(instance, new EnableableComponent_0 { value = tick });
            testWorld.Tick();
        }

        static PerfTestRecorder.SampleRecorder CreateManagedSystemRecorder(World world, SystemHandle handle)
        {
            var markerName = EntityManager.EntityManagerDebug.GetSystemProfilerMarkerName(world, handle);
            return new PerfTestRecorder.SampleRecorder
            {
                SampleName = markerName,
                Recorder = new ProfilerRecorder(markerName, 1, ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.SumAllSamplesInFrame),
            };
        }

        static Entity CreatePrefab(string name, EntityManager entityManager)
        {
            var entity = entityManager.CreateEntity(k_GhostTypes);
            GhostPrefabCreation.ConvertToGhostPrefab(entityManager, entity, new GhostPrefabCreation.Config
            {
                Name = name,
                Importance = 0,
                SupportedGhostModes = GhostModeMask.All,
                DefaultGhostMode = GhostMode.Interpolated,
                OptimizationMode = GhostOptimizationMode.Dynamic,
                UsePreSerialization = false,
            });
            return entity;
        }
    }
}
#endif
