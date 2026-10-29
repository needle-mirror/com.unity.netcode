#if NETCODE_GAMEOBJECT_PHYSICS2D_EXPERIMENTAL && NETCODE_MODULE_PHYSICSCORE2D
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;
using Unity.Netcode.NetcodeTime;
using Unity.U2D.Physics;
using UnityEngine;
using UnityEngine.TestTools;
using Assert = NUnit.Framework.Assert;

namespace Unity.Netcode.Tests
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(PredictedFixedStepSimulationSystemGroup))]
    [UpdateAfter(typeof(GameObjectPhysicsCore2DSimulateSystem))]
    internal partial class AfterSimulateCore2DFixedPredictionCallbackSystem : BaseCallbackSystem
    {
    }

    // PhysicsCore2D bodies are created from code, so this stands in for the gameplay code that owns the ghost's
    // body: a unit box created in the netcode-managed world for the ghost's netcode world, handed to the prefab's
    // GhostPhysicsCore2DBody. Per-world isolation comes from GhostPhysicsCore2DWorlds, no scenes needed.
    internal partial class PhysicsCore2DTestBody : GhostBehaviour
    {
        public PhysicsBody Body { get; private set; }

        public override void OnGhostSpawn()
        {
            var physicsWorld = GhostPhysicsCore2DWorlds.GetOrCreateWorld(Ghost.World);
            transform.GetPositionAndRotation(out var position, out var rotation);
            var bodyDefinition = PhysicsBodyDefinition.defaultDefinition;
            bodyDefinition.type = PhysicsBody.BodyType.Dynamic;
            bodyDefinition.position = position;
            bodyDefinition.rotation = PhysicsRotate.FromRadians(PhysicsMath.ToRotation2D(rotation));
            Body = physicsWorld.CreateBody(bodyDefinition);
            Body.CreateShape(PolygonGeometry.CreateBox(Vector2.one));
            GetComponent<GhostPhysicsCore2DBody>().AttachBody(Body);
        }

        public override void OnGhostDespawn() => Release();

        public override void OnDestroy()
        {
            Release();
            base.OnDestroy();
        }

        void Release()
        {
            if (Body.isValid)
            {
                GetComponent<GhostPhysicsCore2DBody>().DetachBody();
                Body.Destroy();
            }
            Body = default;
        }
    }

    [DisableSingleWorldHostTest]
    internal class PhysicsCore2DTests
    {
        PredictionCallbackHelper m_Prefab;
        PredictionCallbackHelper m_UnregisteredPrefab;

        NetCodeTestWorld TestWorld;

        // The default (quantized) variants are used, so client and server agree to quantization precision (1mm at
        // Quantization=1000) plus one step of solver drift.
        const float k_PositionEpsilon = 0.01f;
        const float k_VelocityEpsilon = 0.25f;

        const float k_TickDt = 1f / 60f;

        [SetUp]
        public async Task TestSetup()
        {
            // NetCodeTestWorld's constructor ignores the test when the single-world-host override is on,
            // via the [DisableSingleWorldHostTest] attribute on this class.
            TestWorld = new NetCodeTestWorld();
            await TestWorld.SetupGameObjectTest(userSystems: new[]
            {
                typeof(AfterSimulateCore2DFixedPredictionCallbackSystem),
            });

            PredictionCallbackHelper SetupPrefab(string name)
            {
                var prefab = GhostObjectUtils.CreatePredictionCallbackHelperPrefab(name, autoRegister: false);
                prefab.gameObject.AddComponent<GhostPhysicsCore2DBody>();
                prefab.gameObject.AddComponent<PhysicsCore2DTestBody>();
                return prefab;
            }

            m_Prefab = SetupPrefab("PhysicsCore2DTest");
            Netcode.RegisterPrefab(m_Prefab.gameObject);
            m_UnregisteredPrefab = SetupPrefab("PhysicsCore2DTest2");
        }

        [TearDown]
        public async Task Teardown()
        {
            if (TestWorld != null)
            {
                await TestWorld.DisposeAsync();
            }
            TestWorld = null;
        }

        static PhysicsBody CoreBodyOf(PredictionCallbackHelper helper) => helper.GetComponent<PhysicsCore2DTestBody>().Body;

        // A floor whose top surface sits at floorTopY, in the server's and the client's netcode-managed world.
        void SetupFloors(float floorTopY)
        {
            foreach (var netcodeWorld in new[] { (World)TestWorld.ServerWorld, TestWorld.ClientWorlds[0] })
            {
                var physicsWorld = GhostPhysicsCore2DWorlds.GetOrCreateWorld(netcodeWorld);
                var bodyDefinition = PhysicsBodyDefinition.defaultDefinition;
                bodyDefinition.type = PhysicsBody.BodyType.Static;
                bodyDefinition.position = new Vector2(0f, floorTopY - 0.5f);
                var floor = physicsWorld.CreateBody(bodyDefinition);
                floor.CreateShape(PolygonGeometry.CreateBox(new Vector2(50f, 1f)));
            }
        }

        [Test(Description = "Drops a small stack of predicted PhysicsCore2D boxes onto a floor, in one PhysicsWorld per netcode world, and checks the client's resimulated result settles onto the server's.")]
        [DisableSingleWorldHostTest]
        public async Task PhysicsCore2D_PredictedFall_ClientMatchesServer()
        {
            const int objCount = 4;

            SetupFloors(-9.5f);

            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt, maxSteps: 100);

            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(0));
            Assert.That(PredictionCallbackHelper.ServerInstances.Count, Is.EqualTo(0));

            for (int i = 0; i < objCount; i++)
            {
                // A loose stack over the floor, with a slight stagger so boxes topple and collide.
                GameObject.Instantiate(m_Prefab, new Vector3(0.05f * i, -8f + 1.5f * i, 0f), Quaternion.identity);
            }

            await TestWorld.TickMultipleAsync(25, dt: k_TickDt);
            Assert.That(PredictionCallbackHelper.ClientInstances.Count, Is.EqualTo(objCount));

            // Enough ticks for the stack to fall, collide and settle on both timelines.
            await TestWorld.TickMultipleAsync(6 * 60, dt: k_TickDt);

            for (int i = 0; i < objCount; i++)
            {
                var serverObject = PredictionCallbackHelper.ServerInstances[i];
                var clientObject = PredictionCallbackHelper.ClientInstances[i];

                var serverBody = CoreBodyOf(serverObject);
                var clientBody = CoreBodyOf(clientObject);

                // The boxes actually simulated: each fell below its own spawn height down onto the stack.
                Assert.Less(serverObject.transform.position.y, -8f + 1.5f * i - 0.4f, $"server box {i} never fell, is PhysicsCore2D stepping at all?");
                Assert.Less(((Vector2)serverBody.linearVelocity).magnitude, k_VelocityEpsilon, $"server box {i} hasn't settled");

                var serverPos = serverObject.transform.position;
                var clientPos = clientObject.transform.position;
                Assert.AreEqual(serverPos.x, clientPos.x, k_PositionEpsilon, $"box {i} x position diverged");
                Assert.AreEqual(serverPos.y, clientPos.y, k_PositionEpsilon, $"box {i} y position diverged");
                Assert.Less(((Vector2)serverBody.linearVelocity - clientBody.linearVelocity).magnitude, k_VelocityEpsilon, $"box {i} velocity diverged");
                Assert.AreEqual(serverBody.type, clientBody.type, $"box {i} body type diverged");
            }
        }

        [Test(Description = "Make sure a user can change the position of a body's GameObject server side while in the editor in the scene view")]
        [DisableSingleWorldHostTest]
        public async Task GameObjectCanBeChanged_OutsidePrediction()
        {
            // Floor top at -0.5, so a unit box spawned at y=0 starts exactly resting on it.
            SetupFloors(-0.5f);

            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            var initialPos = new Vector3(5f, 0f, 0f);
            var serverObject = GameObject.Instantiate(m_Prefab, initialPos, Quaternion.identity);
            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);
            var clientObject = PredictionCallbackHelper.ClientInstances[0];

            await TestWorld.TickMultipleAsync(20, dt: k_TickDt); // let it stabilize

            Assert.Less((initialPos - serverObject.transform.position).magnitude, 0.001f, $"server box didn't rest at its spawn, it's at {serverObject.transform.position:F6}");
            Assert.Less((initialPos - clientObject.transform.position).magnitude, k_PositionEpsilon, $"client box didn't rest at its spawn, it's at {clientObject.transform.position:F6}");

            var newPos = new Vector3(10f, 0f, 0f);
            serverObject.transform.position = newPos;
            await TestWorld.TickAsync(dt: k_TickDt);
            Assert.Less((newPos - serverObject.transform.position).magnitude, 0.001f, $"new pos was {newPos}, but server was at {serverObject.transform.position:F6}");
            await TestWorld.TickMultipleAsync(4, dt: k_TickDt);
            Assert.Less((newPos - serverObject.transform.position).magnitude, 0.001f, $"after a few ticks, new pos was {newPos}, but server was at {serverObject.transform.position:F6}");
            Assert.Less((newPos - clientObject.transform.position).magnitude, k_PositionEpsilon, $"after a few ticks, new pos was {newPos}, but client was at {clientObject.transform.position:F6}");
            await TestWorld.TickMultipleAsync(10, dt: k_TickDt);
            Assert.Less((newPos - serverObject.transform.position).magnitude, 0.001f, $"after stabilization ticks, new pos was {newPos}, but server was at {serverObject.transform.position:F6}");
            Assert.Less((newPos - clientObject.transform.position).magnitude, k_PositionEpsilon, $"after stabilization ticks, new pos was {newPos}, but client was at {clientObject.transform.position:F6}");
        }

        [Test(Description = "Make sure a gameplay driven kinematic body type isn't messed with by netcode")]
        [DisableSingleWorldHostTest]
        public async Task BodyTypeTest()
        {
            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            await TestWorld.TickAsync(dt: k_TickDt);

            var serverObject = GameObject.Instantiate(m_Prefab);

            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);

            var clientObject = PredictionCallbackHelper.ClientInstances[0];

            var tickToSetBodyType = TestWorld.GetNetworkTime(TestWorld.ClientWorlds[0]).ServerTick;
            tickToSetBodyType.Add(10);
            var bodyTypeToSet = PhysicsBody.BodyType.Kinematic;
            var frozenPositions = new Dictionary<GameObject, Vector3>();
            void UpdateBodyType(GameObject gameObject)
            {
                var ghost = gameObject.GetComponent<GhostObject>();
                if (ghost.NetworkTime.ServerTick.TickIndexForValidTick == tickToSetBodyType.TickIndexForValidTick)
                {
                    var body = gameObject.GetComponent<PhysicsCore2DTestBody>().Body;
                    body.type = bodyTypeToSet;
                    if (bodyTypeToSet == PhysicsBody.BodyType.Kinematic)
                    {
                        // Unlike PhysX, a Box2D kinematic body still integrates its velocity, so freezing means zeroing it too.
                        body.linearVelocity = Vector2.zero;
                        body.angularVelocity = 0f;
                    }
                    frozenPositions[gameObject] = gameObject.transform.position;
                }
            }

            serverObject.OnPredictionEvent += UpdateBodyType;
            clientObject.OnPredictionEvent += UpdateBodyType;

            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);

            // make sure nothing happened yet
            Assert.That(CoreBodyOf(serverObject).type, Is.EqualTo(PhysicsBody.BodyType.Dynamic));
            Assert.That(CoreBodyOf(clientObject).type, Is.EqualTo(PhysicsBody.BodyType.Dynamic));

            await TestWorld.TickMultipleAsync(10, dt: k_TickDt);
            Assert.That(CoreBodyOf(serverObject).type, Is.EqualTo(PhysicsBody.BodyType.Kinematic));
            Assert.That(CoreBodyOf(clientObject).type, Is.EqualTo(PhysicsBody.BodyType.Kinematic));

            await TestWorld.TickMultipleAsync(30, dt: k_TickDt);
            // frozen at the position it had when the gameplay code froze it
            Assert.Less((frozenPositions[serverObject.gameObject] - serverObject.transform.position).magnitude, 0.001f, "server box moved while kinematic");
            Assert.Less((frozenPositions[clientObject.gameObject] - clientObject.transform.position).magnitude, k_PositionEpsilon, "client box moved while kinematic");
            Assert.That(CoreBodyOf(serverObject).type, Is.EqualTo(PhysicsBody.BodyType.Kinematic));
            Assert.That(CoreBodyOf(clientObject).type, Is.EqualTo(PhysicsBody.BodyType.Kinematic));

            bodyTypeToSet = PhysicsBody.BodyType.Dynamic;
            tickToSetBodyType = TestWorld.GetNetworkTime(TestWorld.ClientWorlds[0]).ServerTick;
            tickToSetBodyType.Add(10);

            // A second of fall time after the unfreeze tick, so the travelled distance is unambiguous.
            await TestWorld.TickMultipleAsync(70, dt: k_TickDt);

            Assert.Less(serverObject.transform.position.y, frozenPositions[serverObject.gameObject].y - 0.5f, $"server box didn't fall after unfreezing, it's at {serverObject.transform.position:F6}");
            Assert.Less(clientObject.transform.position.y, frozenPositions[clientObject.gameObject].y - 0.5f, $"client box didn't fall after unfreezing, it's at {clientObject.transform.position:F6}");
            Assert.That(CoreBodyOf(serverObject).type, Is.EqualTo(PhysicsBody.BodyType.Dynamic));
            Assert.That(CoreBodyOf(clientObject).type, Is.EqualTo(PhysicsBody.BodyType.Dynamic));

            serverObject.OnPredictionEvent -= UpdateBodyType;
            clientObject.OnPredictionEvent -= UpdateBodyType;
        }

        [Test(Description = "Two boxes drop, rest on each other and fall asleep on server and client")]
        [DisableSingleWorldHostTest]
        public async Task SleepTest()
        {
            SetupFloors(0f);

            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            await TestWorld.TickAsync(dt: k_TickDt);

            var firstBoxPos = Vector3.up * 0.7f;
            var secondBoxPos = Vector3.up * 2f;
            var serverObjectBelow = GameObject.Instantiate(m_Prefab, firstBoxPos, Quaternion.identity);
            var serverObjectAbove = GameObject.Instantiate(m_Prefab, secondBoxPos, Quaternion.identity);

            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);

            var clientObjectBelow = PredictionCallbackHelper.ClientInstances[0];
            var clientObjectAbove = PredictionCallbackHelper.ClientInstances[1];

            // Settle duration isn't cross-machine deterministic, so tick on condition rather than a fixed count.
            var settleTicks = 0;
            const int maxSettleTicks = 1200;
            while (!(!CoreBodyOf(serverObjectBelow).awake && !CoreBodyOf(serverObjectAbove).awake && !CoreBodyOf(clientObjectBelow).awake && !CoreBodyOf(clientObjectAbove).awake))
            {
                Assert.That(settleTicks++, Is.LessThan(maxSettleTicks), "boxes never fell asleep");
                await TestWorld.TickAsync(dt: k_TickDt);
            }

            Assert.That(serverObjectBelow.transform.position, Is.Not.EqualTo(firstBoxPos), "sanity check failed, first box should have moved");
            Assert.That(serverObjectAbove.transform.position, Is.Not.EqualTo(secondBoxPos), "sanity check failed, second box should have moved");

            var oldServerBelowPos = serverObjectBelow.transform.position;
            var oldServerAbovePos = serverObjectAbove.transform.position;
            var oldBelowPos = clientObjectBelow.transform.position;
            var oldAbovePos = clientObjectAbove.transform.position;

            await TestWorld.TickMultipleAsync(120, dt: k_TickDt);
            Assert.That(oldAbovePos, Is.EqualTo(clientObjectAbove.transform.position), $"Ghost {nameof(clientObjectAbove)} is still moving. Old: {oldAbovePos:F16} new: {clientObjectAbove.transform.position:F16}");
            Assert.That(oldBelowPos, Is.EqualTo(clientObjectBelow.transform.position), $"Ghost {nameof(clientObjectBelow)} is still moving. Old: {oldBelowPos:F16} new: {clientObjectBelow.transform.position:F16}");
            Assert.That(oldServerBelowPos, Is.EqualTo(serverObjectBelow.transform.position), $"Ghost {nameof(serverObjectBelow)} is still moving. Old: {oldServerBelowPos:F16} new: {serverObjectBelow.transform.position:F16}");
            Assert.That(oldServerAbovePos, Is.EqualTo(serverObjectAbove.transform.position), $"Ghost {nameof(serverObjectAbove)} is still moving. Old: {oldServerAbovePos:F16} new: {serverObjectAbove.transform.position:F16}");

            Assert.That(CoreBodyOf(serverObjectBelow).awake, Is.False, $"ghost {nameof(serverObjectBelow)} is not sleeping after being still");
            Assert.That(CoreBodyOf(serverObjectAbove).awake, Is.False, $"ghost {nameof(serverObjectAbove)} is not sleeping after being still");
            Assert.That(CoreBodyOf(clientObjectAbove).awake, Is.False, $"ghost {nameof(clientObjectAbove)} is not sleeping after being still");
            Assert.That(CoreBodyOf(clientObjectBelow).awake, Is.False, $"ghost {nameof(clientObjectBelow)} is not sleeping after being still");
        }

        [Test]
        [DisableSingleWorldHostTest]
        public async Task PartialTick_AppliesKinematicCorrectly()
        {
            m_UnregisteredPrefab.GetComponent<GhostObject>().MaxSendRate = 30; // makes sure there's going to be partial snapshots
            Netcode.RegisterPrefab(m_UnregisteredPrefab.gameObject);
            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            await TestWorld.TickAsync(dt: k_TickDt);

            var server = GameObject.Instantiate(m_Prefab);
            var serverLowRate = GameObject.Instantiate(m_UnregisteredPrefab);

            var updateCount = new Dictionary<PredictionCallbackHelper, int>();
            void ValidateBodyType(GameObject o)
            {
                updateCount[o.GetComponent<PredictionCallbackHelper>()]++;
                Assert.That(o.GetComponent<PhysicsCore2DTestBody>().Body.type, Is.Not.EqualTo(PhysicsBody.BodyType.Kinematic), "the body should not be frozen to kinematic while we're simulating");
            }

            foreach (var serverInstance in PredictionCallbackHelper.ServerInstances)
            {
                serverInstance.OnFixedPredictionEvent += ValidateBodyType;
                updateCount[serverInstance] = 0;
            }

            await TestWorld.TickMultipleAsync(6, dt: k_TickDt);

            PredictionCallbackHelper client = null;
            PredictionCallbackHelper clientLowRate = null;
            foreach (var clientInstance in PredictionCallbackHelper.ClientInstances)
            {
                clientInstance.OnFixedPredictionEvent += ValidateBodyType;
                if (clientInstance.Ghost.GhostId == server.Ghost.GhostId)
                    client = clientInstance;
                else if (clientInstance.Ghost.GhostId == serverLowRate.Ghost.GhostId)
                    clientLowRate = clientInstance;
                updateCount[clientInstance] = 0;
            }

            TestWorld.ClientWorlds[0].GetExistingSystemManaged<AfterSimulateCore2DFixedPredictionCallbackSystem>().OnUpdateCallback += world =>
            {
                var em = world.EntityManager;
                using var query = em.CreateEntityQuery(typeof(GhostInstance), typeof(GhostPhysicsCore2DBodyTracker));
                using var entities = query.ToEntityArray(Allocator.Temp);
                foreach (var ent in entities)
                {
                    var body = em.GetComponentData<GhostPhysicsCore2DBodyTracker>(ent).Body;
                    if (!body.isValid)
                        continue;
                    var isKinematic = body.type == PhysicsBody.BodyType.Kinematic;
                    Assert.AreNotEqual(em.IsComponentEnabled<Simulate>(ent), isKinematic, "a simulated ghost should be dynamic and a non-simulated one frozen to kinematic");
                }
            };

            await TestWorld.TickMultipleAsync(10, dt: k_TickDt);

            Assert.That(updateCount[clientLowRate], Is.LessThan(updateCount[client]), "sanity check failed, low rate didn't run as expected");
            Assert.That(updateCount[clientLowRate], Is.GreaterThan(0), "sanity check failed, low rate didn't run as expected");
            Assert.That(updateCount[client], Is.GreaterThan(0), "sanity check failed, client at normal rate didn't run as expected");
        }

        [Test(Description = "Each netcode world gets its own PhysicsWorld, and WorldCreated reports each one once")]
        [DisableSingleWorldHostTest]
        public async Task EachNetcodeWorld_GetsItsOwnPhysicsWorld()
        {
            var createdWorlds = new List<PhysicsWorld>();
            void OnWorldCreated(PhysicsWorld world) => createdWorlds.Add(world);
            GhostPhysicsCore2DWorlds.WorldCreated += OnWorldCreated;
            try
            {
                await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
                var serverObject = GameObject.Instantiate(m_Prefab);
                await TestWorld.TickMultipleAsync(5, dt: k_TickDt);
                var clientObject = PredictionCallbackHelper.ClientInstances[0];

                Assert.IsTrue(GhostPhysicsCore2DWorlds.TryGetWorld(TestWorld.ServerWorld, out var serverPhysicsWorld));
                Assert.IsTrue(GhostPhysicsCore2DWorlds.TryGetWorld(TestWorld.ClientWorlds[0], out var clientPhysicsWorld));
                Assert.AreNotEqual(serverPhysicsWorld, clientPhysicsWorld, "client and server share a physics world");
                Assert.AreEqual(serverPhysicsWorld, CoreBodyOf(serverObject).world, "server body isn't in the server's physics world");
                Assert.AreEqual(clientPhysicsWorld, CoreBodyOf(clientObject).world, "client body isn't in the client's physics world");

                Assert.That(createdWorlds.Count, Is.EqualTo(2), "WorldCreated should fire once per netcode world");
                Assert.That(createdWorlds, Does.Contain(serverPhysicsWorld));
                Assert.That(createdWorlds, Does.Contain(clientPhysicsWorld));
            }
            finally
            {
                GhostPhysicsCore2DWorlds.WorldCreated -= OnWorldCreated;
            }
        }

        [Test(Description = "AttachBody turns off the body's transform writing, and rejects a body from another physics world")]
        [DisableSingleWorldHostTest]
        public async Task AttachBody_ValidatesTheBody()
        {
            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            var serverObject = GameObject.Instantiate(m_Prefab);
            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);

            var ghostBody = serverObject.GetComponent<GhostPhysicsCore2DBody>();
            var originalBody = CoreBodyOf(serverObject);
            Assert.That(ghostBody.Body, Is.EqualTo(originalBody), "sanity check failed, the spawned body isn't attached");

            // A body in the right world, with transform writing on: AttachBody turns it off.
            var correctWorld = GhostPhysicsCore2DWorlds.GetOrCreateWorld(serverObject.Ghost.World);
            var writingBody = correctWorld.CreateBody(PhysicsBodyDefinition.defaultDefinition);
            writingBody.transformWriteMode = PhysicsBody.TransformWriteMode.Current;
            ghostBody.AttachBody(writingBody);
            Assert.That(ghostBody.Body, Is.EqualTo(writingBody));
            Assert.That(writingBody.transformWriteMode, Is.EqualTo(PhysicsBody.TransformWriteMode.Off));

            // A body in some other world: rejected with an error, and the previous body stays attached.
            var otherWorld = PhysicsWorld.Create();
            try
            {
                var foreignBody = otherWorld.CreateBody(PhysicsBodyDefinition.defaultDefinition);
                LogAssert.Expect(LogType.Error, new Regex(".*was given a body from a different physics world.*"));
                ghostBody.AttachBody(foreignBody);
                Assert.That(ghostBody.Body, Is.EqualTo(writingBody), "a body from another physics world was attached");
            }
            finally
            {
                otherWorld.Destroy();
            }

            ghostBody.AttachBody(originalBody);
            writingBody.Destroy();
        }

        [Test(Description = "The server replicates velocities below the body's thresholds as zero, and keeps faster ones")]
        [DisableSingleWorldHostTest]
        public async Task Server_ReplicatesSmallVelocitiesAsZero()
        {
            await TestWorld.ConnectAsync(enableGhostReplication: true, dt: k_TickDt);
            var serverObject = GameObject.Instantiate(m_Prefab);
            await TestWorld.TickMultipleAsync(5, dt: k_TickDt);

            // Kinematic, so gravity doesn't add to the velocities under test. Thresholds are the defaults: 0.02 m/s
            // and 1 degree per second.
            var body = CoreBodyOf(serverObject);
            body.type = PhysicsBody.BodyType.Kinematic;
            GhostPhysicsCore2DBodyData ReplicatedData() =>
                TestWorld.ServerWorld.EntityManager.GetComponentData<GhostPhysicsCore2DBodyData>(serverObject.Ghost.Entity);

            body.linearVelocity = new Vector2(0.01f, 0f);
            body.angularVelocity = 0.5f;
            await TestWorld.TickMultipleAsync(2, dt: k_TickDt);
            Assert.That(ReplicatedData().LinearVelocity.x, Is.EqualTo(0f), "a linear velocity below the threshold was replicated");
            Assert.That(ReplicatedData().AngularVelocity, Is.EqualTo(0f), "an angular velocity below the threshold was replicated");
            Assert.That(((Vector2)body.linearVelocity).x, Is.EqualTo(0.01f).Within(1e-6f), "the server's body lost its real velocity");

            body.linearVelocity = new Vector2(1f, 0f);
            body.angularVelocity = 10f;
            await TestWorld.TickMultipleAsync(2, dt: k_TickDt);
            Assert.That(ReplicatedData().LinearVelocity.x, Is.EqualTo(1f).Within(1e-4f), "a linear velocity above the threshold wasn't replicated");
            Assert.That(ReplicatedData().AngularVelocity, Is.EqualTo(10f).Within(1e-4f), "an angular velocity above the threshold wasn't replicated");
        }
    }
}
#endif // NETCODE_GAMEOBJECT_PHYSICS2D_EXPERIMENTAL && NETCODE_MODULE_PHYSICSCORE2D
