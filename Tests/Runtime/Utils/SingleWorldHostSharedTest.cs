using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Netcode.NetcodeTime;
using Unity.Transforms;
using UnityEngine;

namespace Unity.Netcode.Tests
{
    internal class SingleWorldHostSharedTest
    {
        // shared validation reusable by both GO and ECS tests
        public static async Task ValidateHostInterpolation(NetCodeTestWorld testWorld, FullTickSmoothingMode mode, Func<LocalTransform> getLocal, Func<LocalTransform> getWorld)
        {
            List<(NetworkTick ServerTick, float InterpolationTickFraction, bool IsOffFrame,
                float3 SimulationPosition, float3 InterpolatedPosition)> expectedValues = new()
            {
                (new NetworkTick(2), 0.0f, false, new float3(0.0f), new float3(0.0f)),
                (new NetworkTick(2), 1f/3f, true, new float3(0.0f), new float3(0.0f)),
                (new NetworkTick(2), 2f/3f, true, new float3(0.0f), new float3(0.0f)),
                (new NetworkTick(3), 0.0f, false, new float3(0.05f), new float3(3.72529E-09f)),
                (new NetworkTick(3), 1f/3f, true, new float3(0.05f), new float3(0.01666667f)),
                (new NetworkTick(3), 2f/3f, true, new float3(0.05f), new float3(0.03333334f)),
                (new NetworkTick(4), 0.0f, false, new float3(0.1f), new float3(0.05f)),
                (new NetworkTick(4), 1f/3f, true, new float3(0.1f), new float3(0.06666667f)),
                (new NetworkTick(4), 2f/3f, true, new float3(0.1f), new float3(0.08333334f)),
                (new NetworkTick(5), 0.0f, false, new float3(0.15f), new float3(0.1f)),
                (default,                 0.0f, true,  default,            default), // See note below on IsOffFrame
            };

            var isInterpolating = mode == FullTickSmoothingMode.Interpolate;
            for (int i = 0; i < 10; i++)
            {
                string context = $"test iteration {i}";

                var networkTime = testWorld.GetSingleton<NetworkTime>(testWorld.ServerWorld);
                var localTransform = getLocal();
                var l2w = getWorld();
                //Debug.Log($"\t[{i}] {mode} | {networkTime}\n\t trans:{localTransform.Position} ({math.EulerXYZ(localTransform.Rotation)}) l2w:{l2w.Position} ({math.EulerXYZ(l2w.Rotation)})");

                var expected = expectedValues[i];
                Assert.That(networkTime.ServerTick, Is.EqualTo(expected.ServerTick), context);

                bool expectedOffFrame;
                // Note on IsOffFrame: playmode tests yield in the middle of the frame, between initialization and simulation, which means IsOffFrame is actually the one for the next frame.
                // SamB: Spent a few hours trying to make unity yield in EndOfFrameAsync, looks like so far this doesn't work if there's no rendering. So using this compromise instead :(
                if (testWorld.m_WorldStrategy is PlayModeTestWorldStrategy)
                    expectedOffFrame = expectedValues[i + 1].IsOffFrame;
                else
                    expectedOffFrame = expected.IsOffFrame;

                Assert.That(networkTime.IsOffFrame, Is.EqualTo(expectedOffFrame), context);
                var expectedInterpolationTick = networkTime.ServerTick;
                expectedInterpolationTick.Subtract(1u);
                Assert.That(networkTime.InterpolationTick, Is.EqualTo(expectedInterpolationTick), context);
                Assert.That(networkTime.InterpolationTickFraction, Is.EqualTo(expected.InterpolationTickFraction).Within(0.001f), context);
                var expectedInputTargetTick = networkTime.ServerTick;
                expectedInputTargetTick.Add(expected.IsOffFrame ? 1u : 0u);
                Assert.That(networkTime.EffectiveInputLatencyTicks, Is.EqualTo(expected.IsOffFrame ? 1u : 0u), context);
                Assert.That(networkTime.InputTargetTick, Is.EqualTo(expectedInputTargetTick), context);
                Assert.That(networkTime.NumPredictedTicksExpected, Is.EqualTo(expected.IsOffFrame ? 0 : 1), context);
                Assert.That(networkTime.PredictedTickIndex, Is.EqualTo(expected.IsOffFrame ? 0 : 1), context);

                // Interpolated value assertions:
                Assert.That(math.distance(localTransform.Position, expected.SimulationPosition), Is.EqualTo(0).Within(0.001f), context);
                Assert.That(math.distance(l2w.Position, isInterpolating ? expected.InterpolatedPosition : expected.SimulationPosition), Is.EqualTo(0).Within(0.001f), context);

                var simulatedRotation = Mathematics.quaternion.Euler(0, expected.SimulationPosition.x, 0);
                var interpolatedRotation = Mathematics.quaternion.Euler(0, expected.InterpolatedPosition.x, 0);
                Assert.That(math.angle(localTransform.Rotation, simulatedRotation) * math.TODEGREES, Is.EqualTo(0).Within(10f), context); // Because of slerp.
                Assert.That(math.angle(l2w.Rotation, isInterpolating ? interpolatedRotation : simulatedRotation) * math.TODEGREES, Is.EqualTo(0).Within(10f), context);

                await testWorld.TickAsync();
            }
        }

