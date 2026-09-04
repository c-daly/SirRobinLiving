using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;
using UnityEngine;
using UnityEngine.TestTools;

namespace SirRobin.Viewer.Tests
{
    public sealed class RunViewerObservabilityTests
    {
        private const string DescriptorLine = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
            "\"session_id\":\"run\",\"simulation\":\"sim\",\"metrics\":[],\"record_types\":[{\"key\":\"snapshot.render\",\"label\":\"Render\",\"priority\":0}]," +
            "\"relationship_types\":[],\"configuration\":{\"world\":{\"width_m\":40,\"height_m\":20,\"depth_m\":10,\"current_m_s\":[0,0],\"grid_cols\":8,\"grid_rows\":4,\"grid_layers\":1}}}";

        [Test]
        public void HighlightChangesPresentationWithoutChangingBodyScale()
        {
            var parent = new GameObject("parent");
            try
            {
                var creature = Creature(7);
                var material = new Material(Shader.Find("Standard"));
                var view = new CreatureView(creature, parent.transform, 20f, 10f, 35f, material);
                var scale = view.Root.transform.localScale;

                view.SetHighlighted(true);
                Assert.AreEqual(scale, view.Root.transform.localScale);
                view.SetHighlighted(false);
                Assert.AreEqual(scale, view.Root.transform.localScale);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void MutationCueIsPresentationOnlyAndExpiresAfterTheNewbornWindow()
        {
            var parent = new GameObject("mutation-parent");
            try
            {
                var creature = Creature(8);
                creature.Lineage = "mutation-8";
                creature.MutatedAtBirth = true;
                creature.MutationKind = "topology";
                creature.AgeS = 1f;
                var material = new Material(Shader.Find("Standard"));
                var view = new CreatureView(creature, parent.transform, 20f, 10f, 35f, material);
                var scale = view.Root.transform.localScale;
                var renderer = view.Root.GetComponentInChildren<MeshRenderer>();
                var properties = new MaterialPropertyBlock();

                renderer.GetPropertyBlock(properties);
                Assert.IsFalse(properties.isEmpty, "A newborn mutation should receive a color cue.");
                Assert.AreEqual(
                    3,
                    view.Root.GetComponentsInChildren<LineRenderer>().Length,
                    "A mutation origin should have a persistent three-axis halo.");
                Assert.AreEqual(scale, view.Root.transform.localScale, "Mutation visibility must not alter geometry.");

                creature.AgeS = 16f;
                view.SetTarget(creature, 0f);
                properties.Clear();
                renderer.GetPropertyBlock(properties);

                Assert.IsTrue(properties.isEmpty, "The mutation pulse should expire after 15 simulated seconds.");
                Assert.AreEqual(
                    3,
                    view.Root.GetComponentsInChildren<LineRenderer>().Length,
                    "The branch halo must remain after the newborn pulse expires.");
                Assert.AreEqual(scale, view.Root.transform.localScale, "Expiring the cue must not alter geometry.");
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void MutationBranchDescendantKeepsPersistentHaloWithoutNewbornPulse()
        {
            var parent = new GameObject("mutation-descendant-parent");
            try
            {
                var creature = Creature(12);
                creature.Lineage = "mutation-8";
                creature.Generation = 3;
                creature.MutatedAtBirth = false;
                creature.MutationKind = "none";
                creature.AgeS = 90f;
                var material = new Material(Shader.Find("Standard"));
                var view = new CreatureView(creature, parent.transform, 20f, 10f, 35f, material);
                var renderer = view.Root.GetComponentInChildren<MeshRenderer>();
                var properties = new MaterialPropertyBlock();

                renderer.GetPropertyBlock(properties);

                Assert.IsTrue(properties.isEmpty, "A descendant must not be presented as a new mutation.");
                Assert.AreEqual(
                    3,
                    view.Root.GetComponentsInChildren<LineRenderer>().Length,
                    "Mutation ancestry should remain explicitly marked.");
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void RenderSnapshotCarriesMutationDetailsAndBuildsCompactStatus()
        {
            var host = new GameObject("mutation-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);
                var payload = RenderPayload();
                var creature = (JObject)payload["creatures"][0];
                creature["lineage"] = "mutation-7";
                creature["generation"] = 4;
                creature["mutated_at_birth"] = true;
                creature["mutation_kind"] = "mixed";
                creature["mutation_count"] = 3;
                creature["mutation_summary"] = "parameter x2; topology x1";
                payload["diagnostics"] = JObject.Parse(
                    "{\"observed_session\":{\"mutated_births\":5,\"mutation_events\":6," +
                    "\"parameter_mutation_events\":4,\"topology_mutation_events\":2}}");

                viewer.ApplyRenderSnapshot(payload);

                var frame = (Frame3D)GetField(viewer, "_latestLiveFrame");
                Assert.AreEqual("mutation-7", frame.Creatures[0].Lineage);
                Assert.AreEqual(4, frame.Creatures[0].Generation);
                Assert.IsTrue(frame.Creatures[0].MutatedAtBirth);
                Assert.AreEqual("mixed", frame.Creatures[0].MutationKind);
                Assert.AreEqual(3, frame.Creatures[0].MutationCount);
                Assert.AreEqual("parameter x2; topology x1", frame.Creatures[0].MutationSummary);
                Assert.AreEqual(5, frame.Diagnostics.ObservedSession.MutatedBirths);
                StringAssert.Contains(
                    "pop 1 · gen 4 · mutations 6 (P 4 / T 2) · branch 1",
                    (string)InvokeResult(viewer, "BuildConnectionLabel"));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void CanonicalV2RenderSnapshotPreservesMaterialAndEnergyValues()
        {
            var host = new GameObject("material-energy-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(
                    DescriptorLine.Replace("sirrobin-observability/1", "sirrobin-observability/2")).Descriptor);
                var payload = JObject.Parse(
                    "{\"step\":2,\"time_s\":0.5,\"creatures\":[{\"id\":7,\"lineage\":\"lineage\",\"mass\":0.1," +
                    "\"x\":5,\"y\":6,\"z\":2,\"on_seabed\":false,\"age_s\":1,\"yaw\":0,\"yaw_rate\":0," +
                    "\"sideslip\":0,\"actuating\":false,\"turning\":false,\"breeder\":false,\"birth_ready\":false," +
                    "\"reproductive\":0,\"construction_material_q\":17,\"chemical_energy_j\":23.5,\"modules\":[]}]," +
                    "\"food_material_grid\":[[11,12]],\"detrital_material_grid\":[[3,4]],\"births\":0,\"deaths\":0," +
                    "\"events\":[],\"energy\":{\"organism_chemical_j\":101.5,\"kinetic_j\":2.5," +
                    "\"environmental_output_j\":7.25,\"food_input_j\":13.75}}");

                viewer.ApplyRenderSnapshot(payload);

                var frame = (Frame3D)GetField(viewer, "_latestLiveFrame");
                Assert.AreEqual(11f, frame.FoodMaterialGrid[0][0]);
                Assert.AreEqual(4f, frame.DetritalMaterialGrid[0][1]);
                Assert.AreEqual(101.5d, frame.Energy.OrganismChemicalJ);
                Assert.AreEqual(7.25d, frame.Energy.EnvironmentalOutputJ);
                Assert.AreEqual(13.75d, frame.Energy.FoodInputJ);
                Assert.AreEqual(17L, frame.Creatures[0].ConstructionMaterialQ);
                Assert.AreEqual(23.5d, frame.Creatures[0].ChemicalEnergyJ);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void EnergyStatusUsesCanonicalValuesAndLegacyV1Fallbacks()
        {
            var method = typeof(RunViewer).GetMethod(
                "BuildEnergyStatus",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "The HUD energy formatter must be directly testable.");

            var canonical = new EnergyInfo
            {
                OrganismChemicalJ = 12d,
                FoodInputJ = 3d,
                EnvironmentalOutputJ = 4d,
                LegacyStoredChemicalJ = 120d,
                LegacyLightInputJ = 30d,
                LegacyDissipationJ = 40d
            };
            var legacy = new EnergyInfo
            {
                LegacyStoredChemicalJ = 12d,
                LegacyLightInputJ = 3d,
                LegacyDissipationJ = 4d
            };

            const string expected = "chemical 1.2e1   food in 3.0e0   output 4.0e0";
            Assert.AreEqual(expected, method.Invoke(null, new object[] { canonical }));
            Assert.AreEqual(expected, method.Invoke(null, new object[] { legacy }));
        }

        [Test]
        public void DescriptorAndRenderSnapshotBuildWorldWithoutBufferingLiveFramesAndCanFocusCreature()
        {
            var host = new GameObject("viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);
                viewer.ApplyRenderSnapshot(RenderPayload());

                var run = (Run3D)GetField(viewer, "_run");
                Assert.AreEqual(40f, run.WidthM);
                Assert.AreEqual(0, run.Frames.Count);
                var frame = (Frame3D)GetField(viewer, "_latestLiveFrame");
                Assert.AreEqual(1f, frame.FoodMaterialGrid[0][0]);
                Assert.AreEqual(2f, frame.DetritalMaterialGrid[0][0]);
                Assert.AreEqual(1d, frame.Energy.LegacyStoredChemicalJ);
                var views = (Dictionary<int, CreatureView>)GetField(viewer, "_views");
                Assert.AreEqual(1, views.Count);
                var creaturePosition = views[7].Root.transform.position;

                viewer.FocusSubject(new SubjectRef { Kind = "creature", Id = "7", Label = "Creature 7" });

                var camera = (OrbitCamera)GetField(viewer, "_cam");
                Assert.AreEqual(creaturePosition, camera.target);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void RecordedPlaybackMovesCreatureAtSuppliedTime()
        {
            var host = new GameObject("recorded-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = false;
                viewer.observabilityRecording = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);
                SetField(viewer, "_loadingObservabilityRecording", true);
                Invoke(viewer, "OnRenderSnapshotAccepted", RenderRecord("render:first", 1, 0d, 5));
                Invoke(viewer, "OnRenderSnapshotAccepted", RenderRecord("render:second", 2, 1d, 9));
                SetField(viewer, "_loadingObservabilityRecording", false);

                Invoke(viewer, "StartRecordedObservabilityPlayback");
                var views = (Dictionary<int, CreatureView>)GetField(viewer, "_views");
                var firstPosition = views[7].Root.transform.position;

                Invoke(viewer, "TogglePause");
                Invoke(viewer, "AdvanceRecordedObservability", 1d);
                Assert.AreEqual(firstPosition, views[7].Root.transform.position);
                Invoke(viewer, "TogglePause");
                Assert.AreEqual(firstPosition, views[7].Root.transform.position);
                Invoke(viewer, "AdvanceRecordedObservability", 1d);

                Assert.AreNotEqual(firstPosition, views[7].Root.transform.position);
                Assert.AreEqual(-11f, views[7].Root.transform.position.x, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void CreatureViewInterpolatesBetweenAuthoritativeSnapshots()
        {
            var parent = new GameObject("parent");
            try
            {
                var initial = Creature(7);
                initial.X = 5f;
                var target = Creature(7);
                target.X = 9f;
                target.Modules[0].Cy = 0.1f;
                target.Modules[0].Orient = 0.4f;
                var material = new Material(Shader.Find("Standard"));
                var view = new CreatureView(initial, parent.transform, 20f, 10f, 35f, material);

                view.SetTarget(target, 0.2f);
                Assert.AreEqual(-15f, view.Root.transform.localPosition.x, 0.001f);

                view.Tick(0.1f);
                Assert.AreEqual(-13f, view.Root.transform.localPosition.x, 0.001f);
                Assert.AreEqual(0.05f, view.Root.transform.GetChild(0).localPosition.x, 0.001f);

                view.Tick(0.1f);
                Assert.AreEqual(-11f, view.Root.transform.localPosition.x, 0.001f);
                Assert.AreEqual(0.1f, view.Root.transform.GetChild(0).localPosition.x, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void LivePlaybackAppliesOnlyNewestPendingRenderSnapshot()
        {
            var host = new GameObject("live-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);

                Invoke(viewer, "OnRenderSnapshotAccepted", RenderRecord("render:first", 1, 0d, 5));
                Invoke(viewer, "OnRenderSnapshotAccepted", RenderRecord("render:second", 2, 1d, 9));

                var views = (Dictionary<int, CreatureView>)GetField(viewer, "_views");
                Assert.AreEqual(0, views.Count, "Queued live frames should not be rendered individually.");

                Invoke(viewer, "ApplyPendingLiveSnapshot");

                Assert.AreEqual(1, views.Count);
                Assert.AreEqual(-11f, views[7].Root.transform.position.x, 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void LiveSnapshotEventsAreWrittenToTheUnityConsoleBeforeFramesAreCoalesced()
        {
            var host = new GameObject("live-event-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);
                var first = RenderRecord("render:first", 1, 0.5d, 5);
                first.Payload["events"] = new JArray("creature 1 reproduced: child 9");
                var second = RenderRecord("render:second", 2, 1d, 9);
                second.Payload["events"] = new JArray("creature 2 died: starvation");
                var repeated = RenderRecord("render:third", 3, 1.5d, 11);
                repeated.Payload["events"] = new JArray("creature 2 died: starvation");

                LogAssert.Expect(
                    LogType.Log,
                    "SirRobin [sim 0.5s] creature 1 reproduced: child 9");
                LogAssert.Expect(
                    LogType.Log,
                    "SirRobin [sim 1.0s] creature 2 died: starvation");
                Invoke(viewer, "OnRenderSnapshotAccepted", first);
                Invoke(viewer, "OnRenderSnapshotAccepted", second);
                Invoke(viewer, "OnRenderSnapshotAccepted", repeated);
                LogAssert.NoUnexpectedReceived();

                var views = (Dictionary<int, CreatureView>)GetField(viewer, "_views");
                Assert.AreEqual(0, views.Count, "Logging must not force stale frames to render.");
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void LiveMutationEventCreatesBriefOnScreenNotice()
        {
            var host = new GameObject("live-mutation-notice-viewer");
            try
            {
                var viewer = host.AddComponent<RunViewer>();
                viewer.live = true;
                viewer.ApplyDescriptor(ProtocolDecoder.DecodeLine(DescriptorLine).Descriptor);
                var record = RenderRecord("render:mutation", 1, 4.5d, 5);
                const string message =
                    "creature 2 reproduced: mutant child 9; mutations=1; " +
                    "segment_vestigial[3] 0.315818->0.284236";
                record.Payload["events"] = new JArray(message);

                LogAssert.Expect(LogType.Log, "SirRobin [sim 4.5s] " + message);
                Invoke(viewer, "OnRenderSnapshotAccepted", record);

                Assert.AreEqual("MUTATION", GetField(viewer, "_mutationNoticeTitle"));
                Assert.AreEqual(message, GetField(viewer, "_mutationNoticeDetail"));
                Assert.Greater((float)GetField(viewer, "_mutationNoticeUntil"), Time.unscaledTime);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        private static object GetField(object target, string name)
        {
            return target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        }

        private static void SetField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "Expected runtime field '" + name + "'.");
            field.SetValue(target, value);
        }

        private static void Invoke(object target, string name, params object[] arguments)
        {
            var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "Expected runtime method '" + name + "'.");
            method.Invoke(target, arguments);
        }

        private static object InvokeResult(object target, string name, params object[] arguments)
        {
            var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "Expected runtime method '" + name + "'.");
            return method.Invoke(target, arguments);
        }

        private static RecordEnvelope RenderRecord(
            string recordId,
            long sequence,
            double timeS,
            int creatureX)
        {
            var record = TestProtocolFactory.Record(recordId, sequence);
            record.RecordType = "snapshot.render";
            record.TimeS = timeS;
            record.Payload = RenderPayload();
            record.Payload["creatures"][0]["x"] = creatureX;
            return record;
        }

        private static JObject RenderPayload()
        {
            return JObject.Parse("{\"step\":1,\"time_s\":0.25,\"creatures\":[{\"id\":7,\"lineage\":\"lineage\",\"mass\":0.1,\"x\":5,\"y\":6,\"z\":2,\"on_seabed\":false,\"age_s\":1,\"yaw\":0,\"yaw_rate\":0,\"sideslip\":0,\"actuating\":false,\"turning\":false,\"breeder\":false,\"birth_ready\":false,\"reproductive\":0,\"reserve\":1,\"modules\":[]}]," +
                "\"producer_grid\":[[1]],\"zooplankton_grid\":[[0]],\"dissolved_grid\":[[2]],\"births\":0,\"deaths\":0,\"events\":[],\"energy\":{\"stored_chemical_j\":1,\"kinetic_j\":0,\"dissipation_j\":0,\"light_input_j\":1}} ");
        }

        private static Creature3D Creature(int id)
        {
            return new Creature3D
            {
                Id = id,
                X = 5f,
                Y = 6f,
                Z = 2f,
                Modules = new List<Module3D>
                {
                    new Module3D { A = 0.1f, B = 0.05f, C = 0.04f }
                }
            };
        }
    }
}
