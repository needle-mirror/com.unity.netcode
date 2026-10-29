# Networked cube

Make sure your project meets the [Unity Netcode requirements](index.md#requirements) before starting your adventure (of creating a simple client-server based simulation).

This tutorial briefly introduces the most common concepts involved in making client-server based games.

## Creating an initial scene

To begin, set up a way to share data between the client and the server. This separation is achieved in Unity Netcode by creating [a different World](client-server-worlds.md) for the server and each client (via the [Entities Package](https://docs.unity3d.com/Packages/com.unity.entities@latest)). To share data between the server and the client:

1. Right-click within the __Hierarchy__ window in the Unity Editor.
2. Select __New Subscene__ > __Empty Scene...__
3. Name the new scene "SharedData".

![](images/create_subscene.png)

<p>

Once this is set up, spawn a plane in both the client and the server world. To do this, right click the __SharedData__ subscene and select __3D Object__ > __Plane__ which then creates a plane nested under __SharedData__.

![Scene with a plane](images/initial-scene.png)<br/>_Scene with a plane_

If you select __Play__, then select __Window__ > __Entities__ > __Hierarchy__, you can see two worlds (ClientWorld and ServerWorld), each with the SharedData scene with the plane that you just created.

![Hierarcy View](images/hierarchy-view.png)<br/>_Hierarchy View_

## Establish a connection

To enable communication between the client and server, you need to establish a [connection](network-connection.md). In Unity Netcode, the simplest way of achieving this is to use the auto-connect feature, which is enabled by default (`AutoConnectPort` defaults to 7979). To use your own port, inherit from the `ClientServerBootstrap` and set the `AutoConnectPort` to your chosen port.

Create a file called *Game.cs* in your __Assets__ folder and add the following code to the file:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#EstablishConnection)]

By default, there's a strict [network protocol check](network-protocol-checks.md) during the connection handshake. One value checked is the combined hash of all the serializers in the project. In a project with test assemblies with netcode inside and similar non-gameplay assemblies, a built player might not have the same data as the Editor. Therefore this check needs to be disabled, which can be done via the `RpcCollection.DynamicAssemblyList`. To be able to connect a standalone build to a client running in the Editor at the end of this tutorial, add the following system to your *Game.cs* file:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#DynamicAssemblyList)]


## Ghost snapshot replication and going in-game

Netcode marks a connection as `InGame` (by adding the `NetworkStreamInGame` component) automatically on both the client and the server. When a connection is marked with `InGame` it tells the simulation it's ready to start [synchronizing](synchronization.md) state. 

This can be changed via the `NetcodeConfig.AutomaticStateReplication` option and then the `NetworkStreamInGame` component needs to be added manually. When not `InGame`, the only way to communicate is via RPCs, which you can use to establish agreement between the client and server when they are ready to go `InGame`. This is mostly necessary when the `NetcodeConfig.GhostPrefabLoadingTimeout` is set to `0` and any missing ghost prefab on the client side will result in a fatal error.

## Create a ghost prefab

To synchronize something across a client/server setup, you need to create a definition of the networked object, called a **ghost**.

To create a ghost prefab:

1. Create a cube in the scene by right-clicking on the scene, then selecting __3D Object__ > __Cube__.
2. Select the __Cube GameObject__ under the __Scene__ and drag it into the Project’s __Asset__ folder. This creates a prefab of the cube.
3. After creating the prefab, you can delete the cube from the scene, but __do not__ delete the prefab.

![Create a cube prefab](images/cube-prefab.png)<br/>_Create a cube prefab_

To identify and synchronize the cube prefab inside Unity Netcode, you need to create an `IComponent` and author it. To do so, create a new file called *CubeAuthoring.cs* and enter the following:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#CubeAuthoring)]

Once you create this component, add it to the `Cube.prefab`. Then, in the Inspector, add the __Ghost Authoring Component__ to the prefab.

When you do this, Unity will automatically serialize the Translation and Rotation components.

Before you can move the cube around, you must change some settings in the newly added __Ghost Authoring Component__:

1. Check the __Has Owner__ box. This automatically adds and checks a new property called _Support Auto Command Target_ (more on this later).
2. Change the __Default Ghost Mode to Owner Predicted__. You need to set the __NetworkId__ member of the __Ghost Owner Component__ in your code (more on this later). This makes sure that you predict your own movement.

![The Ghost Authoring component](images/ghost-config.png)<br/>_The Ghost Authoring component_


## Create a spawner

To tell Unity Netcode which ghosts to use, you need to reference the prefabs from the subscene. First, create a new component for the spawner: create a file called _CubeSpawnerAuthoring.cs_ and add the following code:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#CubeSpawner)]

1. Right-click on SharedData and select __Create Empty__.
2. Rename it to __Spawner__, then add a __CubeSpawner__.
3. Because both the client and the server need to know about these ghosts, add it to the __SharedData Subscene__.
4. In the Inspector, drag the cube prefab to the cube field of the spawner.

![Ghost Spawner settings](images/ghost-spawner.png)<br/>_Ghost Spawner settings_

## Spawning our prefab

To spawn the prefab, the server needs to react to new connections. Because connections are placed in game automatically once they have a `NetworkId`, the server can spawn a cube for a new connection right away, without waiting for a message from the client.

Create a file called *InitializeConnection.cs* in your __Assets__ folder. It contains:
- A `ConnectionInitialized` tag component, which the server adds to a connection once its cube has been spawned, so that each connection is only initialized once.
- An `InitializeConnectionServerSystem` that runs on the server only, and only once the `CubeSpawner` component data is loaded (using [`SystemState.RequireForUpdate`](https://docs.unity3d.com/Packages/com.unity.entities@1.0/api/Unity.Entities.SystemState.RequireForUpdate.html)).

In its `OnUpdate` method, the system:
- Gets the prefab to spawn.
  - As an added example, gets the name of the prefab being spawned to add to the log message.
- For each connection that has a `NetworkId` and `NetworkStreamInGame`, but not yet `ConnectionInitialized`:
  - Tags the connection with `ConnectionInitialized`.
  - Instantiates an instance of the prefab, and sets its `GhostOwner.NetworkId` value to the `NetworkId` of the connection.
  - Adds the newly instantiated instance to the connection's `LinkedEntityGroup` so that the entity is destroyed when the client disconnects.

Add the following code to *InitializeConnection.cs*:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#InitializeConnection)]

If you press __Play__ now, you should see the replicated cube in the Game view and the Entity Hierarchy view.

![Replicated cube](images/replicated-cube.png)<br/>_Replicated cube_

## Moving the cube

Because you used the _Support Auto Command Target_ feature when you set up the ghost component, you can take advantage of the `IInputComponentData` struct for storing input data. This struct dictates what you will be serializing and deserializing as the input data. You also need to create a system that fills in input data.

Create a script called *CubeInputAuthoring.cs* and add the following code:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#MovingCube)]

Add the `CubeInputAuthoring` component to your cube prefab, and then finally, create a system that can read the `CubeInput` and move the player.

Create a new file script called `CubeMovementSystem.cs` and add the following code:

[!code-cs[blobs](../Tests/Editor/DocCodeSamples/networked-cube.cs#CubeMovementSystem)]

## Test the code

Now you have set up your code, open __Multiplayer__ > __PlayMode Tools__ and set the __PlayMode Type__ to __Client & Server__. Enter Play Mode, and the cube spawns. Press the __Arrow__ keys to move the cube around.

## Build standalone build and connect an Editor-based client

Now that you have the server-client instance running in the Editor, you might want to see what it would be like to test connecting another client. To do this follow these steps:

- Verify that your __Project Settings__ > __Entities__ > __Build__ > __Netcode Client Target__ is set to *ClientAndServer*.
- Make a development build and run that standalone build.
- Select the __Multiplayer__ menu bar option and select the Editor __PlayMode Tools__ window.
  - Set the **PlayMode Type** to: Client
  - Set the **Auto Connect Port** to: 7979
  - Optionally, you can dock or close this window at this point.
- Enter Play Mode

You should now see on your server-client standalone build the Editor-based client's cube and be able to see both cubes move around!
