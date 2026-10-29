using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Netcode;
using Unity.Transforms;
using UnityEngine;

namespace DocumentationCodeSamples
{
    partial class networked_cube
    {
        #region EstablishConnection
        // Create a custom bootstrap to configure auto-connect (enabled by default, on port 7979).
        // The bootstrap can also be used to configure other settings as well as to
        // manually decide which worlds (client and server) to create based on user input
        [UnityEngine.Scripting.Preserve]
        public class GameBootstrap : ClientServerBootstrap
        {
            public override bool Initialize(string defaultWorldName)
            {
                AutoConnectPort = 7979; // Auto connect is on by default; set your chosen port (0 disables it)
                return base.Initialize(defaultWorldName); // Use the regular bootstrap
            }
        }
        #endregion

        #region DynamicAssemblyList
        /// <summary>
        /// This allows sending RPCs between a stand alone build and the editor for testing purposes in the event when you finish this example
        /// you want to connect a server-client stand alone build to a client configured editor instance.
        /// </summary>
        [BurstCompile]
        [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation | WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ThinClientSimulation)]
        [UpdateInGroup(typeof(InitializationSystemGroup))]
        [CreateAfter(typeof(RpcSystem))]
        public partial struct SetRpcSystemDynamicAssemblyListSystem : ISystem
        {
            public void OnCreate(ref SystemState state)
            {
                SystemAPI.GetSingletonRW<RpcCollection>().ValueRW.DynamicAssemblyList = true;
                state.Enabled = false;
            }
        }
        #endregion

        #region CubeAuthoring
        public struct Cube : IComponentData
        {
        }

        [DisallowMultipleComponent]
        public class CubeAuthoring : MonoBehaviour
        {
            class CubeBaker : Baker<CubeAuthoring>
            {
                public override void Bake(CubeAuthoring authoring)
                {
                    var entity = GetEntity(TransformUsageFlags.Dynamic);
                    AddComponent<Cube>(entity);
                }
            }
        }
        #endregion

        #region CubeSpawner
        public struct CubeSpawner : IComponentData
        {
            public Entity Cube;
        }

        [DisallowMultipleComponent]
        public class CubeSpawnerAuthoring : MonoBehaviour
        {
            public GameObject Cube;

            class Baker : Baker<CubeSpawnerAuthoring>
            {
                public override void Bake(CubeSpawnerAuthoring authoring)
                {
                    CubeSpawner component = default(CubeSpawner);
                    component.Cube = GetEntity(authoring.Cube, TransformUsageFlags.Dynamic);
                    var entity = GetEntity(TransformUsageFlags.Dynamic);
                    AddComponent(entity, component);
                }
            }
        }
        #endregion

        #region InitializeConnection
        // Tag added to new connections on the server once they have been initialized, so it's only done once
        public struct ConnectionInitialized : IComponentData
        {
        }

        // Connections are placed in game automatically once they have a NetworkId, so the server can spawn the player
        // for a new connection right away, without waiting for the client to request it.
        [BurstCompile]
        [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
        public partial struct InitializeConnectionServerSystem : ISystem
        {
            [BurstCompile]
            public void OnCreate(ref SystemState state)
            {
                state.RequireForUpdate<CubeSpawner>();

                var builder = new EntityQueryBuilder(Allocator.Temp)
                    .WithAll<NetworkId, NetworkStreamInGame>()
                    .WithNone<ConnectionInitialized>();
                state.RequireForUpdate(state.GetEntityQuery(builder));
            }

            [BurstCompile]
            public void OnUpdate(ref SystemState state)
            {
                // Get the prefab to instantiate
                var prefab = SystemAPI.GetSingleton<CubeSpawner>().Cube;

                // Get the name of the prefab being instantiated
                state.EntityManager.GetName(prefab, out var prefabName);
                var worldName = new FixedString32Bytes(state.WorldUnmanaged.Name);

                var commandBuffer = new EntityCommandBuffer(Allocator.Temp);
                foreach (var (networkId, connection) in SystemAPI.Query<RefRO<NetworkId>>().WithAll<NetworkStreamInGame>().WithNone<ConnectionInitialized>().WithEntityAccess())
                {
                    // Tag the connection so it's only initialized once
                    commandBuffer.AddComponent<ConnectionInitialized>(connection);

                    // Log information about the new connection that includes the client's assigned NetworkId and the name of the prefab spawned.
                    UnityEngine.Debug.Log($"'{worldName}' connection '{networkId.ValueRO.Value}' is in game, spawning a Ghost '{prefabName}' for them!");

                    // Instantiate the prefab
                    var player = commandBuffer.Instantiate(prefab);
                    // Associate the instantiated prefab with the connected client's assigned NetworkId
                    commandBuffer.SetComponent(player, new GhostOwner { NetworkId = networkId.ValueRO.Value });

                    // Add the player to the linked entity group so it is destroyed automatically on disconnect
                    commandBuffer.AppendToBuffer(connection, new LinkedEntityGroup { Value = player });
                }
                commandBuffer.Playback(state.EntityManager);
            }
        }
        #endregion

        #region MovingCube
        public struct CubeInput : IInputComponentData
        {
            public int Horizontal;
            public int Vertical;
        }

        [DisallowMultipleComponent]
        public class CubeInputAuthoring : MonoBehaviour
        {
            class CubeInputBaking : Unity.Entities.Baker<CubeInputAuthoring>
            {
                public override void Bake(CubeInputAuthoring authoring)
                {
                    var entity = GetEntity(TransformUsageFlags.Dynamic);
                    AddComponent<CubeInput>(entity);
                }
            }
        }

        [UpdateInGroup(typeof(GhostInputSystemGroup))]
        public partial struct SampleCubeInput : ISystem
        {
            public void OnCreate(ref SystemState state)
            {
                state.RequireForUpdate<NetworkStreamInGame>();
                state.RequireForUpdate<CubeSpawner>();
            }

            public void OnUpdate(ref SystemState state)
            {
                foreach (var playerInput in SystemAPI.Query<RefRW<CubeInput>>().WithAll<GhostOwnerIsLocal>())
                {
                    playerInput.ValueRW = default;
                    if (Input.GetKey("left"))
                        playerInput.ValueRW.Horizontal -= 1;
                    if (Input.GetKey("right"))
                        playerInput.ValueRW.Horizontal += 1;
                    if (Input.GetKey("down"))
                        playerInput.ValueRW.Vertical -= 1;
                    if (Input.GetKey("up"))
                        playerInput.ValueRW.Vertical += 1;
                }
            }
        }
        #endregion

        #region CubeMovementSystem
        [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
        [BurstCompile]
        public partial struct CubeMovementSystem : ISystem
        {
            [BurstCompile]
            public void OnUpdate(ref SystemState state)
            {
                var speed = SystemAPI.Time.DeltaTime * 4;
                foreach (var (input, trans) in SystemAPI.Query<RefRO<CubeInput>, RefRW<LocalTransform>>().WithAll<Simulate>())
                {
                    var moveInput = new float2(input.ValueRO.Horizontal, input.ValueRO.Vertical);
                    moveInput = math.normalizesafe(moveInput) * speed;
                    trans.ValueRW.Position += new float3(moveInput.x, 0, moveInput.y);
                }
            }
        }
        #endregion
    }
}
