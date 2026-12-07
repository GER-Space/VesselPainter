using UnityEngine;

namespace VesselPainter.Paint
{
    // A paint layer drawn on top of one MeshRenderer of a part. The overlay is a child object
    // that shares the source mesh, so the original renderer, mesh and material are never touched.
    public class PaintOverlay
    {
        public const string ObjectName = "VesselPainterOverlay";

        public readonly MeshRenderer Source;
        public readonly PaintMask Mask;

        // metres of surface per UV unit on the source mesh, used to turn a brush size in metres into UV units
        public readonly float MetersPerUv;

        private readonly GameObject overlayObject;
        private readonly Material material;

        public PaintOverlay(MeshRenderer source, Shader shader, Color[] palette)
        {
            Source = source;
            Mask = new PaintMask();
            MetersPerUv = UvPicker.MetersPerUv(source);

            overlayObject = new GameObject(ObjectName);
            overlayObject.layer = source.gameObject.layer;
            overlayObject.transform.SetParent(source.transform, false);

            var sourceFilter = source.GetComponent<MeshFilter>();
            var filter = overlayObject.AddComponent<MeshFilter>();
            filter.sharedMesh = sourceFilter.sharedMesh;

            var renderer = overlayObject.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            material = new Material(shader)
            {
                // Some KSP config code recolours parts by matching material names; keep this name unique.
                name = "VesselPainterOverlay"
            };
            material.SetTexture("_Mask", Mask.Texture);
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
            if (Mask.Texture != null)
            {
                Object.Destroy(Mask.Texture);
            }
        }
    }
}
