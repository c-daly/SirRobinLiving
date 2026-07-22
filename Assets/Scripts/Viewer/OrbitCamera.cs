using UnityEngine;

namespace SirRobin.Viewer
{
    // Pure state + transform apply; driven externally (RunViewer feeds it IMGUI events),
    // so it never touches Input.* and is immune to the active-input-handler setting.
    public class OrbitCamera : MonoBehaviour
    {
        public Vector3 target = Vector3.zero;
        public float distance = 50f;
        public float yaw = 35f;
        public float pitch = 45f;
        public float minPitch = 8f, maxPitch = 88f;

        public void Init() => Apply();
        void LateUpdate() => Apply();

        public void Zoom(float factor) => distance = Mathf.Clamp(distance * factor, 3f, 5000f);

        void Apply()
        {
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            var rot = Quaternion.Euler(pitch, yaw, 0f);
            transform.position = target - (rot * Vector3.forward) * distance;
            transform.rotation = rot;
        }
    }
}
