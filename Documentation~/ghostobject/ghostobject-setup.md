# Use GhostObjects in a project

Set up, script, and connect networked GameObjects, from a first multiplayer scene to predicted physics and one-off events.

Start with a complete multiplayer scene built from an empty project, then work through each part of a GhostObject workflow in more depth: replicating state, writing logic that runs in the prediction loop, managing connections, sending one-off events, and predicting physics.

GhostObject logic runs inside the Unity Netcode prediction loop, which can run your code several times for the same tick. For background on how Unity Netcode predicts and corrects state, refer to [Prediction](../prediction.md).

| **Topic**                                                                       | **Description**                                                                                                                              |
| :------------------------------------------------------------------------------ | :------------------------------------------------------------------------------------------------------------------------------------------- |
| **[Get started with GhostObjects](ghostobject-get-started.md)**                 | Build a multiplayer scene from an empty project, where every connected player controls a server-authoritative, client-predicted GameObject. |
| **[Replicate state over the network](ghostobject-replicate.md)**                   | Author, replicate, and spawn a networked object using GameObjects and MonoBehaviours with GhostObjects.                                      |
| **[Write prediction logic in a GhostBehaviour](ghostobject-prediction.md)**      | Use the GhostBehaviour methods, time, and transform APIs correctly inside the prediction loop.                                               |
| **[Manage connections](ghostobject-connections.md)**                            | Start a session, respond to connection events, and inspect connections using the static Netcode class.                                       |
| **[Send events with RPCs and custom messages](ghostobject-rpcs.md)**            | Send one-off events between the server and its clients with GhostObjects, using RPC methods and custom messages.                             |
| **[Use physics with predicted GhostObjects](ghostobject-physics.md)**           | Set up predicted GameObject physics, and write collision and trigger handling that stays correct when prediction replays a tick.             |

## Additional resources

- [Client and server worlds networking model](../client-server-worlds.md)
- [Synchronization with ghosts](../ghosts.md)
- [Prediction](../prediction.md)
- [Interpolation and extrapolation](../interpolation.md)