        /// <summary>
        /// Shared validation for client-side full tick smoothing (<see cref="BaseGhostSettings.FullTickSmoothing"/> with <see cref="NetcodeConfig.PartialTickMode.FullTicksOnly"/>), reusable by both GhostObject and ECS tests.
        /// Expects a simulation tick rate below the frame rate (so partial ticks occur) and a mover running on full predicted ticks only
        /// (the smoothing is meant for ghosts that don't move on partial ticks), moving in a positive direction.
        /// The world getter should return the smoothed transform (entity LocalToWorld for ECS, the rendered GameObject transform for GhostObjects).
        /// Like host smoothing, the smoothed visuals run one tick behind the simulation: the frame a full tick completes displays the previous
        /// full tick, then partial tick frames lerp towards the completed one as the tick fraction grows.
        /// </summary>
        public static async Task ValidateClientFullTickSmoothing(
            NetCodeTestWorld testWorld,
            FullTickSmoothingMode mode,
            World clientWorld,
            Func<LocalTransform> getSimulationTransform,
            Func<LocalTransform> getSmoothedTransform)
        {
            const int frameCount = 16;
            var isSmoothing = mode == FullTickSmoothingMode.Interpolate;
            float3 previousFullTickPosition = default;
            float3 currentFullTickPosition = default;
            // ticks completed before validation started are unknown to us (the smoothing captured them at the time), only trust the ones we see complete
            var startTime = testWorld.GetSingleton<NetworkTime>(clientWorld);
            var currentFullTick = startTime.ServerTick;
            if (startTime.IsPartialTick)
                currentFullTick.Subtract(1);
            bool hasCurrentFullTickPosition = false;
            bool hasFullTickPair = false;
            int partialTickFrames = 0;
            for (int i = 0; i < frameCount; i++)
            {
                await testWorld.TickAsync();
                var networkTime = testWorld.GetSingleton<NetworkTime>(clientWorld);
                var simulationTransform = getSimulationTransform();
                var smoothedTransform = getSmoothedTransform();
                string context = $"test iteration {i}, {networkTime.ToFixedString()}";

                if (networkTime.IsPartialTick)
                    partialTickFrames++;

                if (!isSmoothing)
                {
                    // no smoothing: LocalToWorld stays in sync with the tick accurate LocalTransform
                    Assert.AreEqual(simulationTransform.Position, smoothedTransform.Position, $"smoothed transform should match the tick accurate one when smoothing is disabled. {context}");
                    continue;
                }

                // A frame can complete a new full tick and still end on a partial one (frames and ticks don't stay aligned), so track the last full tick
                // rather than the frame kind. The ghost doesn't move on partial ticks, so LocalTransform is that full tick's transform either way.
                var lastFullTick = networkTime.ServerTick;
                if (networkTime.IsPartialTick)
                    lastFullTick.Subtract(1);
                if (lastFullTick != currentFullTick)
                {
                    hasFullTickPair = hasCurrentFullTickPosition;
                    previousFullTickPosition = currentFullTickPosition;
                    currentFullTickPosition = simulationTransform.Position;
                    currentFullTick = lastFullTick;
                    hasCurrentFullTickPosition = true;
                }
                if (hasFullTickPair)
                {
                    // one tick of latency: the frame a full tick completes displays the previous full tick (lerp fraction 0), partial tick frames lerp towards the completed one
                    var expected = math.lerp(previousFullTickPosition, currentFullTickPosition, networkTime.IsPartialTick ? networkTime.ServerTickFraction : 0f);
                    Assert.AreEqual(expected, smoothedTransform.Position, $"smoothed transform should lerp between the last two full ticks. {context}");
                }
            }
            Assert.That(partialTickFrames, Is.GreaterThan(0), "test setup issue: no partial ticks were produced, so client full tick smoothing wasn't exercised");
            if (isSmoothing)
                Assert.IsTrue(hasFullTickPair, "test setup issue: no two full ticks completed, so the lerp was never checked");
        }
    }
}
