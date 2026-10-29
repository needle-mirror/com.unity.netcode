using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace DocumentationCodeSamples
{
    // Using a private class to prevent PVP checks
    partial class ghostobject_rpcs
    {
        static void CallRPCMethod()
        {
            #region CallRPCMethod
            Announcer.AnnounceRoundStart(3);
            #endregion
        }
    }

    #region DeclareRPCMethod
    public partial class Announcer
    {
        // Runs on every connected client when the server calls it.
        [RPC(SendDirection.ServerToClient)]
        public static void AnnounceRoundStart(int roundNumber)
        {
            Debug.Log($"Round {roundNumber} is starting.");
        }
    }

    public partial class PlayerActions : GhostBehaviour
    {
        // Runs on the server, on the server's copy of this same ghost.
        [RPC(SendDirection.ClientToServer)]
        public void RequestEmote(int emoteId)
        {
            Debug.Log($"Player {Ghost.OwnerNetworkId.Value} played emote {emoteId}.");
        }
    }
    #endregion

    // The page shows three alternative declarations of the same custom message.
    // Each one lives in its own container so that the names don't collide.
    partial class InterfaceForm
    {
        #region DeclareCustomMessageInterface
        public struct ScoreUpdate : ICustomMessage
        {
            public int PlayerNetworkId;
            public int Score;
        }
        #endregion

        static void SendToOneConnection(Connection connection)
        {
            #region SendCustomMessageToConnection
            Netcode.RPC.Invoke(new ScoreUpdate { PlayerNetworkId = 2, Score = 40 }, connection);
            #endregion
        }

        static void SendToWorld()
        {
            #region SendCustomMessageToWorld
            Netcode.RPC.Invoke(
                new ScoreUpdate { PlayerNetworkId = 2, Score = 40 },
                serverWorld,
                SendDirection.ServerToClient);
            #endregion
        }

        static NetcodeWorld serverWorld;

        static void SendToAllClients()
        {
            #region SendCustomMessageToAllClients
            Netcode.RPC.Invoke(new ScoreUpdate { PlayerNetworkId = 2, Score = 40 }, Netcode.AllConnections);
            #endregion
        }

        static void ReceiveOnClient()
        {
            #region ReceiveCustomMessage
            foreach (ScoreUpdate update in Netcode.RPC.Query<ScoreUpdate>())
            {
                Debug.Log($"Player {update.PlayerNetworkId} now has {update.Score} points.");
            }
            #endregion
        }

        static void ReceiveOnServerPerConnection()
        {
            #region ReceiveCustomMessagePerConnection
            foreach (Connection connection in Netcode.AllConnections)
            {
                foreach (ScoreUpdate update in Netcode.RPC.Query<ScoreUpdate>(connection))
                {
                    Debug.Log($"{connection.NetworkId.Value} reported {update.Score}.");
                }
            }
            #endregion
        }
    }

    #region DeclareCustomMessageAttribute
    [CustomMessage]
    public partial struct ScoreUpdateFromAttribute
    {
        public int PlayerNetworkId;
        public int Score;
    }
    #endregion

    #region CustomMessageWithHandler
    public partial struct ScoreUpdateFromCustomMessage : ICustomMessage
    {
        public int PlayerNetworkId;
        public int Score;

        void Handle()
        {
            Debug.Log($"Player {PlayerNetworkId} now has {Score} points.");
        }
    }
    #endregion
}
