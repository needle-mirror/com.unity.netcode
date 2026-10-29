# Get started with GhostObjects

Build a multiplayer scene from an empty project, where every connected player controls a server-authoritative, client-predicted GameObject.

This page takes an empty Unity project to a running multiplayer scene. Each connected player owns a cube that they can move, rotate, scale, and make jump. The server simulates every cube authoritatively and the owning client predicts its own cube locally, so input feels immediate while the server keeps control of the outcome. All the scripts you need are on this page, so you don't need a sample or an existing project setup to follow it.

Use this page if you're new to GhostObjects and want a complete, working project to build on. It covers how to run the project as a host with a second player in Multiplayer Play Mode. It also covers how to spawn a networked object that only its owner can control, how to replicate state, and how to predict movement on the owning client.

For background on how GhostObjects work, refer to [Introduction to GhostObjects](ghostobject-intro.md). To replicate state in a project that's already set up, refer to [Replicate state over the network](ghostobject-replicate.md). To use GhostObjects alongside entity-based ghosts, refer to [Hybrid GhostObjects and entities in the same project](ghostobject-hybrid.md).

## Prerequisites

Before you start, complete the following:

1. Install Unity 6000.7 or later.
2. Create a project with the Universal 3D template.
3. Install the Input System package (`com.unity.inputsystem`). When Unity prompts you to change the active input handling, accept the change and let the Unity Editor restart.

Accepting the change sets **Active Input Handling** in your player settings to **Input System Package (New)**, which the `PlayerController` script later in this page depends on.

## Configure the player settings

Netcode requires the application to keep simulating when its window loses focus, which happens constantly when you test with several instances on one device.

To configure the player settings:

1. Go to **Edit** > **Project Settings** > **Player**. In the **Resolution and Presentation** section, enable **Run In Background**.
2. In the **Other Settings** section, confirm that **Active Input Handling** is **Input System Package (New)** or **Both**.

With **Run In Background** enabled, a window that loses focus keeps simulating instead of stalling. If you leave it disabled, Netcode logs an error during play and the connection times out.

## Add the scripts

This project uses three files: an assembly definition and two scripts. The assembly definition references the packages the scripts need.

Create a folder named `Assets/Scripts` and add each of the following files to it.

### Define the assembly

To create the assembly definition:

1. In the **Project** window, create an assembly definition asset in `Assets/Scripts` and name it `GhostObjectsSample`.
2. Open `Assets/Scripts/GhostObjectsSample.asmdef` in a text editor and replace its contents with the following:

```json
{
    "name": "GhostObjectsSample",
    "rootNamespace": "GhostObjectsSample",
    "references": [
        "Unity.NetCode",
        "Unity.Entities",
        "Unity.Collections",
        "Unity.Burst",
        "Unity.Mathematics",
        "Unity.Networking.Transport",
        "Unity.InputSystem"
    ],
    "includePlatforms": [],
    "excludePlatforms": [],
    "allowUnsafeCode": false,
    "overrideReferences": false,
    "precompiledReferences": [],
    "autoReferenced": true,
    "defineConstraints": [],
    "versionDefines": [],
    "noEngineReferences": false
}
```

The scripts in the following sections compile into this assembly.

### Spawn one player per connection

