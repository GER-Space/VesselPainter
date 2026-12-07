using System.Collections.Generic;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Finds the UV under a ray by testing the ray against the triangles of a visible mesh. This works for any
    // collider, because the visible mesh is tested directly. It needs the mesh to be readable on the CPU
    // (Read/Write enabled); see IsReadable.
    public static class UvPicker
    {
        private class MeshData
        {
            public Vector3[] Vertices;
            public Vector2[] Uvs;
            public int[] Triangles;
            public Bounds Bounds;
        }

        private static readonly Dictionary<Mesh, MeshData> cache = new Dictionary<Mesh, MeshData>();

        public static bool IsReadable(MeshRenderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null && filter.sharedMesh.isReadable;
        }

        // Closest hit of the ray on this renderer's mesh. distance is in world units from the ray origin.
        public static bool TryPick(Ray worldRay, MeshRenderer renderer, out Vector2 uv, out float distance)
        {
            uv = Vector2.zero;
            distance = float.MaxValue;

            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
            {
                return false;
            }

            MeshData data = GetData(filter.sharedMesh);
            if (data.Uvs == null || data.Uvs.Length != data.Vertices.Length)
            {
                return false; // no UVs to paint with
            }

            Transform transform = renderer.transform;
            Vector3 origin = transform.InverseTransformPoint(worldRay.origin);
            Vector3 direction = transform.InverseTransformDirection(worldRay.direction);

            if (!data.Bounds.IntersectRay(new Ray(origin, direction)))
            {
                return false;
            }

            bool hit = false;
            for (int i = 0; i < data.Triangles.Length; i += 3)
            {
                int a = data.Triangles[i];
                int b = data.Triangles[i + 1];
                int c = data.Triangles[i + 2];

                float t, u, v;
                if (!IntersectTriangle(origin, direction, data.Vertices[a], data.Vertices[b], data.Vertices[c], out t, out u, out v))
                {
                    continue;
                }

                Vector3 worldHit = transform.TransformPoint(origin + direction * t);
                float worldDistance = Vector3.Distance(worldRay.origin, worldHit);
                if (worldDistance < distance)
                {
                    distance = worldDistance;
                    float w = 1f - u - v;
                    uv = data.Uvs[a] * w + data.Uvs[b] * u + data.Uvs[c] * v;
                    hit = true;
                }
            }

            return hit;
        }

        // Metres of world surface per unit of UV on this renderer: sqrt(world area / UV area), summed over all
        // triangles. A brush radius in metres divided by this gives the radius in UV units, so strokes look the same
        // width on parts whose textures are laid out at different scales.
        public static float MetersPerUv(MeshRenderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
            {
                return 1f;
            }

            MeshData data = GetData(filter.sharedMesh);
            if (data.Uvs == null || data.Uvs.Length != data.Vertices.Length)
            {
                return 1f;
            }

            Transform transform = renderer.transform;
            double worldArea = 0.0;
            double uvArea = 0.0;
            for (int i = 0; i < data.Triangles.Length; i += 3)
            {
                int a = data.Triangles[i];
                int b = data.Triangles[i + 1];
                int c = data.Triangles[i + 2];

                Vector3 wa = transform.TransformPoint(data.Vertices[a]);
                Vector3 wb = transform.TransformPoint(data.Vertices[b]);
                Vector3 wc = transform.TransformPoint(data.Vertices[c]);
                worldArea += 0.5 * Vector3.Cross(wb - wa, wc - wa).magnitude;

                Vector2 ua = data.Uvs[a];
                Vector2 ub = data.Uvs[b];
                Vector2 uc = data.Uvs[c];
                uvArea += 0.5 * Mathf.Abs((ub.x - ua.x) * (uc.y - ua.y) - (ub.y - ua.y) * (uc.x - ua.x));
            }

            if (worldArea <= 0.0 || uvArea <= 0.0)
            {
                return 1f;
            }
            return Mathf.Sqrt((float)(worldArea / uvArea));
        }

        private static MeshData GetData(Mesh mesh)
        {
            MeshData data;
            if (cache.TryGetValue(mesh, out data))
            {
                return data;
            }

            data = new MeshData
            {
                Vertices = mesh.vertices,
                Uvs = mesh.uv,
                Triangles = mesh.triangles,
                Bounds = mesh.bounds
            };
            cache[mesh] = data;
            return data;
        }

        // Moeller-Trumbore. Returns the distance t along direction and the barycentric u, v of the hit.
        private static bool IntersectTriangle(Vector3 origin, Vector3 direction, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out float u, out float v)
        {
            t = 0f;
            u = 0f;
            v = 0f;

            Vector3 edge1 = v1 - v0;
            Vector3 edge2 = v2 - v0;
            Vector3 p = Vector3.Cross(direction, edge2);
            float determinant = Vector3.Dot(edge1, p);
            if (Mathf.Abs(determinant) < 1e-8f)
            {
                return false;
            }

            float inverse = 1f / determinant;
            Vector3 s = origin - v0;
            u = Vector3.Dot(s, p) * inverse;
            if (u < 0f || u > 1f)
            {
                return false;
            }

            Vector3 q = Vector3.Cross(s, edge1);
            v = Vector3.Dot(direction, q) * inverse;
            if (v < 0f || u + v > 1f)
            {
                return false;
            }

            t = Vector3.Dot(edge2, q) * inverse;
            return t > 0f;
        }
    }
}
