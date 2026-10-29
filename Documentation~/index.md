# Unity Netcode 

Unity Netcode (formerly "Netcode for Entities") is Unity's networking SDK that provides a foundation for creating multiplayer applications using both GameObject/Monobehaviour and Entities  workflows. Built on top of Unity’s entity component system (ECS) with a server authoritative architecture and client prediction.

Refer to the [Unity Netcode Samples](https://github.com/Unity-Technologies/EntityComponentSystemSamples/tree/master/NetcodeSamples) for introductory step-by-step samples, material, and some more advanced demos.

![](images/entities-splash-image.png)

## Requirements

Unity Netcode requires Unity version 6.7.

Install Unity Netcode via the Package Manager in the Unity Editor:

1. Navigate to **Window** > **Package Management** > **Package Manager**.
2. Click the plus icon in the top-left of the **Package Manager** window and select **Install package by technical name...** from the drop-down menu.
3. Enter `com.unity.netcode` into the **Technical name** field and click **Install**.

### Dependencies

UnityNetcode depends on [Unity Transport](https://docs.unity3d.com/Packages/com.unity.transport@latest) and [Unity Entities](https://docs.unity3d.com/Packages/com.unity.entities@latest), which are both installed with the Editor by default.

## Always looking for your feedback and providing support

The Unity Netcode team is always looking for feedback, suggestions, and improvements. To give feedback on this package or get support, please post to in the [Unity Netcode Discussions forum](https://discussions.unity.com/c/multiplayer-and-networking/netcode-for-entities/156/none).

> [!NOTE]
> Unity Netcode specific bugs should always be reported via the Editor (**Help > Report a Bug...**), and please link to related threads (and the bug incident number, if available), especially if cross-posting the same issue to both.
