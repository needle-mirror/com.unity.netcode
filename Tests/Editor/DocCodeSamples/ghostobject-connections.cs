using Unity.Netcode;
using Unity.Networking.Transport;
using UnityEngine;

namespace DocumentationCodeSamples
{
    // Using a private class to prevent PVP checks
    partial class ghostobject_connections
    {
        static void StartSession()
        {
            #region StartSession
            // Listen on all interfaces.
            Netcode.Listen(NetworkEndpoint.AnyIpv4.WithPort(7979));

            // Connect to a specific address.
            Netcode.Connect(NetworkEndpoint.Parse("127.0.0.1", 7979));
            #endregion
        }

        #region ConnectionEvents
        public class ConnectionLogger : MonoBehaviour
        {
            void OnEnable()
            {
                Netcode.OnConnectionEvent += OnConnectionEvent;
            }

            void OnDisable()
            {
                Netcode.OnConnectionEvent -= OnConnectionEvent;
            }

            void OnConnectionEvent(Connection connection, NetcodeConnectionEvent evt)
            {
                if (evt.State == ConnectionState.State.Disconnected)
                {
                    Debug.Log($"{connection.NetworkId.Value} left: {evt.DisconnectReason}");
                    return;
                }

                Debug.Log($"{connection.NetworkId.Value} is now {evt.State}.");
            }
        }
        #endregion

        static void ShutdownKeepingWorlds()
        {
            #region ShutdownKeepWorlds
            Netcode.Shutdown(disposeWorld: false);
            #endregion
        }

        static void Disconnect(Connection connection)
        {
            #region Disconnect
            // Disconnect one connection, from either side.
            connection.RequestDisconnect();

            // Client: leave the server.
            Netcode.RequestDisconnectFromServer();

            // Server: disconnect every client.
            Netcode.RequestDisconnectAllClients();
            #endregion
        }
    }
}
