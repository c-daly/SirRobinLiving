using System.Collections.Generic;
using UnityEngine;

namespace SirRobin.Viewer
{
    // Seabed plane whose per-cell colour tracks top-down food-material density.
    // Bilinear sampling turns the finite local field into a smooth display.
    // The plane sits at the bottom of the water column (Y = -depthM), so it reads as the
    // seabed floor the depth-sorted creatures settle onto.
    public class ProducerFloor
    {
        readonly Texture2D _tex;
        readonly int _cols, _rows;
        readonly float _invMax;

        public ProducerFloor(Transform parent, float widthM, float heightM, float depthM,
                             int cols, int rows, float globalMax)
        {
            _cols = cols; _rows = rows;
            _invMax = globalMax > 1e-9f ? 1f / globalMax : 0f;

            var go = GameObject.CreatePrimitive(PrimitiveType.Plane);
            go.name = "FoodMaterialFloor";
            go.transform.SetParent(parent, false);
            go.transform.localScale = new Vector3(widthM / 10f, 1f, heightM / 10f); // Plane is 10x10 XZ
            go.transform.localPosition = new Vector3(0f, -depthM, 0f);              // seabed at the column floor
            var col = go.GetComponent<Collider>();
            if (col != null) DestroyObject(col);

            _tex = new Texture2D(cols, rows, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,   // smooth the 8x4 grid into a gradient
                wrapMode = TextureWrapMode.Clamp
            };

            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Texture");
            var mat = new Material(shader);
            mat.mainTexture = _tex;
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", _tex);
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        public void Update(List<List<float>> grid)
        {
            if (grid == null) return;
            for (int r = 0; r < _rows; r++)
            {
                var row = (r < grid.Count) ? grid[r] : null;
                for (int c = 0; c < _cols; c++)
                {
                    float v = (row != null && c < row.Count) ? row[c] : 0f;
                    float t = Mathf.Clamp01(v * _invMax);
                    // More local food material -> brighter green.
                    _tex.SetPixel(c, r, new Color(0.03f + 0.06f * t, 0.09f + 0.72f * t, 0.14f + 0.18f * t, 1f));
                }
            }
            _tex.Apply(false);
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
