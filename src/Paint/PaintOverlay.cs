using UnityEngine;

namespace VesselPainter.Paint
{
    // A paint layer on one MeshRenderer of a part. The overlay has its own copy of the source mesh, with one colour
    // per vertex that holds the four paint weights (R, G, B, A). The source mesh, renderer and material are not changed.
    public class PaintOverlay
    {
        public const string ObjectName = "VesselPainterOverlay";

        public readonly MeshRenderer Source;

        private readonly GameObject overlayObject;
        private readonly Material material;
        private readonly Mesh mesh;
        private readonly Color[] weights;

        public PaintOverlay(MeshRenderer source, Shader shader, Color[] palette)
        {
            Source = source;

            Mesh sourceMesh = source.GetComponent<MeshFilter>().sharedMesh;
            mesh = Object.Instantiate(sourceMesh);
            mesh.name = "VesselPainterOverlayMesh";
            weights = new Color[mesh.vertexCount];
            mesh.colors = weights;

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

            Vector3[] vertices = MeshPicker.Vertices(Source.GetComponent<MeshFilter>().sharedMesh);
            if (vertices.Length != weights.Length)
            {
                return;
            }

            Transform transform = Source.transform;
            Color target = UnitColor(channel);
            float radiusSquared = worldRadius * worldRadius;
            bool changed = false;

            for (int i = 0; i < vertices.Length; i++)
            {
                float distanceSquared = (transform.TransformPoint(vertices[i]) - worldPoint).sqrMagnitude;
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
