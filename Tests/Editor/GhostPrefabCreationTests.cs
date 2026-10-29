using System;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Netcode.LowLevel.Unsafe;
using Unity.Transforms;
using UnityEngine.TestTools;

namespace Unity.Netcode.Tests
{
    [BurstCompile]
    internal static class FullTickSmoothingCustomCollector
    {
        public static readonly PortableFunctionPointer<GhostPrefabCustomSerializer.CollectComponentDelegate> Collect =
            new PortableFunctionPointer<GhostPrefabCustomSerializer.CollectComponentDelegate>(CollectComponents);
        public static readonly PortableFunctionPointer<GhostPrefabCustomSerializer.CollectComponentDelegate> CollectWithSmoothing =
            new PortableFunctionPointer<GhostPrefabCustomSerializer.CollectComponentDelegate>(CollectComponentsWithSmoothing);

        // only reports LocalTransform for the root: this is what a user collector written before full tick smoothing existed looks like
        [BurstCompile(DisableDirectCall = true)]
        [AOT.MonoPInvokeCallback(typeof(GhostPrefabCustomSerializer.CollectComponentDelegate))]
        static void CollectComponents(IntPtr componentTypesPtr, IntPtr componentCountsPtr)
        {
            ref var componentTypes = ref GhostComponentSerializer.TypeCast<NativeList<ComponentType>>(componentTypesPtr);
            ref var componentCounts = ref GhostComponentSerializer.TypeCast<NativeArray<int>>(componentCountsPtr);
            componentTypes.Add(ComponentType.ReadWrite<LocalTransform>());
            componentCounts[0] = 1;
        }

        // reports the smoothing component itself: the conversion must not end up with a duplicate entry
        [BurstCompile(DisableDirectCall = true)]
        [AOT.MonoPInvokeCallback(typeof(GhostPrefabCustomSerializer.CollectComponentDelegate))]
        static void CollectComponentsWithSmoothing(IntPtr componentTypesPtr, IntPtr componentCountsPtr)
        {
            ref var componentTypes = ref GhostComponentSerializer.TypeCast<NativeList<ComponentType>>(componentTypesPtr);
            ref var componentCounts = ref GhostComponentSerializer.TypeCast<NativeArray<int>>(componentCountsPtr);
            componentTypes.Add(ComponentType.ReadWrite<LocalTransform>());
            componentTypes.Add(ComponentType.ReadOnly<NetcodeFullTickSmoothLocalToWorld>());
            componentCounts[0] = 2;
        }
    }

    internal class GhostPrefabCreationTests
    {
        [Test(Description = "NetcodeFullTickSmoothLocalToWorld is added and stripped by GhostPrefabCreation itself, like PredictedGhost, so a custom CollectComponentFunc that doesn't know about it changes nothing. " +
                            "Otherwise interpolated instances keep a LocalToWorld WriteGroup component and get interpolated as if predicted. " +
                            "A collector that does report it must not end up with a duplicate entry.")]
        public void ConvertToGhostPrefab_CustomCollector_StillStripsFullTickSmoothing([Values] bool collectorReportsIt)
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            testWorld.CreateWorlds(true, 1);

            Entity Convert(EntityManager entityManager)
            {
                var prefab = entityManager.CreateEntity();
                entityManager.AddComponentData(prefab, LocalTransform.Identity);
                GhostPrefabCreation.ConvertToGhostPrefab(entityManager, prefab, new GhostPrefabCreation.Config
                {
                    Name = "CustomCollector",
                    SupportedGhostModes = GhostModeMask.All,
                    DefaultGhostMode = GhostMode.Interpolated,
                    FullTickSmoothing = FullTickSmoothingMode.Interpolate,
                    CollectComponentFunc = collectorReportsIt ? FullTickSmoothingCustomCollector.CollectWithSmoothing : FullTickSmoothingCustomCollector.Collect,
                });
                return prefab;
            }
            var smoothingHash = TypeManager.GetTypeInfo<NetcodeFullTickSmoothLocalToWorld>().StableTypeHash;

            // client conversion: the component stays on the prefab (predicted instances need it), the interpolated instance list must strip it, exactly once
            var clientEntityManager = testWorld.ClientWorlds[0].EntityManager;
            var clientPrefab = Convert(clientEntityManager);
            Assert.IsTrue(clientEntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(clientPrefab));
            ref var disableOnInterpolated = ref clientEntityManager.GetComponentData<GhostPrefabMetaData>(clientPrefab).Value.Value.DisableOnInterpolatedClient;
            var listedForInterpolated = 0;
            for (int i = 0; i < disableOnInterpolated.Length; i++)
            {
                if (disableOnInterpolated[i].StableHash == smoothingHash && disableOnInterpolated[i].EntityIndex == 0)
                    listedForInterpolated++;
            }
            Assert.AreEqual(1, listedForInterpolated, "NetcodeFullTickSmoothLocalToWorld should be removed from interpolated instances exactly once, whether or not the custom collector reported it");

