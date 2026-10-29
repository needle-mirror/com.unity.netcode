using Unity.Netcode;
using UnityEngine;

namespace DocumentationCodeSamples
{
    #region GuardPhysicsEvent
    public partial class ImpactCounter : GhostBehaviour
    {
        public GhostField<int> Impacts;
        [SerializeField] ParticleSystem m_ImpactEffect;

        void OnCollisionEnter(Collision collision)
        {
            if (CanWriteState)
                Impacts.Value += 1;

            // Prediction replays this tick, so this message runs several times for it. We don't want the effect to trigger multiple times.
            if (Netcode.Time.IsFirstTimeFullyPredictingTick)
                m_ImpactEffect.Play();
        }
    }
    #endregion
}
