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

        public CreatureView(Creature3D c, Transform parent, float halfW, float halfH,
                            float bodyScale, Material mat)
        {
            _halfW = halfW; _halfH = halfH; _bodyScale = bodyScale;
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
                    t.localPosition = new Vector3(m.Cy, m.Cz, m.Cx);          // cx forward(+Z), cy lateral(+X), cz vertical(+Y)
                    t.localRotation = Quaternion.AngleAxis(m.Orient * Mathf.Rad2Deg, Vector3.up);
                    t.localScale = new Vector3(m.B * 2f, m.C * 2f, m.A * 2f); // sphere dia 1 -> 2*semi-axis
                }
            }
            Apply(c);
        }

        public void SetHighlighted(bool highlighted)
        {
            foreach (var renderer in _renderers)
            {
                if (renderer == null)
                    continue;
                if (!highlighted)
                {
                    renderer.SetPropertyBlock(null);
                    continue;
                }

                var material = renderer.sharedMaterial;
                if (material == null)
                    continue;
                var properties = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(properties);
                if (material.HasProperty("_BaseColor"))
                    properties.SetColor("_BaseColor", Color.Lerp(material.GetColor("_BaseColor"), Color.white, 0.65f));
                if (material.HasProperty("_Color"))
                    properties.SetColor("_Color", Color.Lerp(material.GetColor("_Color"), Color.white, 0.65f));
                renderer.SetPropertyBlock(properties);
            }
        }

        public void Apply(Creature3D c)
        {
            // sim (x,y,z) -> Unity (x-halfW, -z, y-halfH): depth z sinks the creature down the column.
            _tf.localPosition = new Vector3(c.X - _halfW, -c.Z, c.Y - _halfH);
            // heading: forward = (cos yaw, 0, sin yaw); flip sin to mirror if turning looks reversed.
            var fwd = new Vector3(Mathf.Cos(c.Yaw), 0f, Mathf.Sin(c.Yaw));
            _tf.localRotation = Quaternion.LookRotation(fwd, Vector3.up);
            _tf.localScale = Vector3.one * _bodyScale;
        }

        public void Destroy()
        {
            if (Root != null) DestroyObject(Root);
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