            // server conversion: not a server component, stripped right away
            var serverPrefab = Convert(testWorld.ServerWorld.EntityManager);
            Assert.IsFalse(testWorld.ServerWorld.EntityManager.HasComponent<NetcodeFullTickSmoothLocalToWorld>(serverPrefab), "NetcodeFullTickSmoothLocalToWorld should be stripped from server prefabs even when a custom collector didn't report it");
        }

        [Test]
        [Category(NetcodeTestCategories.Foundational)]
        public void CreateGhostPrefabWithChildren()
        {
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            testWorld.CreateWorlds(true, 1);
            CreatePrefab(testWorld.ServerWorld.EntityManager);
            CreatePrefab(testWorld.ClientWorlds[0].EntityManager);
            testWorld.Connect();
            testWorld.GoInGame();
            //register the prefab to the ghost collection system
            testWorld.Tick();
            var serverCollection = testWorld.TryGetSingletonEntity<GhostCollection>(testWorld.ServerWorld);
            var components = testWorld.ServerWorld.EntityManager.GetBuffer<GhostCollectionComponentType>(serverCollection);
            var types = testWorld.ServerWorld.EntityManager.GetBuffer<GhostCollectionPrefabSerializer>(serverCollection);
            var indices = testWorld.ServerWorld.EntityManager.GetBuffer<GhostCollectionComponentIndex>(serverCollection);
            var serializers = testWorld.ServerWorld.EntityManager.GetBuffer<GhostComponentSerializer.State>(serverCollection);
            var typeData = types[0];
            //all the component should be serialized on the root entity
            for (int i = 0; i < typeData.NumComponents - typeData.NumChildComponents; ++i)
            {
                Assert.AreNotEqual(GhostVariantsUtility.DontSerializeHash, serializers[indices[i + typeData.FirstComponent].SerializerIndex].VariantHash);
            }
            for (int i = typeData.NumComponents - typeData.NumChildComponents; i < typeData.NumComponents; ++i)
            {
                var compIdx = indices[i + typeData.FirstComponent].ComponentIndex;
                if (components[compIdx].Type == ComponentType.ReadWrite<EnableableComponent_0>() ||
                    components[compIdx].Type == ComponentType.ReadWrite<EnableableBuffer_0>())
                {
                    Assert.AreNotEqual(GhostVariantsUtility.DontSerializeHash, serializers[indices[i + typeData.FirstComponent].SerializerIndex].VariantHash);
                }
                else
                {
                    Assert.AreEqual(GhostVariantsUtility.DontSerializeHash, serializers[indices[i + typeData.FirstComponent].SerializerIndex].VariantHash);
                }
            }
        }

        [Test]
        public void CreateGhostPrefab_UseCustomGhostType([Values]bool useValidGuid)
        {
            static void CreateGhost(EntityManager entityManager, Hash128 guid)
            {
                var prefab = entityManager.CreateEntity();
                entityManager.AddComponentData(prefab, new EnableableComponent_0());
                entityManager.AddComponentData(prefab, new EnableableComponent_1());
                entityManager.AddComponentData(prefab, new EnableableComponent_2());
                entityManager.AddComponentData(prefab, new EnableableComponent_3());
                entityManager.AddComponentData(prefab, LocalTransform.Identity);
                //this is just a random string for testing purpose
                GhostPrefabCreation.ConvertToGhostPrefab(entityManager, prefab, new GhostPrefabCreation.Config
                {
                    Name = "TestPrefab",
                    UUID5GhostType = guid,
                    Importance = 0,
                    SupportedGhostModes = GhostModeMask.All,
                    DefaultGhostMode = GhostMode.Interpolated,
                    OptimizationMode = GhostOptimizationMode.Dynamic,
                    UsePreSerialization = false
                });
            }
            //This is just random hash
            var uuid5 = new Hash128("fab209a2a8812a72bffa3198aebaba9f");
            //ensure proper UUID5. This is not enforced by the API, any hash is valid from our point of view.
            if(useValidGuid)
                uuid5 = GhostPrefabCreation.ConvertHash128ToUUID5(uuid5);
            using var testWorld = new NetCodeTestWorld();
            testWorld.Bootstrap(true);
            testWorld.CreateWorlds(true, 1);
            if (!useValidGuid)
            {
                Assert.Throws<InvalidOperationException>(() => CreateGhost(testWorld.ServerWorld.EntityManager, uuid5));
                Assert.Throws<InvalidOperationException>(() => CreateGhost(testWorld.ClientWorlds[0].EntityManager, uuid5));
                return;
            }
            Assert.DoesNotThrow(() => CreateGhost(testWorld.ServerWorld.EntityManager, uuid5));
            Assert.DoesNotThrow(() => CreateGhost(testWorld.ClientWorlds[0].EntityManager, uuid5));
            testWorld.Connect();
            testWorld.GoInGame();
            //register the prefab to the ghost collection system
            testWorld.Tick();
            var serverCollection = testWorld.TryGetSingletonEntity<GhostCollection>(testWorld.ServerWorld);
            var types = testWorld.ServerWorld.EntityManager.GetBuffer<GhostCollectionPrefab>(serverCollection);
            var typeData = types[0];
            Assert.AreEqual(uuid5, (Hash128)typeData.GhostType);
        }

