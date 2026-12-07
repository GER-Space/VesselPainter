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
            worldPoint = Vector3.zero;
            distance = float.MaxValue;

            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
            {
                return false;
            }

            MeshData data = GetData(filter.sharedMesh);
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
                float t;
                if (!IntersectTriangle(origin, direction,
                        data.Vertices[data.Triangles[i]],
                        data.Vertices[data.Triangles[i + 1]],
                        data.Vertices[data.Triangles[i + 2]], out t))
                {
                    continue;
                }

                Vector3 point = transform.TransformPoint(origin + direction * t);
                float worldDistance = Vector3.Distance(worldRay.origin, point);
                if (worldDistance < distance)
                {
                    distance = worldDistance;
                    worldPoint = point;
                    hit = true;
                }
            }

            return hit;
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
            if (Mathf.Abs(determinant) < 1e-8f)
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
