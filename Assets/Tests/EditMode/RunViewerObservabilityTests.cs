using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;
using UnityEngine;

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
