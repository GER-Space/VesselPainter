using System.Diagnostics;
using UnityEngine;

namespace VesselPainter.Paint
{
    // A paint layer on one MeshRenderer of a part. The overlay has its own copy of the source mesh with a second UV set
    // (UV1, laid out by UvLayout) and a mask texture that holds the four paint weights (R, G, B, A) per texel.
    // The source mesh, renderer and material are not changed.
    public class PaintOverlay
    {
        public const string ObjectName = "VesselPainterOverlay";

        // Mask resolution in texels, square. Detail is set by this, not by the vertex count of the part.
        private const int MaskSize = 512;

        public readonly MeshRenderer Source;

        private readonly GameObject overlayObject;
        private readonly Material material;
        private readonly Mesh mesh;
        private readonly Texture2D mask;
        private readonly Color32[] texels;
        private readonly Vector3[] vertices;
        private readonly Vector2[] uv1;
        private readonly int[] triangles;

        public PaintOverlay(MeshRenderer source, Shader shader, Color[] palette)
        {
            Source = source;

            Mesh sourceMesh = source.GetComponent<MeshFilter>().sharedMesh;
            var timer = Stopwatch.StartNew();

            mesh = Object.Instantiate(sourceMesh);
            mesh.name = "VesselPainterOverlayMesh";

            Vector2[] uv0 = mesh.uv.Length == mesh.vertexCount ? mesh.uv : new Vector2[mesh.vertexCount];
            triangles = AllTriangles(mesh);
            UvLayout.Result layout = UvLayout.Build(uv0, triangles);
            uv1 = layout.Uv;
            mesh.SetUVs(1, uv1);
            vertices = mesh.vertices;
            timer.Stop();

            VesselPainter.Log.UserInfo("paint overlay for " + source.name + ": " + vertices.Length + " vertices, " + layout.Islands + " islands, "
                + (layout.Packed ? "moved to a new layout at scale " + layout.Scale : "UV0 kept")
                + ", built in " + timer.ElapsedMilliseconds + " ms");

            mask = new Texture2D(MaskSize, MaskSize, TextureFormat.RGBA32, false, true)
            {
                name = "VesselPainterMask",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            texels = new Color32[MaskSize * MaskSize];
            mask.SetPixels32(texels);
            mask.Apply(false);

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
            material.SetTexture("_MaskTex", mask);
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

        // Adds paint to the mask around worldPoint, within worldRadius (metres on the part), fading out towards the edge.
        // The brush is measured on the 3D surface, so its size is the same on every part, whatever the UV scale.
        // Only texels inside a triangle's UV area are painted, so paint never bleeds into another island.
        public void Paint(Vector3 worldPoint, int channel, float worldRadius, float strength)
        {
            if (channel < 0 || channel > 3 || strength <= 0f || worldRadius <= 0f)
            {
                return;
            }

            Transform transform = Source.transform;
            Vector3 center = transform.InverseTransformPoint(worldPoint);
            float radius = worldRadius / MaxScale(transform);
            float radiusSquared = radius * radius;
            Color target = UnitColor(channel);
            bool changed = false;

            for (int t = 0; t < triangles.Length; t += 3)
            {
                int i0 = triangles[t];
                int i1 = triangles[t + 1];
                int i2 = triangles[t + 2];
                Vector3 a = vertices[i0];
                Vector3 b = vertices[i1];
                Vector3 c = vertices[i2];

                // Skip triangles whose 3D box is out of the brush.
                if (DistanceSquaredToBox(center, a, b, c) >= radiusSquared)
                {
                    continue;
                }

                if (PaintTriangle(a, b, c, uv1[i0], uv1[i1], uv1[i2], center, radiusSquared, strength, target))
                {
                    changed = true;
                }
            }

            if (changed)
            {
                mask.SetPixels32(texels);
                mask.Apply(false);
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
            if (mask != null)
            {
                Object.Destroy(mask);
            }
            if (mesh != null)
            {
                Object.Destroy(mesh);
            }
        }

        // Paints the texels of one triangle that lie inside its UV area and inside the brush.
        private bool PaintTriangle(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc,
            Vector3 center, float radiusSquared, float strength, Color target)
        {
            float denom = (ub.x - ua.x) * (uc.y - ua.y) - (uc.x - ua.x) * (ub.y - ua.y);
            if (Mathf.Abs(denom) < 1e-12f)
            {
                return false; // zero area in UV space
            }

            float minX = Mathf.Min(ua.x, Mathf.Min(ub.x, uc.x));
            float maxX = Mathf.Max(ua.x, Mathf.Max(ub.x, uc.x));
            float minY = Mathf.Min(ua.y, Mathf.Min(ub.y, uc.y));
            float maxY = Mathf.Max(ua.y, Mathf.Max(ub.y, uc.y));

            int x0 = Mathf.Clamp(Mathf.FloorToInt(minX * MaskSize - 0.5f), 0, MaskSize - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(maxX * MaskSize - 0.5f), 0, MaskSize - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(minY * MaskSize - 0.5f), 0, MaskSize - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(maxY * MaskSize - 0.5f), 0, MaskSize - 1);

            bool changed = false;
            const float inside = -1e-4f;

            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    Vector2 uv = new Vector2((x + 0.5f) / MaskSize, (y + 0.5f) / MaskSize);

                    // Barycentric coordinates of the texel centre in the UV triangle.
                    float l1 = ((uv.x - ua.x) * (uc.y - ua.y) - (uc.x - ua.x) * (uv.y - ua.y)) / denom;
                    float l2 = ((ub.x - ua.x) * (uv.y - ua.y) - (uv.x - ua.x) * (ub.y - ua.y)) / denom;
                    float l0 = 1f - l1 - l2;
                    if (l0 < inside || l1 < inside || l2 < inside)
                    {
                        continue;
                    }

                    // Where this texel sits on the part, to measure the brush in metres.
                    Vector3 position = a * l0 + b * l1 + c * l2;
                    float distanceSquared = (position - center).sqrMagnitude;
                    if (distanceSquared >= radiusSquared)
                    {
                        continue;
                    }

                    float falloff = 1f - distanceSquared / radiusSquared;
                    int index = y * MaskSize + x;
                    texels[index] = Blend(texels[index], target, strength * falloff);
                    changed = true;
                }
            }

            return changed;
        }

        // Moves the four weights towards the target channel. The weights stay between 0 and 1 and sum to at most 1.
        private static Color32 Blend(Color32 current, Color target, float amount)
        {
            return new Color32(
                ToByte(Mathf.Lerp(current.r / 255f, target.r, amount)),
                ToByte(Mathf.Lerp(current.g / 255f, target.g, amount)),
                ToByte(Mathf.Lerp(current.b / 255f, target.b, amount)),
                ToByte(Mathf.Lerp(current.a / 255f, target.a, amount)));
        }

        private static byte ToByte(float value)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(value * 255f), 0, 255);
        }

        private static float DistanceSquaredToBox(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 min = Vector3.Min(a, Vector3.Min(b, c));
            Vector3 max = Vector3.Max(a, Vector3.Max(b, c));
            Vector3 nearest = new Vector3(
                Mathf.Clamp(point.x, min.x, max.x),
                Mathf.Clamp(point.y, min.y, max.y),
                Mathf.Clamp(point.z, min.z, max.z));
            return (nearest - point).sqrMagnitude;
        }

        private static int[] AllTriangles(Mesh mesh)
        {
            var triangles = new System.Collections.Generic.List<int>();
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
