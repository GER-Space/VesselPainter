using System.Collections.Generic;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Finds where a ray hits a visible mesh by testing the ray against its triangles. This works for any collider,
    // because the visible mesh is tested directly. It needs the mesh to be readable on the CPU (Read/Write enabled).
    public static class MeshPicker
    {
        private class MeshData
        {
            public Vector3[] Vertices;
            public int[] Triangles;
            public Bounds Bounds;
        }

        private static readonly Dictionary<Mesh, MeshData> cache = new Dictionary<Mesh, MeshData>();

        public static bool IsReadable(MeshRenderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null && filter.sharedMesh.isReadable;
        }

        // Vertex positions in the mesh's own space. Do not modify the returned array.
        public static Vector3[] Vertices(Mesh mesh)
        {
            return GetData(mesh).Vertices;
        }

        // Closest hit of the ray on this renderer's mesh. worldPoint is in world space; distance is from the ray origin.
        public static bool TryPick(Ray worldRay, MeshRenderer renderer, out Vector3 worldPoint, out float distance)
        {
            Vector3 worldNormal;
            return TryPick(worldRay, renderer, out worldPoint, out distance, out worldNormal);
        }

        // Also gives the normal of the triangle that was hit, in world space, facing the ray's origin.
        // The ray is moved into the mesh's own space (not the vertices into world space), so a pick needs no allocation
        // and no work per vertex. The ray keeps its parameter t under the move (direction moved as a vector, not
        // normalised), so the hit point and distance in world space come straight from t. This holds for scaled and
        // mirrored transforms too, so the ray and the mesh are still compared in the same space.
        public static bool TryPick(Ray worldRay, MeshRenderer renderer, out Vector3 worldPoint, out float distance, out Vector3 worldNormal)
        {
            worldPoint = Vector3.zero;
            worldNormal = Vector3.zero;
            distance = float.MaxValue;

            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
            {
                return false;
            }

            if (!renderer.bounds.IntersectRay(worldRay))
            {
                return false;
            }

            MeshData data = GetData(filter.sharedMesh);
            Matrix4x4 worldToLocal = renderer.transform.worldToLocalMatrix;
            Vector3 origin = worldToLocal.MultiplyPoint3x4(worldRay.origin);
            Vector3 direction = worldToLocal.MultiplyVector(worldRay.direction);
            Vector3[] vertices = data.Vertices;
            int[] triangles = data.Triangles;

            int best = -1;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                float t;
                if (IntersectTriangle(origin, direction, vertices[triangles[i]], vertices[triangles[i + 1]], vertices[triangles[i + 2]], out t)
                    && t < distance)
                {
                    distance = t;
                    best = i;
                }
            }
            if (best < 0)
            {
                return false;
            }

            worldPoint = worldRay.origin + worldRay.direction * distance;

            // A normal goes to world space with the transpose of the inverse matrix, so it stays at right angles to the
            // surface under scaling.
            Vector3 a = vertices[triangles[best]];
            Vector3 localNormal = Vector3.Cross(vertices[triangles[best + 1]] - a, vertices[triangles[best + 2]] - a);
            worldNormal = worldToLocal.transpose.MultiplyVector(localNormal).normalized;
            if (Vector3.Dot(worldNormal, worldRay.direction) > 0f)
            {
                worldNormal = -worldNormal;
            }
            return true;
        }

        private static MeshData GetData(Mesh mesh)
        {
            MeshData data;
            if (cache.TryGetValue(mesh, out data))
            {
                return data;
            }

            // Meshes made at run time (fairings, procedural parts) are destroyed again; drop their data.
            if (cache.Count > 0 && cache.Count % 64 == 0)
            {
                var gone = new List<Mesh>();
                foreach (Mesh key in cache.Keys)
                {
                    if (key == null)
                    {
                        gone.Add(key);
                    }
                }
                foreach (Mesh key in gone)
                {
                    cache.Remove(key);
                }
            }

            data = new MeshData
            {
                Vertices = mesh.vertices,
                Triangles = mesh.triangles,
                Bounds = mesh.bounds
            };
            cache[mesh] = data;
            return data;
        }

        // Moeller-Trumbore. Returns the distance t along direction to the hit.
        private static bool IntersectTriangle(Vector3 origin, Vector3 direction, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
        {
            t = 0f;

            Vector3 edge1 = v1 - v0;
            Vector3 edge2 = v2 - v0;
            Vector3 p = Vector3.Cross(direction, edge2);
            float determinant = Vector3.Dot(edge1, p);
            // Parallel to the triangle (or a degenerate one). Relative to the sizes involved, because the mesh's own units
            // and the moved ray's length depend on the part's scale.
            if (determinant * determinant <= 1e-12f * edge1.sqrMagnitude * p.sqrMagnitude)
            {
                return false;
            }

            float inverse = 1f / determinant;
            Vector3 s = origin - v0;
            float u = Vector3.Dot(s, p) * inverse;
            if (u < 0f || u > 1f)
            {
                return false;
            }

            Vector3 q = Vector3.Cross(s, edge1);
            float v = Vector3.Dot(direction, q) * inverse;
            if (v < 0f || u + v > 1f)
            {
                return false;
            }

            t = Vector3.Dot(edge2, q) * inverse;
            return t > 0f;
        }
    }
}
