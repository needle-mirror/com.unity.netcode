using Unity.Netcode;
using Unity.Networking.Transport;
using UnityEngine;

namespace DocumentationCodeSamples
{
    // Using a private class to prevent PVP checks
    partial class ghostobject_replicate
    {
        static GameObject prefab;

        static void StartHostAndSpawn()
        {
            #region StartHostAndSpawn
            // Start a host: listen for clients and play as a local client at the same time.
            Netcode.StartAsHost(NetworkEndpoint.AnyIpv4.WithPort(7979));

            // On the server, instantiate the prefab. Netcode replicates it to clients automatically.
            var instance = Object.Instantiate(prefab);
            #endregion
        }

        static void SpawnPlayer(Connection owner, Vector3 spawnPosition)
        {
            #region SetUpAfterInstantiate
            GameObject instance = Object.Instantiate(prefab, spawnPosition, Quaternion.identity);
            var playerHealth = instance.GetComponent<PlayerHealth>();
            playerHealth.Health.Value = 50;
            playerHealth.Ghost.OwnerNetworkId = owner.NetworkId;
            #endregion
        }

        static void RegisterPrefabManually()
        {
            #region RegisterPrefab
            // The prefab has Skip Automatic Prefab Registration enabled, so its settings can still change.
            prefab.GetComponent<GhostObject>().HasOwner = true;
            Netcode.RegisterPrefab(prefab);
            #endregion
        }

        #region DelayedSpawn
        static GhostObject pickup;

        static void CreatePickup()
        {
            pickup = Object.Instantiate(prefab).GetComponent<GhostObject>();
        }

        static void ShowPickup()
        {
            pickup.Spawn();
        }

        static void HidePickup()
        {
            pickup.Despawn();
        }
        #endregion
    }

    #region ReplicateState
    public partial class PlayerHealth : GhostBehaviour
    {
        // Replicated from the server to all clients.
        public GhostField<int> Health = new(100);

        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            Health.Value -= 1;
        }
    }
    #endregion
}
