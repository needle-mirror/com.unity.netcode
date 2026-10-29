# Connecting server and clients

Unity Netcode uses the [Unity Transport package](https://docs.unity3d.com/Packages/com.unity.transport@latest) to manage connections and stores each connection as an entity. Each connection entity has a [NetworkStreamConnection](xref:Unity.Netcode.NetworkStreamConnection) component with the `Transport` handle for the connection. When the connection is closed, either because the server disconnected the user or the client requested to disconnect, the entity is destroyed.

> [!NOTE]
> In [single-world host mode](single-world-host-mode.md), the host has no transport connection to itself. The host player is instead represented by a local connection entity (a `LocalConnection` singleton with a `NetworkId`, but no `NetworkStreamConnection`), created automatically in the host world. Remote clients connecting to the host are regular connection entities as described on this page. Refer to [Single-world host mode](single-world-host-mode.md) for details.

To target which entity should receive the player commands, when not using the [`AutoCommandTarget` feature](command-stream.md#automatically-handling-commands-autocommandtarget) or for having more manual control, each connection has a [CommandTarget](xref:Unity.Netcode.CommandTarget) which must point to the entity where the received commands need to be stored. Your game is responsible for keeping this entity reference up to date.

A connection is marked as being in-game with the `NetworkStreamInGame` component. Netcode adds this component automatically on both the client and the server as soon as the connection is established and a `NetworkId` is assigned. Without the `NetworkStreamInGame` component, the client doesn't send commands and the server doesn't send snapshots. This also applies to the host's own local connection in [single-world host mode](single-world-host-mode.md).

You can remove the component to pause snapshots and commands (for example, while loading a level), and add it back to resume. To keep connections RPC-only until your game logic adds `NetworkStreamInGame` itself, disable `NetcodeConfig.AutomaticStateReplication` in your `NetcodeConfig` asset. 

To request to disconnect, add a `NetworkStreamRequestDisconnect` component to the entity. Direct disconnection through the driver is not supported.

> [!NOTE]
> In [single-world host mode](single-world-host-mode.md), the host's own local connection can't be disconnected (there's no transport connection to close, and `NetworkStreamRequestDisconnect` has no effect on it). To stop hosting, you can reset your driver to stop listening. Remote client connections can be disconnected as usual.

### Incoming buffers

Each connection can have up to three incoming buffers, one for each type of stream: commands, RPCs, and snapshots (client only).

- [IncomingRpcDataStreamBuffer](xref:Unity.Netcode.IncomingRpcDataStreamBuffer)
- [IncomingCommandDataStreamBuffer](xref:Unity.Netcode.IncomingCommandDataStreamBuffer)
- [IncomingSnapshotDataStreamBuffer](xref:Unity.Netcode.IncomingSnapshotDataStreamBuffer)

When a client receives a snapshot from the server, the message is queued into the buffer and processed later by the [`GhostReceiveSystem`](xref:Unity.Netcode.GhostReceiveSystem).
RPCs and commands follow the same principle. The messages are gathered first by the [`NetworkStreamReceiveSystem`](xref:Unity.Netcode.NetworkStreamReceiveSystem) and then consumed by the respective RPC and command receive system.

> [!NOTE]
> Server connection does not have an IncomingSnapshotDataStreamBuffer.

> [!NOTE]
> In [single-world host mode](single-world-host-mode.md), the host's local connection only has RPC buffers. It has no command or snapshot buffers because the host's inputs and ghosts are processed in-place, without serialization.

### Outgoing buffers

Each connection can have up to two outgoing buffers: one for RPCs and one for commands (client only).

- [OutgoingRpcDataStreamBuffer](xref:Unity.Netcode.OutgoingRpcDataStreamBuffer)
- [OutgoingCommandDataStreamBuffer](xref:Unity.Netcode.OutgoingCommandDataStreamBuffer)

When commands are produced, they're first queued into the outgoing buffer, which is flushed by the client at regular intervals (every new tick). RPC messages follow the sample principle: they're gathered initially by their respective send system that encodes them into the buffer. Then, the [RpcSystem](xref:Unity.Netcode.RpcSystem) flushes the RPCs in the queue (by coalescing multiple messages into one maximum transmission unit (MTU)) at regular intervals.

## Connection flow

When your application starts, `ClientServerBootstrap` creates the worlds (client and server worlds, or a single host world in [single-world host mode](single-world-host-mode.md)) and, by default, connects them automatically: `ClientServerBootstrap.AutoConnectPort` defaults to 7979, so the server starts listening on that port and the client connects to it.

If you want to decide how and when the server and client open their communication channel, disable auto connection by setting `AutoConnectPort` to 0 in a custom bootstrap. You can also disable bootstrapping altogether: project-wide in your `NetcodeConfig` asset (**Edit** > **Project Settings** > **Multiplayer**), or for a single scene with the [`OverrideAutomaticNetcodeBootstrap`](xref:Unity.Netcode.OverrideAutomaticNetcodeBootstrap) component. For more information, refer to [Override bootstrapping for a single scene](client-server-worlds.md#override-bootstrapping-for-a-single-scene).

There are a number of different options:

- [Manually start listening for a connection on the server, or connect to a server from the client using the `NetworkStreamDriver`.](#manually-listen-or-connect)
- [Automatically connect and listen by using the `AutoConnectPort` (and relative `DefaultConnectAddress`).](#using-the-autoconnectport)
- [Create a `NetworkStreamRequestConnect` and/or `NetworkStreamRequestListen` request in the client and/or server world respectively.](#controlling-the-connection-flow-using-networkstreamrequest)

In [single-world host mode](single-world-host-mode.md), the host world only listens: there's no local `Connect` step because the host player isn't connected through the transport. All of the listen options above apply to the host world (`Listen`, `AutoConnectPort`, `NetworkStreamRequestListen`), while the connect options only apply to remote clients connecting to it.

> [!NOTE]
> Regardless of how you choose to connect to the server, we strongly recommend ensuring `Application.runInBackground` is `true` while connected.
> You can do so by setting `Application.runInBackground = true;` directly, or setting it project-wide via **Project Settings** > **Player** > **Resolution and Presentation**.
> If you don't, your multiplayer game will stall (and likely disconnect) if and when the application loses focus (for example, by the player tabbing out), as netcode will be unable to tick.
> The server should likely always have this enabled.
> We provide error warnings for both via `WarnAboutApplicationRunInBackground`.

### Manually listen or connect

Because auto connection is enabled by default, first set `ClientServerBootstrap.AutoConnectPort` to 0 in a custom bootstrap. Then, to establish a connection, you must get the [NetworkStreamDriver](xref:Unity.Netcode.NetworkStreamDriver) singleton (present on both client and server worlds) and then call either `Connect` or `Listen` on it.

Refer to the [DOTS samples repository](https://github.com/Unity-Technologies/EntityComponentSystemSamples/blob/master/NetcodeSamples/Assets/Samples/HelloNetcode/1_Basics/01_BootstrapAndFrontend/Frontend/Frontend.cs#L80) for example code that covers manually listening and connecting.

### Using the `AutoConnectPort`

The `ClientServerBootstrap` [`AutoConnectPort` field](xref:Unity.Netcode.ClientServerBootstrap.AutoConnectPort) contains two special properties that can be used to instruct the server and client to automatically listen and connect respectively when initially set up.

- [DefaultConnectAddress](xref:Unity.Netcode.ClientServerBootstrap.DefaultConnectAddress)
- [DefaultListenAddress](xref:Unity.Netcode.ClientServerBootstrap.DefaultListenAddress)

The `AutoConnectPort` defaults to 7979, so auto connection is enabled out of the box. To use a different port (or to disable auto connection by setting it to 0), create a custom [bootstrap](client-server-worlds.md#customize-the-bootstrapping-flow) and set the value before creating your worlds. For example:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/network-connection.cs#AutoConnectPort)]

The server starts listening at the wildcard address (`DefaultListenAddress`:`AutoConnectPort`). The `DefaultListenAddress` is by default set to `NetworkEndpoint.AnyIpv4`. The client starts connecting to server address (`DefaultConnectAddress`:`AutoConnectPort`). The `DefaultConnectAddress` is by default set to `NetworkEndpoint.LoopbackIpv4`. A [single-world host](single-world-host-mode.md) world only auto-listens (at `DefaultListenAddress`:`AutoConnectPort`), as there's no local client connection to establish.

Auto connect is enabled by default so that a new project connects with no setup, and it targets one fixed endpoint that your project knows before it creates any worlds. This suits local development and connecting to a dedicated server at a known address.

Most projects need to change this default. As soon as your application has a main menu, or any other screen where the player chooses whether to host or join, the endpoint isn't known until the player makes that choice. Set `AutoConnectPort` to 0 and establish the connection yourself instead. For more information, refer to [Manually listen or connect](#manually-listen-or-connect). The same applies if your project uses Unity Lobby, Unity Relay, or [host migration](host-migration/host-migration.md). For the host migration case, refer to [Disable auto connect](host-migration/host-migration-requirements.md#disable-auto-connect).

To control when Unity creates the worlds as well as when they connect, disable bootstrapping entirely rather than only disabling auto connect. For more information, refer to [Customize the bootstrapping flow](client-server-worlds.md#customize-the-bootstrapping-flow).

> [!NOTE]
> In the Editor, the [PlayMode tool](testing/playmode-tool.md) allows you to override both the `AutoConnectAddress` and `AutoConnectPort` fields. However, when `AutoConnectPort` is set to 0, the PlayMode Tool's override functionality won't be used. The intent is then you need to manually trigger connection.

### Controlling the connection flow using `NetworkStreamRequest`

Instead of invoking and calling methods on the [NetworkStreamDriver](xref:Unity.Netcode.NetworkStreamDriver) you can instead create:

- A [NetworkStreamRequestConnect](xref:Unity.Netcode.NetworkStreamRequestConnect) singleton to request a connection to the desired server address/port.
- A [NetworkStreamRequestListen](xref:Unity.Netcode.NetworkStreamRequestListen) singleton to make the server start listening at the desired address/port.

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/network-connection.cs#NetworkStreamRequest)]

The request will be then consumed at runtime by the [NetworkStreamReceiveSystem](xref:Unity.Netcode.NetworkStreamReceiveSystem).

> [!NOTE]
> If you encounter runtime errors, open the PlayMode Tools window and re-enter Play Mode.
> If worlds exist, then bootstrapping (see above) is creating the worlds automatically.
> If the server world is already listening, and/or the client world already connecting, then auto-connection (see above) is enabled — which it is by default. You will therefore need to set `AutoConnectPort` to 0 in a custom bootstrap to support manual connection workflows.

### Network simulator

Unity Transport provides a [SimulatorUtility](testing/playmode-tool.md#emulate-client-network-conditions), which is available (and configurable) in the Unity Netcode package. Access it via **Multiplayer** > **PlayMode Tools** in the Editor.

We strongly recommend that you frequently test your gameplay with the simulator enabled, as it more closely resembles real-world conditions.

## Listening for client connection events

There is a `public NativeArray<NetcodeConnectionEvent>.ReadOnly ConnectionEventsForTick` collection (via the `NetworkStreamDriver` singleton), allowing you to iterate over (and thus react to) client connection events on the client and server.

These events only persist for a single `SimulationSystemGroup` tick, and are reset during `NetworkStreamConnectSystem` and `NetworkStreamListenSystem` respectively. If your system runs _after_ these aforementioned system's jobs execute, you'll receive notifications on the same tick that they were raised. However, if you query this collection _before_ this system's jobs execute, you'll be iterating over the previous tick's values.

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/network-connection.cs#ClientEvents)]

> [!NOTE]
> Because the server runs on a fixed delta-time, the `SimulationSystemGroup` may tick any number of times (including zero times) on each render frame.
> Because of this, `ConnectionEventsForTick` is only valid to be read in a system running inside the `SimulationSystemGroup`.
> For example, trying to access it outside the `SimulationSystemGroup` can lead to a) either **_only_** seeing events for the current tick (meaning you miss events for previous ticks) or b) receiving events multiple times, if the simulation doesn't tick on this render frame.
> Therefore, do not access `ConnectionEventsForTick` inside the `InitializationSystemGroup`, nor inside the `PresentationSystemGroup`, nor inside any `MonoBehaviour` Unity method (non-exhaustive list!).

### NetcodeConnectionEvents on the client

| Connection status | Invocation rules                                                                                                                                                                                                                                                                                                                            |
|-------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Unknown`         | Never raised.                                                                                                                                                                                                                                                                                                                               |
| `Connecting`      | Raised once for your own client, once the `NetworkStreamReceiveSystem` registers your `Connect` call (which may be one frame after you call `Connect`).                                                                                                                                                                                     |
| `Handshake`       | Raised once for your own client, once your client has entered the internal transport driver `Connected` state.<br/>_The client must now wait for Netcode's own automatic handshake process to complete (see `NetworkProtocolVersion` and `RequestProtocolVersionHandshake`), which typically takes only a few ticks (it's ping dependent)._ |
| `Approval`        | Raised once for your own client, but only when [Connection Approval](#connection-approval) is enabled. Appears after successfully handshaking with the server.<br/>_Therefore, note that enabling `Approval` will cause clients to take a few frames longer to connect to the server._                                                      |
| `Connected`       | Raised once for your own client, once the server sends you your `NetworkId`.                                                                                                                                                                                                                                                                |
| `Disconnected`    | Raised once for your own client, once you disconnect from/timeout from/are disconnected by the server. The `DisconnectReason` will be set.                                                                                                                                                                                                  |

> [!NOTE]
> Clients do **_not_** receive events for other clients. Any events raised in a client world will only be for its own client connection.

> [!NOTE]
> The `Handshake` and `Approval` steps can fail, and thus have a timeout of `ClientServerTickRate.HandshakeApprovalTimeoutMS` (default: 5000ms).

### NetcodeConnectionEvents on the server

| Connection Status | Invocation Rules                                                                                                                                                                                                                                                                                          |
|-------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Unknown`         | Never raised.                                                                                                                                                                                                                                                                                             |
| `Connecting`      | Never raised on the server, because the server doesn't know when a client begins to connect.                                                                                                                                                                                                              |
| `Handshake`       | Raised once for every client, and entered as soon as the server's listening driver accepts your transport connection. The server will be in this state until `NetworkProtocolVersion` information has been to be exchanged.<br/>Note: As of 1.3, handshaking is no longer instantaneous, and can timeout. |
| `Approval`        | Raised once for every client, but only when approval flow is enabled. Appears after netcode's internal handshaking process succeeds (i.e. on the tick the client would be considered `Connected`, if not requiring approval). See `NetworkStreamDriver.RequireConnectionApproval`.                        |
| `Connected`       | Raised once for every accepted client, on the frame the server accepts the connection (i.e. assigns said client a `NetworkId`, after `Handshake`, and after `Approval` (if enabled)).                                                                                                                     |
| `Disconnected`    | Raised once for every accepted client which then disconnects, on the frame we receive the disconnect event or state. The `DisconnectReason` will be set.                                                                                                                                                  |

> [!NOTE]
> The server does not raise any events when it successfully `Binds`, nor when it begins to `Listen`. Use existing APIs to query these statuses.

## Connection approval

You can optionally require connection approval for every client connection on the server. Approval should be used to validate connections attempting to connect with this server, for the purposes of player convenience (whitelists & blacklists, password protected servers etc) and validation (user must pass a secret token - received by the matchmaking response - to ensure that only matchmade players may join this server).

When connection approval is enabled, the following changes apply:
* Clients can only send `IApprovalRpcCommand` RPCs to the server for processing during the `Handshake` and `Approval` phases.
* All clients move from the `Handshake` state to the `Approval` state, rather than directly to `Connected`.
* The server must manually approve each connection by adding the `ConnectionApproved` component to its connection entity.
* The `NetworkId` is only assigned after connection approval succeeds. If approval is denied, the client is disconnected.
* The approval process has a timeout (see [ClientServerTickRate.HandshakeApprovalTimeoutMS](xref:Unity.Netcode.ClientServerTickRate.HandshakeApprovalTimeoutMS)), and therefore, may do so.

To reiterate: During the `Handshake` and `Approval` phases, a client may send multiple RPCs, as long as each is of the `IApprovalRpcCommand` RPC type. These RPC payloads can contain authentication tokens, player identities, or anything required to verify that the client is allowed to continue. To approve a connection, the server needs to add a `ConnectionApproved` component to the network connection entity and the connection flow will continue.

The `NetworkStreamDriver` has a `RequireConnectionApproval` field which must be set to true on both client and server for proper connection flow.

Enabling connection approval is done like this:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/network-connection.cs#ConnectionApproval)]

And connection approval handling could be set up like this:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/network-connection.cs#ConnectionApprovalHandling)]