        private static Entity CreatePrefab(EntityManager entityManager)
        {
            //This create a ghost with 5 child entites, of which 3 in the same chunk, and other 2 in distinct chunks
            //for an an overall use of 4 archetypes per ghost.
            var prefab = entityManager.CreateEntity();
            entityManager.AddComponentData(prefab, new EnableableComponent_0());
            entityManager.AddComponentData(prefab, new EnableableComponent_1());
            entityManager.AddComponentData(prefab, new EnableableComponent_2());
            entityManager.AddComponentData(prefab, new EnableableComponent_3());
            entityManager.AddComponentData(prefab, LocalTransform.Identity);
            entityManager.AddComponent<GhostOwner>(prefab);
            entityManager.AddBuffer<EnableableBuffer_0>(prefab);
            entityManager.AddBuffer<EnableableBuffer_1>(prefab);
            entityManager.AddBuffer<EnableableBuffer_2>(prefab);
            var child = entityManager.CreateEntity();
            var linkedEntityGroups = entityManager.AddBuffer<LinkedEntityGroup>(prefab);
            linkedEntityGroups.Add(prefab);
            linkedEntityGroups.Add(child);
            entityManager.AddComponent<Prefab>(child);
            entityManager.AddComponentData(child, new EnableableComponent_0());
            entityManager.AddComponentData(child, new EnableableComponent_1());
            entityManager.AddBuffer<EnableableBuffer_0>(child);
            entityManager.AddBuffer<EnableableBuffer_1>(child);


            //Setup some variants to replicate EnableableComponent_0 and EnableableBuffer_0 using overrides.
            //Expect EnableableComponent_1 .. EnableableComponent_3 are not replicated, as well as the EnableableBuffer_1
            var overrides = SetupComponentOverrides();

            GhostPrefabCreation.ConvertToGhostPrefab(entityManager, prefab, new GhostPrefabCreation.Config
            {
                Name = "TestPrefab",
                Importance = 0,
                SupportedGhostModes = GhostModeMask.All,
                DefaultGhostMode = GhostMode.Interpolated,
                OptimizationMode = GhostOptimizationMode.Dynamic,
                UsePreSerialization = false
            },overrides);

            return prefab;
        }

        private static NativeParallelHashMap<GhostPrefabCreation.Component, GhostPrefabCreation.ComponentOverride> SetupComponentOverrides()
        {
            var overrides = new NativeParallelHashMap<GhostPrefabCreation.Component, GhostPrefabCreation.ComponentOverride>(16, Allocator.Temp);
            overrides.Add(
                new GhostPrefabCreation.Component
                {
                    ComponentType = ComponentType.ReadOnly<EnableableComponent_0>(),
                    ChildIndex = 1
                },
                new GhostPrefabCreation.ComponentOverride
                {
                    OverrideType = GhostPrefabCreation.ComponentOverrideType.Variant,
                    Variant = GhostVariantsUtility.CalculateVariantHashForComponent(ComponentType.ReadOnly<EnableableComponent_0>())
                });
            overrides.Add(
                new GhostPrefabCreation.Component
                {
                    ComponentType = ComponentType.ReadOnly<EnableableBuffer_0>(),
                    ChildIndex = 1
                },
                new GhostPrefabCreation.ComponentOverride
                {
                    OverrideType = GhostPrefabCreation.ComponentOverrideType.Variant,
                    Variant = GhostVariantsUtility.CalculateVariantHashForComponent(ComponentType.ReadOnly<EnableableBuffer_0>())
                });
            return overrides;
        }
    }
}
