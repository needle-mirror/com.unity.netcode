using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.NetcodeTime;
using Unity.Transforms;
using UnityEngine;

namespace DocumentationCodeSamples
{
    // Using a private class to prevent PVP checks
    partial class ghostobject_prediction
    {
        public struct PlayerInput : IInputComponentData
        {
            public int Horizontal;
        }

        static void SwitchPredictionMode(GhostObject ghostObject)
        {
            #region PredictionSwitching
            // Predict this ghost, blending the visual transition over 0.2 s.
            ghostObject.ConvertToPredicted(0.2f);

            // Go back to interpolated.
            ghostObject.ConvertToInterpolated(0.2f);
            #endregion
        }

        public partial class SetupExample : GhostBehaviour
        {
            #region AwakeBaseCall
            public override void Awake()
            {
                base.Awake();
                // Your setup.
            }
            #endregion
        }
    }

    public partial class ShotCounter : GhostBehaviour
    {
        [SerializeField] ParticleSystem m_MuzzleFlash;

        #region GuardSideEffects
        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            // Runs many times per tick during rollback, so guard the effect.
            if (Netcode.Time.IsFirstTimeFullyPredictingTick)
                m_MuzzleFlash.Play();
        }
        #endregion

        public void AwardScore()
        {
            #region ServerOnlyLogic
            if (IsServer)
            {
                // Award the score. The server owns this decision.
            }
            #endregion
        }

        public void ReadTime()
        {
            #region AccessTime
            NetworkTime time = Netcode.Time;
            if (time.IsFirstTimeFullyPredictingTick)
            {
                // ...
            }
            #endregion
        }

        public void ReadTickRate()
        {
            #region ReadTickRate
            ClientServerTickRate tickRate = Netcode.ClientServerTickRate;

            int ticksPerSecond = tickRate.SimulationTickRate;
            float secondsPerTick = tickRate.SimulationFixedTimeStep;
            #endregion
        }

        public void ReadTransform()
        {
            #region TickAccurateTransform
            // Non-smoothed, tick-accurate.
            LocalTransform t = Ghost.GhostTransform.Read(); // use this to access all fields in one batch.
            Vector3 authoritative = Ghost.Position; // for individual fields
            Quaternion rotation = Ghost.Rotation;

            // May be visually smoothed when outside PredictionUpdate.
            Vector3 rendered = transform.localPosition;
            #endregion
        }
    }

    namespace GhostObjectPrediction
    {
        public struct PlayerInput : IInputComponentData
        {
            public int Horizontal;
        }

        public partial class InputReader : GhostBehaviour
        {
            #region ReadPastInput
            GhostInput<PlayerInput> input;

            public override void PredictionUpdate(PredictionUpdateContext context)
            {
                if (input.TryGetCapturedAtPreviousTick(out PlayerInput previous))
                {
                    // Compare against the current input to detect a change.
                }
            }
            #endregion
        }
    }

    #region ParentGhostPredicted
    public struct CarryInput : IInputComponentData
    {
        public InputEvent Grab;
        public InputEvent Drop;
    }

    public partial class Carrier : GhostBehaviour
    {
        [SerializeField] GhostObject m_Item;
        GhostInput<CarryInput> m_Input;

        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            CarryInput input = m_Input.GetForCurrentTick();
            if (input.Grab.IsSet)
                m_Item.transform.SetParent(Ghost.transform);
            if (input.Drop.IsSet)
                m_Item.transform.SetParent(null);
        }
    }
    #endregion

    #region ParentChanged
    public partial class CarryEffect : GhostBehaviour
    {
        [SerializeField] ParticleSystem m_PickUpEffect;

        public override void Awake()
        {
            base.Awake();
            Ghost.OnParentChanged += HandleParentChanged;
        }

        void HandleParentChanged(Transform previousParent, Transform newParent)
        {
            // A predicted ghost replays its parent change, so play the effect only the first time.
            // An interpolated ghost receives each replicated parent change once, outside the prediction loop.
            bool isFirstTime = !CanWriteState || Netcode.Time.IsFirstTimeFullyPredictingTick;
            if (newParent != null && isFirstTime)
                m_PickUpEffect.Play();
        }
    }
    #endregion

    #region SpawnCallbacks
    public partial class TrackedPlayer : GhostBehaviour
    {
        public static readonly List<GhostObject> SpawnedPlayers = new ();

        public override void OnGhostSpawn()
        {
            // this would work in Awake, but not in the case of delayed spawning
            SpawnedPlayers.Add(this.Ghost);
        }

        public override void OnGhostDespawn()
        {
            SpawnedPlayers.Remove(this.Ghost);
        }
    }
    #endregion
}
