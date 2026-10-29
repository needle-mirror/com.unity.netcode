# Thin clients

Understand how thin clients simulate additional players in the Unity Editor so you can test multiplayer interactions without extra hardware or testers.

Design thin clients to run as little logic as possible so that they don't put a heavy load on the CPU while testing. Each additional thin client adds extra work to compute each frame.

To create thin clients, set __Num Thin Clients__ in the [PlayMode Tool](playmode-tool.md) window, or create thin client worlds from a class that extends [`ClientServerBootstrap`](xref:Unity.Netcode.ClientServerBootstrap), as described in [Client and server worlds networking model](../client-server-worlds.md). This page describes which systems run on thin client worlds, when to use thin clients, and how to set up their inputs.

## Thin client system filtering

Only systems that you explicitly mark with the [`WorldSystemFilterFlags.ThinClientSimulation`](xref:Unity.Entities.WorldSystemFilterFlags) flag run on thin client worlds. Unity doesn't render thin client data, so thin clients are invisible to the presentation.

In some cases, you might need to check whether your system logic runs for thin clients, and then early out or cancel processing. Use the `World.IsThinClient()` extension methods in these cases. Note that `World.IsClient` returns true for both thin and full clients.

## Thin client workflow recommendations

You can use thin clients in a variety of ways to help test multiplayer games. Consider the following use cases:

* Use thin clients to quickly test client flows such as team assignment, spawn locations, and leaderboards.
* Use thin clients to create builds with large numbers of simulated players, allowing stress and soak testing of your game servers. For example, you can add a configuration option to automatically create `n` thin client worlds (alongside your normal client world) and have each thin client "follow the leader" and automatically attempt to join the same IP address and port as your main client world. Thus, you can use your existing UI flows to get these thin clients into the stress test target server.
* Use thin clients controlled by a second input source. Multiplayer games often have complex PvP interactions, and therefore you often wish to have an AI perform a specific action while your client is interacting with it. For example: crouch, go prone, jump, run diagonally backwards, reload, enable shield, activate ability, and so on. Hooking thin client controls up to keyboard commands allows you to test these situations without requiring a play-test (or a second developer). You can also use thin clients to mirror inputs of the tester, with similarly good results.

## Set up inputs for thin clients

Thin clients don't work with [`AutoCommandTarget`](xref:Unity.Netcode.AutoCommandTarget) by default, because `AutoCommandTarget` requires the same ghost to exist on both the client and the server, and thin clients don't create ghosts. So you need to set up the [`CommandTarget`](xref:Unity.Netcode.CommandTarget) component on the connection entity yourself.

[`IInputComponentData`](xref:Unity.Netcode.IInputComponentData) is the primary input API. It automatically handles writing inputs (from your input struct) directly to the replicated dynamic buffer. When you bake a ghost entity that contains an `IInputComponentData` composed struct, Unity automatically adds an [`ICommandData`](xref:Unity.Netcode.ICommandData) dynamic buffer to the entity. However, this baking process isn't available on thin clients, because thin clients don't create ghost entities.

`ICommandData` is also supported with thin clients ([details here](../command-stream.md)), but you'll need to perform the same thin client set up work described below as with `IInputComponentData`.

### Send input from a thin client

To send input from a thin client, follow these steps:

1. Create an entity containing your `IInputComponentData` (or `ICommandData`) component and the code-generated `InputBufferData<YourInputComponent>` dynamic buffer. This might appear to throw a missing assembly definition error in your IDE, but it will work.
2. If you use `IInputComponentData`, add a [`GhostOwner`](xref:Unity.Netcode.GhostOwner) component to this entity and set its `NetworkId` field to the thin client's own [`NetworkId`](xref:Unity.Netcode.NetworkId).
    - Unity Netcode only copies an `IInputComponentData` into its command buffer if the entity has a `GhostOwner` whose `NetworkId` matches the connection. If you omit the component, or leave `NetworkId` at its default value of `0`, the thin client sends no input and Unity Netcode doesn't report an error.
3. Set up the `CommandTarget` component to point to this entity. In a `[WorldSystemFilter(WorldSystemFilterFlags.ThinClientSimulation)]` system:
   [!code-cs[blobs](../../Tests/Editor/DocCodeSamples/thin-clients.cs#ThinClientInput)]

After the thin client connects and enters the game, the server receives its input in the same command stream as a full client. If the server receives no input from the thin client, check two things. The input entity must have a `GhostOwner` whose `NetworkId` matches the value on the thin client's connection entity, and `CommandTarget.targetEntity` must point to that same entity.

### Set the command target on the server

On the server, you spawn the actual character controller ghost for the thin client, which Unity Netcode replicates to all full clients. If your player ghosts use `AutoCommandTarget`, you only need to set the `CommandTarget` for thin clients. If you don't use `AutoCommandTarget`, you probably already set it for all clients.

[!code-cs[blobs](../../Tests/Editor/DocCodeSamples/thin-clients.cs#ThinClientCommandTarget)]

## Additional resources

- [PlayMode Tool](playmode-tool.md)
- [Client and server worlds networking model](../client-server-worlds.md)
- [Use the command stream to handle user inputs](../command-stream.md)
- [NetcodeSamples > HelloNetcode > ThinClient](https://github.com/Unity-Technologies/EntityComponentSystemSamples/tree/master/NetcodeSamples/Assets/Samples/HelloNetcode/2_Intermediate/06_ThinClients)
- [NetcodeSamples > Asteroids](https://github.com/Unity-Technologies/EntityComponentSystemSamples/blob/f22bb949b3865c68d5fc588a6e8d032096dc788a/NetcodeSamples/Assets/Samples/Asteroids/Client/Systems/InputSystem.cs#L66)