When you enter Play mode, Netcode starts a session automatically with the role set in **Play Mode Type**, as described in [Connect automatically in the Editor](ghostobject-connections.md#connect-automatically-in-the-editor). This script only has to react to connections.

Outside of predicted spawns, only the server instantiates ghosts, and clients receive matching copies over the network. The following script instantiates one cube per connection, assigns ownership of that cube to the connection, and destroys the cube when its owner disconnects.

To create the spawner:

1. In `Assets/Scripts`, create a C# script named `PlayerSpawner.cs`.
2. Replace the contents of the script with the following code:

[!code-cs[PlayerSpawner](../../Tests/Editor/DocCodeSamples/ghostobject-get-started.cs#PlayerSpawner)]

Netcode enables ghost replication for each connection automatically, so a client receives the ghosts as soon as it connects.

### Move, rotate, and scale the player

The behavior on the cube is a `GhostBehaviour`. `PredictionGatherInput` runs on the owning client and captures a `PlayerInput`. Netcode sends that input to the server automatically, because the prefab has an owner. `PredictionUpdate` runs inside the prediction loop, on the server and on the owning client, and applies movement, rotation, and scale to the transform, which Netcode replicates and rolls back for you.

The controller also keeps the vertical speed of its jump in a `GhostField<float>`, to show how to replicate state that isn't part of the transform. Prediction rolls the value back and replays it with the transform, and every client receives it.

To create the player controller:

1. In `Assets/Scripts`, create a C# script named `PlayerController.cs`.
2. Replace the contents of the script with the following code:

   [!code-cs[PlayerController](../../Tests/Editor/DocCodeSamples/ghostobject-get-started.cs#PlayerController)]

3. Save the scripts and wait for the Editor to recompile.

`PlayerController` reads input through `Keyboard.current`, which comes from the [Input System package](https://docs.unity3d.com/Packages/com.unity.inputsystem@latest).

`PlayerController` holds its input in a `GhostInput<PlayerInput>`. The input type must be a struct that implements `IInputComponentData`. `PredictionGatherInput` starts from the empty input that the optional `PrepareToCapture` returns, fills it with the keys held this frame, and hands it over with `Capture`. Netcode doesn't reset the input between frames, so capture from a fresh input, either `PrepareToCapture()` or `new PlayerInput()`. Capturing from `GetForCurrentTick()` or a stored input counts `InputEvent` presses twice. `PredictionUpdate` reads the input for the tick it simulates with `GetForCurrentTick`.

The jump is an `InputEvent` rather than a `bool`, because a key press lasts a single frame. `PredictionGatherInput` runs every frame, but a tick doesn't, so a `bool` set on one frame can be replaced by the next frame's capture before a tick reads it, or be lost on its way to the server. `InputEvent` counts presses, so each press reaches exactly one tick on the server. Use `InputEvent` for any one-off action, such as jumping or firing, and check it with `IsSet`.

## Create the player prefab

To create the player prefab:

1. In the main menu, go to **GameObject** > **3D Object** > **Cube**, and rename the cube `Player`.
2. In the **Inspector** window, select **Add Component** and add the **Player Controller** component.
3. Drag `Player` from the **Hierarchy** window into `Assets/Prefabs` in the **Project** window, and then delete the instance from the scene.
4. In the **Project** window, select the `Player` prefab. Select the prefab asset, not the cube in the scene.
5. In the **Inspector** window, select **Add Component** > **Multiplayer** > **Ghost Object** to add the GhostObject component to the prefab.
6. In the GhostObject component, enable **Has Owner**.
7. In the **Prediction and Interpolation** section, enable **Enable Prediction**, and then set **Predict** to **Only on Owner**.
8. In the **Player Controller** component, adjust the movement, rotation, scale, and jump values if you want to.

You now have a prefab that Netcode can replicate, and that only its owner can drive. **Only on Owner** means the owning client predicts the cube while every other client interpolates it. If a cube doesn't respond to input later, or the wrong cube moves, check these two settings first. For more information about ghost modes, refer to [Synchronization with ghosts](../ghosts.md).

## Set up the scene

The scene needs the spawner, and the spawner needs a reference to the player prefab.

To set up the scene:

1. Open or create a scene, for example `Assets/Scenes/Main.unity`, and keep its default camera and directional light.
2. Create an empty GameObject at the world origin and rename it `PlayerSpawner`.
3. Add the **Player Spawner** script as a component to `PlayerSpawner`.
4. In the **Inspector** window, set **Player Prefab** on the **Player Spawner** component to the `Player` prefab.
5. Save the scene, and then add it as the first scene in your build profile.

Keep the spawner and its prefab reference in this scene, so that the player prefab loads with the scene. If the host's own cube doesn't appear when you test the project, confirm that you assigned **Player Prefab**.

## Test the project in Multiplayer Play Mode

If you enter Play mode now, a host starts, which is similar to a single-player game. To test a connection, run the host and each client in separate instances. Multiplayer Play Mode creates that second instance as a virtual player Editor.

To test the project:

1. Install the [Multiplayer Play Mode](https://docs.unity3d.com/Packages/com.unity.multiplayer.playmode@latest) package.
2. Go to **Window** > **Multiplayer** > **Multiplayer Play Mode**, and activate **Player 2**.
3. Enter Play mode. The host listens on port `7979`, and **Player 2** connects to it automatically.
4. Press **W**, **A**, **S**, and **D**, or the arrow keys, to move a cube.
5. Press **Q** and **E** to rotate the cube.
6. Press **R** and **F** to scale the cube.
7. Press **Space** to jump.

Each instance spawns its own cube. The owning client predicts your input locally and the host applies it authoritatively. The other instance sees your cube move, rotate, and scale through replication, and you can't drive a cube you don't own. If nothing connects, confirm that a second instance is running, because a single Editor instance can't complete a connection to a host.

To connect from a build or another device, add a connection menu, as described in [Manage connections](ghostobject-connections.md) and shown in the connection sample in the `Assets/GameObjectSample/0_Basics/4_Connection` folder of the Netcode samples project.

## Additional resources

- [Introduction to GhostObjects](ghostobject-intro.md)
- [Replicate state over the network](ghostobject-replicate.md)
- [Client-hosted](../client-hosted.md)
- [Synchronization with ghosts](../ghosts.md)
- [Prediction](../prediction.md)
