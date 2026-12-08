using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace VesselPainter.Paint
{
    // A paint layer on one MeshRenderer of a part. The overlay has its own copy of the source mesh, split into smaller
    // triangles so that the brush has enough vertices to work with, and one colour per vertex that holds the four paint
    // weights (R, G, B, A). The source mesh, renderer and material are not changed.
    public class PaintOverlay
    {
        public const string ObjectName = "VesselPainterOverlay";

        // Longest triangle edge in the overlay mesh, in metres on the part. Smaller gives finer strokes and more memory.
        private const float TargetEdgeMetres = 0.02f;
        // Upper limit for vertices in one overlay mesh. Very large parts stay coarser above this.
        private const int MaxVertices = 60000;
        private const int MaxSplitPasses = 8;

        public readonly MeshRenderer Source;

        private readonly GameObject overlayObject;
        private readonly Material material;
        private readonly Mesh mesh;
        private readonly Vector3[] vertices;
        private readonly Color[] weights;
        private readonly Bounds localBounds;

        public PaintOverlay(MeshRenderer source, Shader shader, Color[] palette)
        {
            Source = source;

            Mesh sourceMesh = source.GetComponent<MeshFilter>().sharedMesh;
            float maxEdgeLocal = TargetEdgeMetres / MaxScale(source.transform);

            var timer = Stopwatch.StartNew();
            mesh = BuildPaintMesh(sourceMesh, maxEdgeLocal, MaxVertices);
            mesh.name = "VesselPainterOverlayMesh";

            vertices = mesh.vertices;
            weights = new Color[vertices.Length];
            mesh.colors = weights;
            localBounds = mesh.bounds;
            timer.Stop();

            VesselPainter.Log.UserInfo("paint overlay for " + source.name + ": " + vertices.Length + " vertices, built in " + timer.ElapsedMilliseconds + " ms");

            if (mesh.uv.Length == vertices.Length)
            {
                UvLayout.Result layout = UvLayout.Build(mesh.uv, AllTriangles(mesh));
                mesh.SetUVs(1, layout.Uv);
                VesselPainter.Log.UserInfo("uv1 for " + source.name + ": " + layout.Islands + " islands, "
                    + (layout.Overlapping ? (layout.Packed ? "overlap, packed at scale " + layout.Scale : "overlap, could not pack") : "no overlap"));
            }

            overlayObject = new GameObject(ObjectName);
            overlayObject.layer = source.gameObject.layer;
            overlayObject.transform.SetParent(source.transform, false);

            var filter = overlayObject.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;

            var renderer = overlayObject.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            material = new Material(shader)
            {
                // Some KSP config code recolours parts by matching material names; keep this name unique.
                name = ObjectName
            };
            renderer.sharedMaterial = material;

            SetPalette(palette);
        }

        public void SetPalette(Color[] palette)
        {
            material.SetColor("_Color0", palette[0]);
            material.SetColor("_Color1", palette[1]);
            material.SetColor("_Color2", palette[2]);
            material.SetColor("_Color3", palette[3]);
        }

        // Adds paint to every vertex within worldRadius (metres) of worldPoint, fading out towards the edge.
        // channel: 0..3 (R, G, B, A). Each vertex's four weights still sum to at most 1.
        public void Paint(Vector3 worldPoint, int channel, float worldRadius, float strength)
        {
            if (channel < 0 || channel > 3 || strength <= 0f || worldRadius <= 0f)
            {
                return;
            }

            // The overlay sits at the source's transform with identity local transform, so its vertices are in the
            // same local space as the source. Compare in local space: one transform per stroke, not per vertex.
            Transform transform = Source.transform;
            Vector3 localPoint = transform.InverseTransformPoint(worldPoint);
            float localRadius = worldRadius / MaxScale(transform);
            float radiusSquared = localRadius * localRadius;

            // Skip the vertex loop when the brush cannot reach the mesh at all.
            Vector3 nearest = new Vector3(
                Mathf.Clamp(localPoint.x, localBounds.min.x, localBounds.max.x),
                Mathf.Clamp(localPoint.y, localBounds.min.y, localBounds.max.y),
                Mathf.Clamp(localPoint.z, localBounds.min.z, localBounds.max.z));
            if ((nearest - localPoint).sqrMagnitude >= radiusSquared)
            {
                return;
            }

            Color target = UnitColor(channel);
            bool changed = false;

            for (int i = 0; i < vertices.Length; i++)
            {
                float distanceSquared = (vertices[i] - localPoint).sqrMagnitude;
                if (distanceSquared >= radiusSquared)
                {
                    continue;
                }

                float falloff = 1f - distanceSquared / radiusSquared;
                weights[i] = Color.Lerp(weights[i], target, strength * falloff);
                changed = true;
            }

            if (changed)
            {
                mesh.colors = weights;
            }
        }

        public void Destroy()
        {
            if (overlayObject != null)
            {
                Object.Destroy(overlayObject);
            }
            if (material != null)
            {
                Object.Destroy(material);
            }
            if (mesh != null)
            {
                Object.Destroy(mesh);
            }
        }

        // Copies the source mesh and splits its triangles at edge midpoints until no edge is longer than maxEdge
        // (local units) or the vertex limit is reached. Normals, UVs and tangents are interpolated at new vertices.
        private static Mesh BuildPaintMesh(Mesh source, float maxEdge, int maxVertices)
        {
            Vector3[] sourceVertices = source.vertices;
            int count = sourceVertices.Length;

            Vector3[] sourceNormals = source.normals;
            Vector2[] sourceUvs = source.uv;
            Vector4[] sourceTangents = source.tangents;
            bool hasNormals = sourceNormals.Length == count;
            bool hasUvs = sourceUvs.Length == count;
            bool hasTangents = sourceTangents.Length == count;

            var positions = new List<Vector3>(sourceVertices);
            var normals = new List<Vector3>(hasNormals ? sourceNormals : new Vector3[0]);
            var uvs = new List<Vector2>(hasUvs ? sourceUvs : new Vector2[0]);
            var tangents = new List<Vector4>(hasTangents ? sourceTangents : new Vector4[0]);

            int subMeshCount = source.subMeshCount;
            var triangles = new List<int>[subMeshCount];
            for (int s = 0; s < subMeshCount; s++)
            {
                triangles[s] = new List<int>(source.GetTriangles(s));
            }

            for (int pass = 0; pass < MaxSplitPasses; pass++)
            {
                if (!HasLongEdge(positions, triangles, maxEdge))
                {
                    break;
                }

                // Each split adds one vertex per unique edge. Stop before the mesh grows past the limit.
                int uniqueEdges = CountUniqueEdges(triangles);
                if (positions.Count + uniqueEdges > maxVertices)
                {
                    break;
                }

                var midpoints = new Dictionary<long, int>();
                var split = new List<int>[subMeshCount];
                for (int s = 0; s < subMeshCount; s++)
                {
                    var list = new List<int>(triangles[s].Count * 4);
                    List<int> tris = triangles[s];
                    for (int t = 0; t < tris.Count; t += 3)
                    {
                        int a = tris[t];
                        int b = tris[t + 1];
                        int c = tris[t + 2];
                        int ab = Midpoint(a, b, positions, normals, uvs, tangents, hasNormals, hasUvs, hasTangents, midpoints);
                        int bc = Midpoint(b, c, positions, normals, uvs, tangents, hasNormals, hasUvs, hasTangents, midpoints);
                        int ca = Midpoint(c, a, positions, normals, uvs, tangents, hasNormals, hasUvs, hasTangents, midpoints);

                        list.Add(a); list.Add(ab); list.Add(ca);
                        list.Add(ab); list.Add(b); list.Add(bc);
                        list.Add(ca); list.Add(bc); list.Add(c);
                        list.Add(ab); list.Add(bc); list.Add(ca);
                    }
                    split[s] = list;
                }
                triangles = split;
            }

            var result = new Mesh();
            result.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            result.SetVertices(positions);
            if (hasNormals) result.SetNormals(normals);
            if (hasUvs) result.SetUVs(0, uvs);
            if (hasTangents) result.SetTangents(tangents);

            result.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                result.SetTriangles(triangles[s].ToArray(), s);
            }

            result.RecalculateBounds();
            return result;
        }

        private static int Midpoint(int a, int b, List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs,
            List<Vector4> tangents, bool hasNormals, bool hasUvs, bool hasTangents, Dictionary<long, int> cache)
        {
            int low = Mathf.Min(a, b);
            int high = Mathf.Max(a, b);
            long key = ((long)low << 32) | (uint)high;

            int index;
            if (cache.TryGetValue(key, out index))
            {
                return index;
            }

            index = positions.Count;
            positions.Add((positions[a] + positions[b]) * 0.5f);
            if (hasNormals) normals.Add((normals[a] + normals[b]).normalized);
            if (hasUvs) uvs.Add((uvs[a] + uvs[b]) * 0.5f);
            if (hasTangents)
            {
                Vector4 ta = tangents[a];
                Vector4 tb = tangents[b];
                Vector3 xyz = new Vector3(ta.x + tb.x, ta.y + tb.y, ta.z + tb.z).normalized;
                tangents.Add(new Vector4(xyz.x, xyz.y, xyz.z, ta.w));
            }

            cache[key] = index;
            return index;
        }

        private static bool HasLongEdge(List<Vector3> positions, List<int>[] triangles, float maxEdge)
        {
            float maxEdgeSquared = maxEdge * maxEdge;
            foreach (List<int> tris in triangles)
            {
                for (int t = 0; t < tris.Count; t += 3)
                {
                    Vector3 a = positions[tris[t]];
                    Vector3 b = positions[tris[t + 1]];
                    Vector3 c = positions[tris[t + 2]];
                    if ((a - b).sqrMagnitude > maxEdgeSquared
                        || (b - c).sqrMagnitude > maxEdgeSquared
                        || (c - a).sqrMagnitude > maxEdgeSquared)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static int CountUniqueEdges(List<int>[] triangles)
        {
            var edges = new HashSet<long>();
            foreach (List<int> tris in triangles)
            {
                for (int t = 0; t < tris.Count; t += 3)
                {
                    AddEdge(edges, tris[t], tris[t + 1]);
                    AddEdge(edges, tris[t + 1], tris[t + 2]);
                    AddEdge(edges, tris[t + 2], tris[t]);
                }
            }
            return edges.Count;
        }

        private static void AddEdge(HashSet<long> edges, int a, int b)
        {
            int low = Mathf.Min(a, b);
            int high = Mathf.Max(a, b);
            edges.Add(((long)low << 32) | (uint)high);
        }

        private static int[] AllTriangles(Mesh mesh)
        {
            var triangles = new List<int>();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                triangles.AddRange(mesh.GetTriangles(s));
            }
            return triangles.ToArray();
        }

        private static float MaxScale(Transform transform)
        {
            Vector3 scale = transform.lossyScale;
            float max = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return max > 0f ? max : 1f;
        }

        private static Color UnitColor(int channel)
        {
            switch (channel)
            {
                case 0: return new Color(1f, 0f, 0f, 0f);
                case 1: return new Color(0f, 1f, 0f, 0f);
                case 2: return new Color(0f, 0f, 1f, 0f);
                default: return new Color(0f, 0f, 0f, 1f);
            }
        }
    }
}
