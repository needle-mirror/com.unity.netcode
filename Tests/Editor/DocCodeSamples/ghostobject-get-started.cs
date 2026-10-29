#if NETCODE_DOCSAMPLES_INPUT_SYSTEM
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Scripting;

namespace DocumentationCodeSamples
{
    // Using a private class to prevent PVP checks
    partial class ghostobject_get_started
    {
        #region GameBootstrap
        [Preserve]
        public class GameBootstrap : ClientServerBootstrap
        {
            public override bool Initialize(string defaultWorldName)
            {
                // Create only the default local world, and no client or server world.
                CreateLocalWorld(defaultWorldName);

                // Return true so that Netcode for Entities doesn't create its own worlds.
                return true;
            }
        }
        #endregion

        #region PlayerSpawner
        public class PlayerSpawner : MonoBehaviour
        {
            [SerializeField] GameObject m_PlayerPrefab;

            // One player per connected client, keyed by network ID.
            readonly Dictionary<int, GameObject> m_Players = new Dictionary<int, GameObject>();

            void Awake()
            {
                Netcode.OnConnectionEvent += OnConnectionEvent;

                // The host's own connection doesn't raise a connection event after Awake, so spawn its player here.
                if (Netcode.IsHostRole)
                {
                    SpawnPlayer(Netcode.LocalConnection);
                }
            }

            void OnDestroy()
            {
                Netcode.OnConnectionEvent -= OnConnectionEvent;
            }

            void OnConnectionEvent(Connection connection, NetcodeConnectionEvent evt)
            {
                if (evt.State == ConnectionState.State.Disconnected)
                {
                    // Read the network ID from the event, because the connection is
                    // already gone when a disconnect arrives.
                    DespawnPlayer(evt.Id.Value);
                    return;
                }

                if (evt.State != ConnectionState.State.Connected)
                {
                    return;
                }

                // Only the server instantiates ghosts outside of prediction.
                if (!connection.World.IsServer())
                {
                    return;
                }

                SpawnPlayer(connection);
            }

            void SpawnPlayer(Connection connection)
            {
                GameObject playerInstance = Object.Instantiate(
                    m_PlayerPrefab,
                    transform.position,
                    transform.rotation);

                // Assign ownership so that only this connection can drive the cube.
                GhostObject ghost = playerInstance.GetComponent<GhostObject>();
                if (ghost.HasOwner)
                {
                    ghost.OwnerNetworkId = connection.NetworkId;
                }

                m_Players[connection.NetworkId.Value] = playerInstance;
            }

            void DespawnPlayer(int networkId)
            {
                if (m_Players.TryGetValue(networkId, out GameObject playerInstance))
                {
                    m_Players.Remove(networkId);
                    Object.Destroy(playerInstance);
                }
            }
        }
        #endregion
    }

    #region PlayerController
    public struct PlayerInput : IInputComponentData
    {
        // Strafe on x, and move forward or back on y.
        public Vector2 Move;

        public float Yaw;
        public float Scale;

        // A key press lasts one frame. InputEvent makes sure the tick sees it.
        public InputEvent Jump;
    }

    public partial class PlayerController : GhostBehaviour
    {
        [SerializeField] float m_MoveSpeed = 5f;
        [SerializeField] float m_YawSpeed = 120f;
        [SerializeField] float m_ScaleSpeed = 1.5f;
        [SerializeField] float m_MinScale = 0.3f;
        [SerializeField] float m_MaxScale = 3f;
        [SerializeField] float m_JumpSpeed = 6f;
        [SerializeField] float m_Gravity = 20f;

        // Input for this ghost, captured by PredictionGatherInput on the owning client.
        GhostInput<PlayerInput> m_Input;

        // Replicated so that prediction rolls it back with the transform.
        GhostField<float> m_VerticalSpeed;

        // Runs on the owning client only, before the prediction loop.
        public override void PredictionGatherInput(PredictionGatherInputContext context)
        {
            PlayerInput input = m_Input.PrepareToCapture();
            Keyboard keyboard = Keyboard.current;

            if (keyboard != null)
            {
                if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed)
                {
                    input.Move.x -= 1f;
                }
                if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed)
                {
                    input.Move.x += 1f;
                }
                if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed)
                {
                    input.Move.y -= 1f;
                }
                if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed)
                {
                    input.Move.y += 1f;
                }

                if (keyboard.qKey.isPressed)
                {
                    input.Yaw -= 1f;
                }
                if (keyboard.eKey.isPressed)
                {
                    input.Yaw += 1f;
                }

                if (keyboard.rKey.isPressed)
                {
                    input.Scale += 1f;
                }
                if (keyboard.fKey.isPressed)
                {
                    input.Scale -= 1f;
                }

                if (keyboard.spaceKey.wasPressedThisFrame)
                {
                    input.Jump.Set();
                }
            }

            m_Input.Capture(input);
        }

        // Runs once per tick on the server, and once or more per frame on the
        // predicting client. Replicated state and the transform are rolled back
        // and resimulated.
        public override void PredictionUpdate(PredictionUpdateContext context)
        {
            PlayerInput input = m_Input.GetForCurrentTick();

            // Jump, then fall back to the ground at y = 0.
            if (input.Jump.IsSet)
            {
                m_VerticalSpeed.Value = m_JumpSpeed;
            }
            m_VerticalSpeed.Value -= m_Gravity * context.TickedDeltaTime;

            Vector3 move = new Vector3(input.Move.x, 0f, input.Move.y).normalized * m_MoveSpeed;
            move.y = m_VerticalSpeed.Value;
            transform.position += move * context.TickedDeltaTime;
            if (transform.position.y < 0f)
            {
                transform.position = new Vector3(transform.position.x, 0f, transform.position.z);
                m_VerticalSpeed.Value = 0f;
            }

            // Rotate around the world Y axis.
            transform.Rotate(
                Vector3.up,
                input.Yaw * m_YawSpeed * context.TickedDeltaTime,
                Space.World);

            // Scale uniformly. Netcode replicates the GameObject's scale, so read the
            // current scale from the transform.
            float scale = Mathf.Clamp(
                transform.localScale.x + input.Scale * (m_ScaleSpeed * context.TickedDeltaTime),
                m_MinScale,
                m_MaxScale);
            transform.localScale = new Vector3(scale, scale, scale);
        }
    }
    #endregion
}
#endif
