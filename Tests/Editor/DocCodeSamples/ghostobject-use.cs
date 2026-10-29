using System;
using Unity.Burst;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Netcode;
using Unity.Transforms;

namespace DocumentationCodeSamples
{
    #region CombineBothApproaches
    // reused between GameObject and ECS flows
    [Serializable]
    public struct MobHealth : IComponentData
    {
        [GhostField] public int Value;
    }

    // Each mob GameObject shares its health with ECS code through a GhostComponentRef.
    public partial class Mob : GhostBehaviour
    {
        public GhostComponentRef<MobHealth> Health;

        public void Heal(int quantiy)
        {
            MobHealth health = Health.Read();
            health.Value += quantiy;
            Health.Write(health);
        }
    }

    // GameObject code changes a single mob's health through the same component.
    public partial class MyCharacter : GhostBehaviour
    {
        public void Heal(Mob mob, int amount)
        {
            mob.Heal(amount);
        }
    }

    // A Burst-compiled system checks every mob at once and sets the health of mobs out of bounds to 0.
    [BurstCompile]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial struct MobOutOfBoundsSystem : ISystem
    {
        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            new KillOutOfBoundsJob { MaxDistance = 100f }.ScheduleParallel();
        }

        [BurstCompile]
        partial struct KillOutOfBoundsJob : IJobEntity
        {
            public float MaxDistance;

            void Execute(ref MobHealth health, in LocalTransform transform)
            {
                if (math.length(transform.Position) > MaxDistance)
                {
                    health.Value = 0;
                }
            }
        }
    }


    #endregion
}
