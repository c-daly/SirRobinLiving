using System.Collections.Generic;
using UnityEngine;

namespace SirRobin.Viewer
{
    // One creature: a root transform holding one scaled-sphere ellipsoid per module.
    // Body-frame axis map (sim -> Unity): a=forward=+Z, b=lateral=+X, c=vertical=+Y.
    // World placement: horizontal plane sim (x,y) -> Unity (X,Z), centred at the origin;
    // sim DEPTH z -> Unity Y with the surface at Y=0 and deeper LOWER (Unity_Y = -z).
    // So sim (x,y,z) -> Unity local position (x-halfW, -z, y-halfH).
    public class CreatureView
    {
        public readonly GameObject Root;
        readonly Transform _tf;
        readonly float _halfW, _halfH, _bodyScale;
        readonly List<MeshRenderer> _renderers = new List<MeshRenderer>();
        readonly List<Transform> _modules = new List<Transform>();
        readonly List<Vector3> _moduleFromPositions = new List<Vector3>();
        readonly List<Vector3> _moduleTargetPositions = new List<Vector3>();
        readonly List<Quaternion> _moduleFromRotations = new List<Quaternion>();
        readonly List<Quaternion> _moduleTargetRotations = new List<Quaternion>();
        readonly List<LineRenderer> _mutationRings = new List<LineRenderer>();
        readonly Color _branchMarkerColor;
        GameObject _mutationMarker;
        Material _mutationMarkerMaterial;
        Vector3 _fromPosition, _targetPosition;
        Quaternion _fromRotation, _targetRotation;
        float _transitionElapsed, _transitionDuration;
        bool _rootTransitioning, _modulesTransitioning;
        bool _highlighted, _mutatedAtBirth;
        string _mutationKind;
        float _ageS;
        const float MutationPulseDurationS = 15f;
        const int MutationRingPoints = 40;

        public CreatureView(Creature3D c, Transform parent, float halfW, float halfH,
                            float bodyScale, Material mat)
        {
            _halfW = halfW; _halfH = halfH; _bodyScale = bodyScale;
            _branchMarkerColor = BrightenedMaterialColor(mat);
            Root = new GameObject($"creature_{c.Id}");
            _tf = Root.transform;
            _tf.SetParent(parent, false);

            if (c.Modules != null)
            {
                foreach (var m in c.Modules)
                {
                    var mod = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    mod.name = "module";
                    var col = mod.GetComponent<Collider>();
                    if (col != null) DestroyObject(col);
                    var renderer = mod.GetComponent<MeshRenderer>();
                    renderer.sharedMaterial = mat;
                    _renderers.Add(renderer);

                    var t = mod.transform;
                    t.SetParent(_tf, false);
                    _modules.Add(t);
                    _moduleFromPositions.Add(Vector3.zero);
                    _moduleTargetPositions.Add(Vector3.zero);
                    _moduleFromRotations.Add(Quaternion.identity);
                    _moduleTargetRotations.Add(Quaternion.identity);
                    t.localPosition = new Vector3(m.Cy, m.Cz, m.Cx);          // cx forward(+Z), cy lateral(+X), cz vertical(+Y)
                    t.localRotation = Quaternion.AngleAxis(m.Orient * Mathf.Rad2Deg, Vector3.up);
                    t.localScale = new Vector3(m.B * 2f, m.C * 2f, m.A * 2f); // sphere dia 1 -> 2*semi-axis
                }
            }
            Apply(c);
        }

        public void SetHighlighted(bool highlighted)
        {
            _highlighted = highlighted;
            ApplyPresentationCue();
        }

        void ApplyPresentationCue()
        {
            var mutationVisible = _mutatedAtBirth && _ageS < MutationPulseDurationS;
            foreach (var renderer in _renderers)
            {
                if (renderer == null)
                    continue;
                if (!_highlighted && !mutationVisible)
                {
                    renderer.SetPropertyBlock(null);
                    continue;
                }

                var material = renderer.sharedMaterial;
                if (material == null)
                    continue;
                var properties = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(properties);
                var cue = MutationCueColor(_mutationKind);
                var pulse = mutationVisible
                    ? 0.45f + 0.25f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 8f))
                    : 0f;
                if (material.HasProperty("_BaseColor"))
                {
                    var color = Color.Lerp(material.GetColor("_BaseColor"), cue, pulse);
                    properties.SetColor("_BaseColor", _highlighted ? Color.Lerp(color, Color.white, 0.65f) : color);
                }
                if (material.HasProperty("_Color"))
                {
                    var color = Color.Lerp(material.GetColor("_Color"), cue, pulse);
                    properties.SetColor("_Color", _highlighted ? Color.Lerp(color, Color.white, 0.65f) : color);
                }
                renderer.SetPropertyBlock(properties);
            }
        }

        void UpdateMutationCue(Creature3D c)
        {
            _mutatedAtBirth = c.MutatedAtBirth;
            _mutationKind = c.MutationKind ?? "none";
            _ageS = c.AgeS;
            UpdateMutationMarker(c);
            ApplyPresentationCue();
        }

        void UpdateMutationMarker(Creature3D c)
        {
            var isMutationBranch = c.MutatedAtBirth || c.MutationCount > 0;
            if (!isMutationBranch)
            {
                if (_mutationMarker != null)
                    _mutationMarker.SetActive(false);
                return;
            }

            EnsureMutationMarker(c.Modules);
            if (_mutationMarker == null)
                return;
            _mutationMarker.SetActive(true);
            var color = c.MutatedAtBirth
                ? MutationCueColor(c.MutationKind)
                : _branchMarkerColor;
            SetMaterialColor(_mutationMarkerMaterial, color);
            var width = c.MutatedAtBirth ? 0.0035f : 0.0022f;
            foreach (var ring in _mutationRings)
            {
                ring.startColor = color;
                ring.endColor = color;
                ring.widthMultiplier = width;
            }
        }

        void EnsureMutationMarker(List<Module3D> modules)
        {
            if (_mutationMarker != null)
                return;
            var shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Unlit/Color");
            if (shader == null)
                return;

            _mutationMarkerMaterial = new Material(shader)
            {
                name = "Mutation branch marker"
            };
            _mutationMarker = new GameObject("mutation_branch_marker");
            _mutationMarker.transform.SetParent(_tf, false);
            var radius = MutationMarkerRadius(modules);
            for (var plane = 0; plane < 3; plane++)
            {
                var ringObject = new GameObject("mutation_branch_ring");
                ringObject.transform.SetParent(_mutationMarker.transform, false);
                var ring = ringObject.AddComponent<LineRenderer>();
                ring.sharedMaterial = _mutationMarkerMaterial;
                ring.useWorldSpace = false;
                ring.loop = true;
                ring.positionCount = MutationRingPoints;
                ring.numCornerVertices = 2;
                for (var point = 0; point < MutationRingPoints; point++)
                {
                    var angle = point * Mathf.PI * 2f / MutationRingPoints;
                    var first = Mathf.Cos(angle) * radius;
                    var second = Mathf.Sin(angle) * radius;
                    ring.SetPosition(point, RingPoint(plane, first, second));
                }
                _mutationRings.Add(ring);
            }
        }

        static float MutationMarkerRadius(List<Module3D> modules)
        {
            var radius = 0.035f;
            if (modules == null)
                return radius;
            foreach (var module in modules)
            {
                if (module == null)
                    continue;
                var center = new Vector3(module.Cy, module.Cz, module.Cx).magnitude;
                var extent = Mathf.Max(module.A, Mathf.Max(module.B, module.C));
                radius = Mathf.Max(radius, center + extent * 1.35f);
            }
            return radius;
        }

        static Vector3 RingPoint(int plane, float first, float second)
        {
            if (plane == 0)
                return new Vector3(first, second, 0f);
            if (plane == 1)
                return new Vector3(first, 0f, second);
            return new Vector3(0f, first, second);
        }

        static Color MutationCueColor(string mutationKind)
        {
            return mutationKind == "topology" || mutationKind == "mixed"
                ? new Color(1f, 0.15f, 0.9f)
                : new Color(1f, 0.72f, 0.08f);
        }

        static Color BrightenedMaterialColor(Material material)
        {
            var color = Color.cyan;
            if (material != null)
            {
                if (material.HasProperty("_BaseColor"))
                    color = material.GetColor("_BaseColor");
                else if (material.HasProperty("_Color"))
                    color = material.GetColor("_Color");
            }
            color = Color.Lerp(color, Color.white, 0.35f);
            color.a = 1f;
            return color;
        }

        static void SetMaterialColor(Material material, Color color)
        {
            if (material == null)
                return;
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", color);
        }

        public void Apply(Creature3D c)
        {
            _tf.localPosition = PositionFor(c);
            _tf.localRotation = RotationFor(c);
            _tf.localScale = Vector3.one * _bodyScale;
            ApplyModules(c.Modules);
            UpdateMutationCue(c);
            _rootTransitioning = false;
            _modulesTransitioning = false;
        }

        public void SetTarget(Creature3D c, float transitionSeconds)
        {
            var position = PositionFor(c);
            var rotation = RotationFor(c);
            var displacement = position - _tf.localPosition;
            var crossedPeriodicBoundary = Mathf.Abs(displacement.x) > _halfW ||
                                          Mathf.Abs(displacement.z) > _halfH;
            if (transitionSeconds <= 0f || crossedPeriodicBoundary)
            {
                _tf.localPosition = position;
                _tf.localRotation = rotation;
                _rootTransitioning = false;
            }
            else
            {
                _fromPosition = _tf.localPosition;
                _targetPosition = position;
                _fromRotation = _tf.localRotation;
                _targetRotation = rotation;
                _rootTransitioning = true;
            }

            _transitionElapsed = 0f;
            _transitionDuration = Mathf.Max(transitionSeconds, Mathf.Epsilon);
            SetModuleTargets(c.Modules, transitionSeconds);
            UpdateMutationCue(c);
        }

        public void Tick(float deltaSeconds)
        {
            ApplyPresentationCue();
            if (!_rootTransitioning && !_modulesTransitioning)
                return;
            _transitionElapsed += Mathf.Max(0f, deltaSeconds);
            var fraction = Mathf.Clamp01(_transitionElapsed / _transitionDuration);
            if (_rootTransitioning)
            {
                _tf.localPosition = Vector3.Lerp(_fromPosition, _targetPosition, fraction);
                _tf.localRotation = Quaternion.Slerp(_fromRotation, _targetRotation, fraction);
            }
            if (_modulesTransitioning)
            {
                for (var index = 0; index < _modules.Count; index++)
                {
                    _modules[index].localPosition = Vector3.Lerp(
                        _moduleFromPositions[index], _moduleTargetPositions[index], fraction);
                    _modules[index].localRotation = Quaternion.Slerp(
                        _moduleFromRotations[index], _moduleTargetRotations[index], fraction);
                }
            }
            if (fraction >= 1f)
            {
                _rootTransitioning = false;
                _modulesTransitioning = false;
            }
        }

        void ApplyModules(List<Module3D> modules)
        {
            if (modules == null || modules.Count != _modules.Count)
                return;
            for (var index = 0; index < _modules.Count; index++)
            {
                _modules[index].localPosition = ModulePositionFor(modules[index]);
                _modules[index].localRotation = ModuleRotationFor(modules[index]);
            }
        }

        void SetModuleTargets(List<Module3D> modules, float transitionSeconds)
        {
            if (modules == null || modules.Count != _modules.Count)
            {
                _modulesTransitioning = false;
                return;
            }
            if (transitionSeconds <= 0f)
            {
                ApplyModules(modules);
                _modulesTransitioning = false;
                return;
            }
            for (var index = 0; index < _modules.Count; index++)
            {
                _moduleFromPositions[index] = _modules[index].localPosition;
                _moduleTargetPositions[index] = ModulePositionFor(modules[index]);
                _moduleFromRotations[index] = _modules[index].localRotation;
                _moduleTargetRotations[index] = ModuleRotationFor(modules[index]);
            }
            _modulesTransitioning = true;
        }

        static Vector3 ModulePositionFor(Module3D module)
        {
            return new Vector3(module.Cy, module.Cz, module.Cx);
        }

        static Quaternion ModuleRotationFor(Module3D module)
        {
            return Quaternion.AngleAxis(module.Orient * Mathf.Rad2Deg, Vector3.up);
        }

        Vector3 PositionFor(Creature3D c)
        {
            // sim (x,y,z) -> Unity (x-halfW, -z, y-halfH): depth z sinks the creature down the column.
            return new Vector3(c.X - _halfW, -c.Z, c.Y - _halfH);
        }

        static Quaternion RotationFor(Creature3D c)
        {
            // heading: forward = (cos yaw, 0, sin yaw); flip sin to mirror if turning looks reversed.
            var fwd = new Vector3(Mathf.Cos(c.Yaw), 0f, Mathf.Sin(c.Yaw));
            return Quaternion.LookRotation(fwd, Vector3.up);
        }

        public void Destroy()
        {
            if (Root != null) DestroyObject(Root);
            if (_mutationMarkerMaterial != null) DestroyObject(_mutationMarkerMaterial);
        }

        static void DestroyObject(Object target)
        {
            if (Application.isPlaying)
                Object.Destroy(target);
            else
                Object.DestroyImmediate(target);
        }
    }
}
