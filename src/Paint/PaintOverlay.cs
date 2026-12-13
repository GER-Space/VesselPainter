using System.Collections.Generic;
using UnityEngine;

namespace VesselPainter.Paint
{
    // A paint layer on one MeshRenderer of a part. The overlay has its own copy of the source mesh with a second UV set
    // (UV1, laid out by UvLayout) and a mask texture that holds the four paint weights (R, G, B, A) per texel.
    // The source mesh, renderer and material are not changed.
    public class PaintOverlay
    {
        public const string ObjectName = "VesselPainterOverlay";

        // Channel for the eraser: takes all four weights back to zero.
        public const int EraseChannel = 4;

        // Brush shapes. Round is measured in 3D. The others are measured along two axes per brush point (given in world
        // space; the tool passes the screen's axes) and reach no further than the radius at right angles to them.
        public enum BrushShape { Round, Square, Diamond, Star, Line, Dots }

        // Line: an upright bar through the brush (from -1 to 1 along its up axis) whose thickness is one fifth of its length.
        // Dots: that bar cut into five equal pieces with the second and fourth left out, so three squares remain, one above
        // the other. On a line, whose direction is the brush's sideways axis, they stand across the line: the line shape
        // paints a wide stripe and the dots three parallel stripes.
        public const float BarHalfThickness = 0.2f;

        // Surface projection: view rays flatter than this to a surface (cosine of the angle to its normal) are treated as
        // this flat, so a surface seen almost edge-on stretches the brush at most about four times.
        private const float MinProjectionCosine = 0.25f;

        // Surface projection fades the paint out where the surface turns away from the camera: full up to 70 degrees between
        // its normal and the view, nothing from 85 degrees (cosines of those angles).
        private const float FadeStartCosine = 0.3420f;

        // A point paints texels whose normal is turned up to about 107 degrees from its own: a stamp at a joint or on an
        // edge still covers the neighbouring part or side face (about 90 degrees, e.g. a wing root on a fuselage), but not
        // the far side of a thin part (about 180 degrees). Requiring the same hemisphere (90 degrees) left joints unpainted.
        private const float MinNormalAgreement = -0.3f;
        private const float FadeEndCosine = 0.0872f;

        private static float SmoothStep(float from, float to, float x)
        {
            float t = Mathf.Clamp01((x - from) / (to - from));
            return t * t * (3f - 2f * t);
        }
        public static readonly float[] DotCentres = { -0.8f, 0f, 0.8f };

        // A regular five-pointed star: the inner corners lie at this fraction of the outer radius.
        public const float StarInnerRadius = 0.381966f;

        // The brush in the mesh's own space: shape and radius, and for the shapes other than round, the axes of each brush
        // point (in the surface's plane, and the normal as Depth).
        private struct Brush
        {
            public BrushShape Shape;
            public float Radius;
            public float RadiusSquared;
            public Vector3[] Right;
            public Vector3[] Up;
            public Vector3[] Depth;
            // Surface projection (see PaintPath): Depth holds each point's surface normal and View the view direction.
            public bool Projected;
            public Vector3 View;
            // Each point's surface normal (both modes, when given): a texel is painted by a point only when its own
            // surface faces about the same way, so a stamp on the top of a thin wing does not reach the bottom.
            public Vector3[] Normals;
        }

        // Mask resolution in texels, square. Detail is set by this, not by the vertex count of the part.
        private const int MaskSize = 512;

        // Distance between brush stamps along a stroke, as a fraction of the brush radius.
        private const float StampSpacing = 0.5f;

        public readonly MeshRenderer Source;

        private readonly GameObject overlayObject;
        // One material per submesh of the source mesh, so every submesh is drawn and each takes the normal map and
        // specular settings of the source material it covers. All of them share the mask.
        private readonly Material[] materials;
        private readonly Mesh mesh;
        private readonly Texture2D mask;
        private Color32[] texels;
        private readonly Vector3[] vertices;
        private readonly Vector2[] uv1;
        private readonly int[] triangles;
        private readonly MeshLayout layout;

        // Strongest weight each texel has received during the current stroke. Cleared when the stroke ends.
        private float[] strokeCover;

        // Where this overlay is kept in the paint cache: the part's key in the craft and the renderer's path in the part.
        public uint CraftId;
        public string PartKey;
        public string RendererPath;

        // True when the mask has changed since it was last saved.
        public bool Dirty { get; private set; }

        // The overlay's own object and material. KSP copies a part with Instantiate, which copies the overlay object
        // too; the copy still uses this material, which is how the copy is traced back to this overlay.
        public GameObject OverlayObject { get { return overlayObject; } }
        public Material Material { get { return materials[0]; } }

        // The triangles, vertices and UV1 layout of a source mesh. Parts of the same type, symmetry copies and every load of
        // a craft share their meshes, so the layout is worked out once per mesh. The arrays are only read, never changed.
        private class MeshLayout
        {
            public int[] Triangles;
            public Vector3[] Vertices;
            public Vector2[] Uv1;
            // Vertex normals in the mesh's own space, or null when the mesh has none (surface projection uses them).
            public Vector3[] Normals;

            // Set when the layout split vertices shared by islands that were moved apart (see UvLayout.Result): the
            // original vertex of every vertex of the overlay mesh, and the number of triangle indices of each submesh,
            // in the order of Triangles.
            public int[] VertexSource;
            public int[] SubMeshLengths;

            // Worked out when area fill first needs them:
            // per triangle, the triangles that share an edge at the same position (so UV seams do not split the surface)
            public int[][] Neighbours;
            // per mask texel, whether any triangle's UV1 area covers it
            public bool[] Covered;
        }

        private static readonly Dictionary<Mesh, MeshLayout> layouts = new Dictionary<Mesh, MeshLayout>();

        private static MeshLayout LayoutFor(Mesh sourceMesh)
        {
            MeshLayout layout;
            if (layouts.TryGetValue(sourceMesh, out layout))
            {
                return layout;
            }

            // Meshes made at run time (fairings, procedural parts) are destroyed again; drop their layouts.
            if (layouts.Count > 0 && layouts.Count % 64 == 0)
            {
                var gone = new List<Mesh>();
                foreach (Mesh key in layouts.Keys)
                {
                    if (key == null)
                    {
                        gone.Add(key);
                    }
                }
                foreach (Mesh key in gone)
                {
                    layouts.Remove(key);
                }
            }

            Vector2[] uv0 = sourceMesh.uv;
            if (uv0.Length != sourceMesh.vertexCount)
            {
                uv0 = new Vector2[sourceMesh.vertexCount];
            }
            int[] triangles = AllTriangles(sourceMesh);
            UvLayout.Result result = UvLayout.Build(uv0, triangles);
            Vector3[] vertices = sourceMesh.vertices;
            Vector3[] normals = sourceMesh.normals;
            if (normals.Length != vertices.Length)
            {
                normals = null;
            }
            layout = new MeshLayout
            {
                Triangles = result.Triangles ?? triangles,
                Vertices = result.VertexSource != null ? Gather(vertices, result.VertexSource) : vertices,
                Normals = normals != null && result.VertexSource != null ? Gather(normals, result.VertexSource) : normals,
                Uv1 = result.Uv,
                VertexSource = result.VertexSource
            };
            if (result.VertexSource != null)
            {
                layout.SubMeshLengths = new int[sourceMesh.subMeshCount];
                for (int s = 0; s < sourceMesh.subMeshCount; s++)
                {
                    layout.SubMeshLengths[s] = (int)sourceMesh.GetIndexCount(s);
                }
            }
            layouts[sourceMesh] = layout;
            return layout;
        }

        private static T[] Gather<T>(T[] values, int[] source)
        {
            var gathered = new T[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                gathered[i] = values[source[i]];
            }
            return gathered;
        }

        // Gives the overlay's copy of the mesh the split vertices of the layout: every vertex attribute is copied from the
        // vertex it came from, and each submesh gets its triangles with the copies. Only our copy changes.
        private static void SplitMesh(Mesh mesh, MeshLayout layout)
        {
            int[] source = layout.VertexSource;
            Vector3[] normals = mesh.normals;
            Vector4[] tangents = mesh.tangents;
            Vector2[] uv = mesh.uv;
            Color32[] colors = mesh.colors32;
            int originalCount = mesh.vertexCount;

            if (source.Length > 65535)
            {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.vertices = layout.Vertices;
            if (normals.Length == originalCount)
            {
                mesh.normals = Gather(normals, source);
            }
            if (tangents.Length == originalCount)
            {
                mesh.tangents = Gather(tangents, source);
            }
            if (uv.Length == originalCount)
            {
                mesh.uv = Gather(uv, source);
            }
            if (colors.Length == originalCount)
            {
                mesh.colors32 = Gather(colors, source);
            }

            int start = 0;
            for (int s = 0; s < layout.SubMeshLengths.Length; s++)
            {
                var part = new int[layout.SubMeshLengths[s]];
                System.Array.Copy(layout.Triangles, start, part, 0, part.Length);
                mesh.SetTriangles(part, s, false);
                start += part.Length;
            }
            mesh.RecalculateBounds();
        }

        public PaintOverlay(MeshRenderer source, Shader shader, Color[] palette)
        {
            Source = source;

            Mesh sourceMesh = source.GetComponent<MeshFilter>().sharedMesh;

            mesh = Object.Instantiate(sourceMesh);
            mesh.name = "VesselPainterOverlayMesh";

            layout = LayoutFor(sourceMesh);
            triangles = layout.Triangles;
            uv1 = layout.Uv1;
            vertices = layout.Vertices;
            if (layout.VertexSource != null)
            {
                SplitMesh(mesh, layout);
            }
            mesh.SetUVs(1, uv1);

            // The shader lights the paint with a normal in tangent space, which needs tangents. Models without a normal map
            // are sometimes exported without them; work them out on this copy (the part's own mesh is not changed).
            if (mesh.tangents.Length != mesh.vertexCount && mesh.normals.Length == mesh.vertexCount && mesh.uv.Length == mesh.vertexCount)
            {
                mesh.RecalculateTangents();
            }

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

            Material[] sourceMaterials = source.sharedMaterials;
            materials = new Material[Mathf.Max(1, mesh.subMeshCount)];
            for (int i = 0; i < materials.Length; i++)
            {
                materials[i] = new Material(shader)
                {
                    // Some KSP config code recolours parts by matching material names; keep this name unique.
                    name = ObjectName
                };
                materials[i].SetTexture("_MaskTex", mask);
                CopySurface(sourceMaterials != null && i < sourceMaterials.Length ? sourceMaterials[i] : null, materials[i]);
            }
            renderer.sharedMaterials = materials;

            SetPalette(palette);
        }

        // Takes the surface detail of the part's materials again, after a part variant changed them.
        public void RefreshSurface()
        {
            if (Source == null)
            {
                return;
            }

            Material[] sourceMaterials = Source.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                CopySurface(sourceMaterials != null && i < sourceMaterials.Length ? sourceMaterials[i] : null, materials[i]);
            }
        }

        // A normal map that leaves the surface flat: alpha 0.5 and green 0.5, which the shader reads as DXT5nm (x from
        // alpha, y from green), so flat. Red is 1, so it is also flat for Unity's own UnpackNormal (x = red times alpha). An earlier texture with x away from 0.5 tilted the normals and made parts
        // without a normal map (such as nose cones) look dented.
        private static Texture2D flatNormal;

        private static Texture2D FlatNormal()
        {
            if (flatNormal == null)
            {
                flatNormal = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { name = "VesselPainterFlatNormal" };
                flatNormal.SetPixel(0, 0, new Color(1f, 0.5f, 1f, 0.5f));
                flatNormal.Apply(false);
            }
            return flatNormal;
        }

        // Takes the surface detail of the part's own material, so the paint follows its bumps and shine:
        //   normal map: _BumpMap, with its tiling and offset (KSP/Bumped, KSP/Bumped Specular, Unity Standard, ...)
        //   specular:   _SpecColor (or _SpecTint) and _Shininess. The gloss is the alpha of _MainTex for KSP/Specular and
        //               KSP/Bumped Specular, or the brightness of _SpecMap for KSP/Bumped Specular (Mapped). Shaders that
        //               use the alpha of _MainTex for transparency give no gloss.
        // Everything is reset first, so a material without these (or a variant that drops them) gives a flat surface
        // without specular.
        // Materials whose surface settings were already written to the log (see LogSurface).
        private static readonly HashSet<string> loggedSurfaces = new HashSet<string>();

        private static void CopySurface(Material from, Material to)
        {
            LogSurface(from);
            to.SetTexture("_BumpMap", FlatNormal());
            to.SetTextureScale("_BumpMap", Vector2.one);
            to.SetTextureOffset("_BumpMap", Vector2.zero);
            to.SetTexture("_GlossTex", Texture2D.whiteTexture);
            to.SetTextureScale("_GlossTex", Vector2.one);
            to.SetTextureOffset("_GlossTex", Vector2.zero);
            to.SetFloat("_GlossFromRgb", 0f);
            to.SetColor("_SpecColor", Color.black);
            if (from == null)
            {
                return;
            }

            if (from.HasProperty("_BumpMap") && from.GetTexture("_BumpMap") != null)
            {
                to.SetTexture("_BumpMap", from.GetTexture("_BumpMap"));
                to.SetTextureScale("_BumpMap", from.GetTextureScale("_BumpMap"));
                to.SetTextureOffset("_BumpMap", from.GetTextureOffset("_BumpMap"));
            }

            string shaderName = from.shader != null ? from.shader.name : "";
            bool alphaIsGloss = shaderName.Contains("Specular") && !shaderName.Contains("Alpha") && !shaderName.Contains("Transparent")
                && !shaderName.Contains("Cutoff");
            string specColor = from.HasProperty("_SpecColor") ? "_SpecColor" : from.HasProperty("_SpecTint") ? "_SpecTint" : null;
            if (specColor != null && from.HasProperty("_Shininess"))
            {
                to.SetColor("_SpecColor", from.GetColor(specColor));
                to.SetFloat("_Shininess", from.GetFloat("_Shininess"));
                if (from.HasProperty("_SpecMap") && from.GetTexture("_SpecMap") != null)
                {
                    // Mapped specular: a separate specular map, read as brightness.
                    to.SetTexture("_GlossTex", from.GetTexture("_SpecMap"));
                    to.SetTextureScale("_GlossTex", from.GetTextureScale("_SpecMap"));
                    to.SetTextureOffset("_GlossTex", from.GetTextureOffset("_SpecMap"));
                    to.SetFloat("_GlossFromRgb", 1f);
                }
                else if (alphaIsGloss && from.HasProperty("_MainTex") && from.GetTexture("_MainTex") != null)
                {
                    to.SetTexture("_GlossTex", from.GetTexture("_MainTex"));
                    to.SetTextureScale("_GlossTex", from.GetTextureScale("_MainTex"));
                    to.SetTextureOffset("_GlossTex", from.GetTextureOffset("_MainTex"));
                }
            }
        }

        // Sends the current pixels and palette to the GPU again. Used after a restore, once the part is set up.
        public void Refresh(Color[] palette)
        {
            if (mask == null || texels == null)
            {
                return;
            }

            SetPalette(palette);
            mask.SetPixels32(texels);
            mask.Apply(false);
        }

        public void SetPalette(Color[] palette)
        {
            foreach (Material material in materials)
            {
                material.SetColor("_Color0", palette[0]);
                material.SetColor("_Color1", palette[1]);
                material.SetColor("_Color2", palette[2]);
                material.SetColor("_Color3", palette[3]);
            }
        }

        // Paints a straight stroke from one world point to another, with brush stamps along the way.
        public void PaintSegment(Vector3 worldFrom, Vector3 worldTo, int channel, float worldRadius, float strength)
        {
            float spacing = Mathf.Max(worldRadius * StampSpacing, 1e-4f);
            int count = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(worldFrom, worldTo) / spacing));

            var stamps = new Vector3[count + 1];
            for (int i = 0; i <= count; i++)
            {
                stamps[i] = Vector3.Lerp(worldFrom, worldTo, (float)i / count);
            }

            PaintPath(stamps, channel, worldRadius, strength);
        }

        // Paints around each world point within worldRadius (metres on the part), fading out towards the edge.
        // A texel takes its weight from the nearest point, so overlapping stamps do not build up extra paint.
        // The brush is measured on the 3D surface, so its size is the same on every part, whatever the UV scale.
        // Only texels inside a triangle's UV area are painted, so paint never bleeds into another island.
        // stroke: a drag stroke. A texel is raised only to the strongest value it has during the stroke, so frames that
        // overlap do not add paint on top of each other, and the stroke is painted at the cursor straight away.
        // Otherwise (line): each texel takes its weight from the nearest point in one call.
        // hardness: the part of the radius painted at full strength (0 fades from the centre, 1 is a hard edge); the rest
        // fades out smoothly to the edge.
        // selection: when set, only texels inside it are painted. selectionMap takes a world point of this mesh to where the
        // selection is tested: identity, or for a mirror-mode copy the way back to the side the stroke was made on, so the
        // copy uses the mirrored selection.
        // shape, worldRights, worldUps: the brush shape and, for the shapes other than round, the two axes of each brush
        // point in world space (one entry per point).
        // Surface projection (worldNormals and viewDirection set): each point's axes lie in the plane of its surface
        // (normal worldNormals[i]). A texel is measured where the view ray through it meets that plane, so the brush keeps
        // its true shape on the surface it was aimed at and continues across neighbouring parts as seen from the camera;
        // its depth is measured along the view ray. Every shape, round too, is measured this way, and only triangles that
        // face the camera are painted. Without them, the axes are used as given (screen axes) and round is a 3D distance.
        public void PaintPath(Vector3[] worldPoints, int channel, float worldRadius, float strength, bool stroke = false, float hardness = 0.8f,
            PaintSelection selection = null, Matrix4x4? selectionMap = null,
            BrushShape shape = BrushShape.Round, Vector3[] worldRights = null, Vector3[] worldUps = null,
            Vector3[] worldNormals = null, Vector3 viewDirection = default(Vector3), bool projectAlongView = false,
            Vector3? worldEye = null)
        {
            if (channel < 0 || channel > EraseChannel || strength <= 0f || worldRadius <= 0f || worldPoints.Length == 0)
            {
                return;
            }

            if (stroke && strokeCover == null)
            {
                strokeCover = new float[MaskSize * MaskSize];
            }

            Transform transform = Source.transform;
            var centers = new Vector3[worldPoints.Length];
            for (int i = 0; i < worldPoints.Length; i++)
            {
                centers[i] = transform.InverseTransformPoint(worldPoints[i]);
            }

            float radius = worldRadius / MaxScale(transform);
            var brush = new Brush { Shape = shape, Radius = radius, RadiusSquared = radius * radius };
            float reach = radius;
            bool projected = projectAlongView && worldNormals != null && worldNormals.Length == worldPoints.Length && viewDirection != Vector3.zero
                && worldRights != null && worldUps != null && worldRights.Length == worldPoints.Length && worldUps.Length == worldPoints.Length;
            // Mirrored transforms flip the winding, so the facing test turns round with them.
            Vector3 lossy = transform.lossyScale;
            float handedness = lossy.x * lossy.y * lossy.z < 0f ? -1f : 1f;
            Vector3 viewLocal = Vector3.zero;
            if (projected)
            {
                brush.Projected = true;
                brush.Right = new Vector3[worldPoints.Length];
                brush.Up = new Vector3[worldPoints.Length];
                brush.Depth = new Vector3[worldPoints.Length];
                Matrix4x4 normalToLocal = transform.localToWorldMatrix.transpose;
                for (int i = 0; i < worldPoints.Length; i++)
                {
                    brush.Right[i] = transform.InverseTransformDirection(worldRights[i]).normalized;
                    brush.Up[i] = transform.InverseTransformDirection(worldUps[i]).normalized;
                    brush.Depth[i] = normalToLocal.MultiplyVector(worldNormals[i]).normalized;
                }
                viewLocal = transform.InverseTransformVector(viewDirection).normalized;
                brush.View = viewLocal;
                reach = radius * 2f; // the projection stretches the footprint on surfaces at an angle
            }
            else if (shape != BrushShape.Round && worldRights != null && worldUps != null
                && worldRights.Length == worldPoints.Length && worldUps.Length == worldPoints.Length)
            {
                brush.Right = new Vector3[worldPoints.Length];
                brush.Up = new Vector3[worldPoints.Length];
                brush.Depth = new Vector3[worldPoints.Length];
                for (int i = 0; i < worldPoints.Length; i++)
                {
                    brush.Right[i] = transform.InverseTransformDirection(worldRights[i]).normalized;
                    brush.Up[i] = transform.InverseTransformDirection(worldUps[i]).normalized;
                    brush.Depth[i] = Vector3.Cross(brush.Right[i], brush.Up[i]).normalized;
                }
                reach = radius * 1.4143f; // the corners of a square reach this far
            }
            else
            {
                brush.Shape = BrushShape.Round;
            }
            float radiusSquared = reach * reach;
            float facing = handedness;

            // Surface normals at the brush points, for the texel normal test (both modes).
            if (worldNormals != null && worldNormals.Length == worldPoints.Length)
            {
                brush.Normals = new Vector3[worldPoints.Length];
                Matrix4x4 normalToLocal = transform.localToWorldMatrix.transpose;
                for (int i = 0; i < worldPoints.Length; i++)
                {
                    brush.Normals[i] = normalToLocal.MultiplyVector(worldNormals[i]).normalized;
                }
            }
            bool needTexelNormals = projected || brush.Normals != null;

            // The camera in the mesh's space: triangles facing away from it are not painted (both modes), so paint does
            // not go through thin parts to their far side.
            bool cull = worldEye.HasValue || projected;
            Vector3 eyeLocal = worldEye.HasValue ? transform.InverseTransformPoint(worldEye.Value) : Vector3.zero;
            Color target = UnitColor(channel);
            bool changed = false;
            Matrix4x4 toSelection = SelectionMatrix(selectionMap);

            // Long lines have many brush points. Triangles outside the box around all of them are skipped at once, and
            // each remaining triangle is painted with only the points that can reach it.
            Vector3 pointsMin = centers[0];
            Vector3 pointsMax = centers[0];
            foreach (Vector3 center in centers)
            {
                pointsMin = Vector3.Min(pointsMin, center);
                pointsMax = Vector3.Max(pointsMax, center);
            }
            Vector3 reachVector = new Vector3(reach, reach, reach);
            pointsMin -= reachVector;
            pointsMax += reachVector;
            var near = new int[centers.Length];

            for (int t = 0; t < triangles.Length; t += 3)
            {
                int i0 = triangles[t];
                int i1 = triangles[t + 1];
                int i2 = triangles[t + 2];
                Vector3 a = vertices[i0];
                Vector3 b = vertices[i1];
                Vector3 c = vertices[i2];

                // Skip triangles whose 3D box is out of reach of every brush point.
                Vector3 triMin = Vector3.Min(a, Vector3.Min(b, c));
                Vector3 triMax = Vector3.Max(a, Vector3.Max(b, c));
                if (triMax.x < pointsMin.x || triMin.x > pointsMax.x || triMax.y < pointsMin.y || triMin.y > pointsMax.y
                    || triMax.z < pointsMin.z || triMin.z > pointsMax.z)
                {
                    continue;
                }
                int nearCount = PointsNearBox(centers, triMin, triMax, radiusSquared, near);
                if (nearCount == 0)
                {
                    continue;
                }

                // Only triangles that face the camera are painted, so paint does not go through to the back.
                Vector3 faceNormal = Vector3.Cross(b - a, c - a);
                if (cull)
                {
                    Vector3 sight = worldEye.HasValue ? a - eyeLocal : viewLocal;
                    if (facing * Vector3.Dot(faceNormal, sight) >= 0f)
                    {
                        continue;
                    }
                }

                // The smooth surface normal at each texel (vertex normals, or the face's) for the texel normal test.
                Vector3 na = Vector3.zero, nb = Vector3.zero, nc = Vector3.zero;
                if (needTexelNormals)
                {
                    Vector3[] meshNormals = layout.Normals;
                    if (meshNormals != null)
                    {
                        na = meshNormals[i0];
                        nb = meshNormals[i1];
                        nc = meshNormals[i2];
                    }
                    else
                    {
                        na = nb = nc = faceNormal.normalized * facing;
                    }
                }

                // With a selection, the triangle's normal tells whether it faces the selection's camera.
                Vector3 normal = selection != null ? toSelection.MultiplyVector(Vector3.Cross(b - a, c - a)) : Vector3.zero;
                if (PaintTriangle(a, b, c, uv1[i0], uv1[i1], uv1[i2], na, nb, nc, centers, near, nearCount, reach, brush, strength, target, stroke,
                    hardness, selection, toSelection, normal))
                {
                    changed = true;
                }
            }

            if (changed)
            {
                mask.SetPixels32(texels);
                mask.Apply(false);
                Dirty = true;
            }
        }

        // Removes all paint.
        public void Clear()
        {
            texels = new Color32[MaskSize * MaskSize];
            mask.SetPixels32(texels);
            mask.Apply(false);
            Dirty = true;
        }

        // True when no texel has any paint.
        public bool IsEmpty()
        {
            for (int i = 0; i < texels.Length; i++)
            {
                Color32 t = texels[i];
                if (t.r != 0 || t.g != 0 || t.b != 0 || t.a != 0)
                {
                    return false;
                }
            }
            return true;
        }

        // Area fill: fills the connected surface of this mesh around a world point with a layer (or erases it). Triangles
        // are connected when they share an edge at the same position, so the fill crosses UV seams but stops where the
        // mesh itself is split. The filled texels are grown two texels into unused mask space, so no unpainted lines show
        // at the seams. Triangles in 'filled' are skipped and the filled ones are added, so symmetric copies of one click
        // do not fill the same surface twice. Returns false when nothing was filled.
        public bool FillRegion(Vector3 worldPoint, int channel, float strength, HashSet<int> filled,
            PaintSelection selection = null, Matrix4x4? selectionMap = null)
        {
            if (channel < 0 || channel > EraseChannel || strength <= 0f || triangles.Length == 0)
            {
                return false;
            }

            float distance;
            int seed = NearestTriangle(layout, Source.transform.InverseTransformPoint(worldPoint), out distance);
            if (seed < 0 || filled.Contains(seed))
            {
                return false;
            }

            int[][] neighbours = Neighbours(layout);
            var region = new List<int> { seed };
            filled.Add(seed);
            for (int i = 0; i < region.Count; i++)
            {
                foreach (int next in neighbours[region[i]])
                {
                    if (filled.Add(next))
                    {
                        region.Add(next);
                    }
                }
            }

            Color target = UnitColor(channel);
            var painted = new bool[MaskSize * MaskSize];
            Matrix4x4 toSelection = SelectionMatrix(selectionMap);
            bool any = false;
            foreach (int t in region)
            {
                Vector3 a = vertices[triangles[t * 3]];
                Vector3 b = vertices[triangles[t * 3 + 1]];
                Vector3 c = vertices[triangles[t * 3 + 2]];
                Vector3 normal = selection != null ? toSelection.MultiplyVector(Vector3.Cross(b - a, c - a)) : Vector3.zero;
                Rasterize(uv1[triangles[t * 3]], uv1[triangles[t * 3 + 1]], uv1[triangles[t * 3 + 2]], delegate (int index, float l0, float l1, float l2)
                {
                    if (painted[index])
                    {
                        return;
                    }
                    if (selection != null && !selection.Contains(toSelection.MultiplyPoint3x4(a * l0 + b * l1 + c * l2), normal))
                    {
                        return;
                    }
                    painted[index] = true;
                    texels[index] = Blend(texels[index], target, strength);
                    any = true;
                });
            }
            if (!any)
            {
                return false;
            }
            Dilate(painted, Covered(layout), 2);

            mask.SetPixels32(texels);
            mask.Apply(false);
            Dirty = true;
            return true;
        }

        // Writes once per material what the paint takes from it, to find out why paint on a part is lit differently
        // from the part itself: shader, normal map and gloss textures with format, size and tiling, specular values.
        private static void LogSurface(Material from)
        {
            if (from == null)
            {
                return;
            }

            string shaderName = from.shader != null ? from.shader.name : "(no shader)";
            if (!loggedSurfaces.Add(from.name + "|" + shaderName))
            {
                return;
            }

            var text = new System.Text.StringBuilder();
            text.Append("surface: material ").Append(from.name).Append(", shader ").Append(shaderName);
            foreach (string property in new[] { "_MainTex", "_BumpMap", "_SpecMap", "_Emissive" })
            {
                if (!from.HasProperty(property))
                {
                    continue;
                }

                Texture texture = from.GetTexture(property);
                text.Append("; ").Append(property).Append(' ');
                if (texture == null)
                {
                    text.Append("none");
                    continue;
                }

                Texture2D texture2D = texture as Texture2D;
                text.Append(texture.name).Append(' ').Append(texture.width).Append('x').Append(texture.height);
                if (texture2D != null)
                {
                    text.Append(' ').Append(texture2D.format);
                }
                text.Append(" tiling ").Append(from.GetTextureScale(property)).Append(" offset ").Append(from.GetTextureOffset(property));
            }
            foreach (string property in new[] { "_Color", "_SpecColor", "_SpecTint", "_Shininess", "_Opacity", "_RimFalloff" })
            {
                if (!from.HasProperty(property))
                {
                    continue;
                }

                text.Append("; ").Append(property).Append(' ');
                if (property == "_Shininess" || property == "_Opacity" || property == "_RimFalloff")
                {
                    text.Append(from.GetFloat(property));
                }
                else
                {
                    text.Append(from.GetColor(property));
                }
            }
            text.Append("; keywords ").Append(string.Join(" ", from.shaderKeywords));
            Log.UserInfo(text.ToString());
        }

        // From the mesh's own space to the space the selection is tested in (world, or mapped back for a mirror copy).
        private Matrix4x4 SelectionMatrix(Matrix4x4? selectionMap)
        {
            Matrix4x4 localToWorld = Source.transform.localToWorldMatrix;
            return selectionMap.HasValue ? selectionMap.Value * localToWorld : localToWorld;
        }

        // Distance from a world point to the surface of a renderer's mesh, in metres. Uses the cached layout, so no overlay
        // is needed.
        public static float DistanceToMesh(MeshRenderer renderer, Vector3 worldPoint)
        {
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable)
            {
                return float.MaxValue;
            }

            float distance;
            NearestTriangle(LayoutFor(filter.sharedMesh), renderer.transform.InverseTransformPoint(worldPoint), out distance);
            return distance * MaxScale(renderer.transform);
        }

        // The triangle closest to a point in the mesh's own space, and the distance to it.
        private static int NearestTriangle(MeshLayout layout, Vector3 local, out float distance)
        {
            int best = -1;
            float bestSquared = float.MaxValue;
            int[] tris = layout.Triangles;
            Vector3[] verts = layout.Vertices;
            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector3 closest = ClosestPointOnTriangle(local, verts[tris[t]], verts[tris[t + 1]], verts[tris[t + 2]]);
                float squared = (closest - local).sqrMagnitude;
                if (squared < bestSquared)
                {
                    bestSquared = squared;
                    best = t / 3;
                }
            }
            distance = best >= 0 ? Mathf.Sqrt(bestSquared) : float.MaxValue;
            return best;
        }

        // Closest point to p on triangle abc (Ericson, Real-Time Collision Detection, 5.1.5).
        private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));

            float denom = 1f / (va + vb + vc);
            return a + ab * (vb * denom) + ac * (vc * denom);
        }

        // Vertex positions closer than this (in the mesh's own units) count as the same point.
        private const float WeldStep = 1e-4f;

        private static int[][] Neighbours(MeshLayout layout)
        {
            if (layout.Neighbours != null)
            {
                return layout.Neighbours;
            }

            Vector3[] verts = layout.Vertices;
            int[] tris = layout.Triangles;

            // One id per position, so vertices split for UV seams or normals join again.
            var ids = new Dictionary<Vector3Int, int>(verts.Length, WeldComparer.Instance);
            var welded = new int[verts.Length];
            for (int v = 0; v < verts.Length; v++)
            {
                var key = new Vector3Int(Mathf.RoundToInt(verts[v].x / WeldStep), Mathf.RoundToInt(verts[v].y / WeldStep),
                    Mathf.RoundToInt(verts[v].z / WeldStep));
                int id;
                if (!ids.TryGetValue(key, out id))
                {
                    id = ids.Count;
                    ids[key] = id;
                }
                welded[v] = id;
            }

            int triCount = tris.Length / 3;
            var lists = new List<int>[triCount];
            for (int t = 0; t < triCount; t++)
            {
                lists[t] = new List<int>(3);
            }

            // The first triangle on an edge owns it; every later triangle on it is linked with the owner.
            var owner = new Dictionary<long, int>(tris.Length, UvLayout.EdgeKeyComparer.Instance);
            for (int t = 0; t < triCount; t++)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = welded[tris[t * 3 + e]];
                    int b = welded[tris[t * 3 + (e + 1) % 3]];
                    if (a == b)
                    {
                        continue;
                    }

                    long key = UvLayout.EdgeKey(a, b);
                    int other;
                    if (owner.TryGetValue(key, out other))
                    {
                        lists[t].Add(other);
                        lists[other].Add(t);
                    }
                    else
                    {
                        owner[key] = t;
                    }
                }
            }

            var neighbours = new int[triCount][];
            for (int t = 0; t < triCount; t++)
            {
                neighbours[t] = lists[t].ToArray();
            }
            layout.Neighbours = neighbours;
            return neighbours;
        }

        private sealed class WeldComparer : IEqualityComparer<Vector3Int>
        {
            public static readonly WeldComparer Instance = new WeldComparer();

            public bool Equals(Vector3Int a, Vector3Int b)
            {
                return a.x == b.x && a.y == b.y && a.z == b.z;
            }

            public int GetHashCode(Vector3Int k)
            {
                unchecked
                {
                    ulong h = (ulong)(uint)k.x * 0x9E3779B97F4A7C15UL;
                    h ^= (ulong)(uint)k.y * 0xC2B2AE3D27D4EB4FUL;
                    h ^= (ulong)(uint)k.z * 0x165667B19E3779F9UL;
                    return (int)(h ^ (h >> 32));
                }
            }
        }

        private static bool[] Covered(MeshLayout layout)
        {
            if (layout.Covered != null)
            {
                return layout.Covered;
            }

            var covered = new bool[MaskSize * MaskSize];
            int[] tris = layout.Triangles;
            Vector2[] uv = layout.Uv1;
            for (int t = 0; t < tris.Length; t += 3)
            {
                Rasterize(uv[tris[t]], uv[tris[t + 1]], uv[tris[t + 2]], delegate (int index, float l0, float l1, float l2) { covered[index] = true; });
            }
            layout.Covered = covered;
            return covered;
        }

        // Calls texel for every mask texel whose centre lies inside a UV triangle, with its barycentric coordinates.
        private static void Rasterize(Vector2 ua, Vector2 ub, Vector2 uc, System.Action<int, float, float, float> texel)
        {
            float denom = (ub.x - ua.x) * (uc.y - ua.y) - (uc.x - ua.x) * (ub.y - ua.y);
            if (Mathf.Abs(denom) < 1e-12f)
            {
                return;
            }

            int x0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ua.x, Mathf.Min(ub.x, uc.x)) * MaskSize - 0.5f), 0, MaskSize - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ua.x, Mathf.Max(ub.x, uc.x)) * MaskSize - 0.5f), 0, MaskSize - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ua.y, Mathf.Min(ub.y, uc.y)) * MaskSize - 0.5f), 0, MaskSize - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ua.y, Mathf.Max(ub.y, uc.y)) * MaskSize - 0.5f), 0, MaskSize - 1);
            const float inside = -1e-4f;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float u = (x + 0.5f) / MaskSize;
                    float v = (y + 0.5f) / MaskSize;
                    float l1 = ((u - ua.x) * (uc.y - ua.y) - (uc.x - ua.x) * (v - ua.y)) / denom;
                    float l2 = ((ub.x - ua.x) * (v - ua.y) - (u - ua.x) * (ub.y - ua.y)) / denom;
                    if (l1 >= inside && l2 >= inside && 1f - l1 - l2 >= inside)
                    {
                        texel(y * MaskSize + x, 1f - l1 - l2, l1, l2);
                    }
                }
            }
        }

        // Grows the painted texels into neighbouring texels that no triangle uses, copying their paint, so bilinear
        // filtering at the edge of a UV island does not pull in unpainted texels.
        private void Dilate(bool[] painted, bool[] covered, int passes)
        {
            for (int pass = 0; pass < passes; pass++)
            {
                var grown = new List<int>();
                var source = new List<int>();
                for (int y = 0; y < MaskSize; y++)
                {
                    for (int x = 0; x < MaskSize; x++)
                    {
                        int index = y * MaskSize + x;
                        if (painted[index] || covered[index])
                        {
                            continue;
                        }

                        int from = -1;
                        if (x > 0 && painted[index - 1]) from = index - 1;
                        else if (x < MaskSize - 1 && painted[index + 1]) from = index + 1;
                        else if (y > 0 && painted[index - MaskSize]) from = index - MaskSize;
                        else if (y < MaskSize - 1 && painted[index + MaskSize]) from = index + MaskSize;
                        if (from >= 0)
                        {
                            grown.Add(index);
                            source.Add(from);
                        }
                    }
                }
                for (int i = 0; i < grown.Count; i++)
                {
                    texels[grown[i]] = texels[source[i]];
                    painted[grown[i]] = true;
                }
            }
        }

        // Copy of the current mask pixels, for undo.
        public Color32[] SnapshotTexels()
        {
            return (Color32[])texels.Clone();
        }

        // Puts back pixels taken with SnapshotTexels and marks the mask as changed.
        public void RestoreTexels(Color32[] saved)
        {
            texels = (Color32[])saved.Clone();
            mask.SetPixels32(texels);
            mask.Apply(false);
            Dirty = true;
        }

        // Takes the paint of another overlay, for a part copied in the editor. Both use the same UV layout, because the
        // copy has the same mesh.
        public void CopyTexelsFrom(PaintOverlay other)
        {
            if (other == null || other.texels == null || other.texels.Length != texels.Length)
            {
                return;
            }

            RestoreTexels(other.texels);
        }

        public byte[] EncodeMask()
        {
            return mask.EncodeToPNG();
        }

        // Decodes the PNG into a temporary texture, then copies the pixels into the mask the same way painting does.
        // Loading straight into the mask replaced its data, so restored paint was not drawn after a second load.
        public void LoadMask(byte[] png)
        {
            var decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (!decoded.LoadImage(png) || decoded.width != MaskSize || decoded.height != MaskSize)
            {
                Log.UserWarning("mask load: not a " + MaskSize + "x" + MaskSize + " mask, " + decoded.width + "x" + decoded.height + " ignored");
                Object.Destroy(decoded);
                return;
            }

            texels = decoded.GetPixels32();
            Object.Destroy(decoded);
            mask.SetPixels32(texels);
            mask.Apply(false);

            Dirty = false;
        }

        public void ClearDirty()
        {
            Dirty = false;
        }

        // Called when a drag stroke ends, so the next stroke starts from nothing.
        public void ClearStrokeCover()
        {
            if (strokeCover != null)
            {
                System.Array.Clear(strokeCover, 0, strokeCover.Length);
            }
        }

        public void Destroy()
        {
            if (overlayObject != null)
            {
                Object.Destroy(overlayObject);
            }
            foreach (Material material in materials)
            {
                if (material != null)
                {
                    Object.Destroy(material);
                }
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
        // na, nb, nc: the vertex normals, used with surface projection (zero otherwise).
        private bool PaintTriangle(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 na, Vector3 nb, Vector3 nc,
            Vector3[] centers, int[] near, int nearCount, float reach, Brush brush, float strength, Color target, bool stroke, float hardness,
            PaintSelection selection, Matrix4x4 toSelection, Vector3 selectionNormal)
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

            // Only the brush's footprint in this triangle is visited, not the triangle's whole box in the mask. Large
            // triangles (wings are often a few big flat ones) otherwise cost most of the mask per brush stamp.
            if (!LimitToBrush(a, b, c, ua, ub, uc, centers, near, nearCount, reach, ref x0, ref x1, ref y0, ref y1))
            {
                return false;
            }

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

                    // The smooth normal at this texel. In surface projection it must face the camera (with a soft fade
                    // where the surface turns away, so there is no hard edge). In both modes it must face about the same
                    // way as a brush point's surface for that point to paint it (see MinNormalAgreement), which keeps
                    // paint off the far side of thin parts. (After TextureCraft's brush rasterizer.)
                    float fade = 1f;
                    Vector3 texelNormal = Vector3.zero;
                    if (brush.Normals != null || brush.Projected)
                    {
                        texelNormal = (na * l0 + nb * l1 + nc * l2).normalized;
                    }
                    if (brush.Projected)
                    {
                        float facingCamera = -Vector3.Dot(texelNormal, brush.View);
                        if (facingCamera <= 0f)
                        {
                            continue;
                        }
                        fade = SmoothStep(FadeEndCosine, FadeStartCosine, facingCamera);
                        if (fade <= 0f)
                        {
                            continue;
                        }
                    }

                    // Distance to the nearest brush point, as a fraction of the brush radius, squared.
                    float nearest = float.MaxValue;
                    for (int k = 0; k < nearCount; k++)
                    {
                        int i = near[k];
                        if (brush.Normals != null
                            && Vector3.Dot(texelNormal, brush.Normals[i]) <= MinNormalAgreement)
                        {
                            continue;
                        }
                        float d = BrushDistanceSquared(position - centers[i], brush, i);
                        if (d < nearest)
                        {
                            nearest = d;
                        }
                    }
                    if (nearest >= 1f)
                    {
                        continue;
                    }
                    if (selection != null && !selection.Contains(toSelection.MultiplyPoint3x4(position), selectionNormal))
                    {
                        continue;
                    }

                    int index = y * MaskSize + x;
                    float falloff = Falloff(Mathf.Sqrt(nearest), hardness) * fade;
                    if (stroke)
                    {
                        // Only the increase over what this stroke already gave this texel.
                        float reached = strength * falloff;
                        if (reached > strokeCover[index])
                        {
                            // Raising the stroke's cover from c0 to c1 blends the remaining difference by (c1 - c0) / (1 - c0),
                            // so the texel ends where one blend by c1 from the start of the stroke would put it. Blending by
                            // c1 - c0 alone multiplies the steps (50 % then 100 % gave 75 %), so full strength never got solid.
                            float before = strokeCover[index];
                            float amount = before < 1f ? (reached - before) / (1f - before) : 1f;
                            texels[index] = Blend(texels[index], target, amount);
                            strokeCover[index] = reached;
                            changed = true;
                        }
                        continue;
                    }

                    texels[index] = Blend(texels[index], target, strength * falloff);
                    changed = true;
                }
            }

            return changed;
        }

        // Narrows the texel box [x0..x1] x [y0..y1] to where the brush points can reach in this triangle: each point is
        // projected onto the triangle's plane and mapped to UV, and the brush reach becomes a UV distance with the largest
        // stretch of the triangle's map from its plane to UV (largest singular value). Returns false when nothing is left.
        private static bool LimitToBrush(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc,
            Vector3[] centers, int[] near, int nearCount, float reach, ref int x0, ref int x1, ref int y0, ref int y1)
        {
            Vector3 e1 = b - a;
            Vector3 e2 = c - a;
            float d00 = Vector3.Dot(e1, e1);
            float d01 = Vector3.Dot(e1, e2);
            float d11 = Vector3.Dot(e2, e2);
            float planeDenom = d00 * d11 - d01 * d01;
            if (planeDenom <= 1e-20f || d00 <= 1e-20f)
            {
                return true; // degenerate in 3D: keep the full box
            }

            // The triangle in its own plane: e1 along x, e2 at (e2x, e2y).
            float length1 = Mathf.Sqrt(d00);
            float e2x = d01 / length1;
            float e2y = Mathf.Sqrt(Mathf.Max(d11 - e2x * e2x, 0f));
            if (e2y <= 1e-10f)
            {
                return true;
            }

            // The map from the plane to UV: M times the plane coordinates of e1 and e2 gives their UV edges.
            Vector2 du1 = ub - ua;
            Vector2 du2 = uc - ua;
            float m00 = du1.x / length1;
            float m10 = du1.y / length1;
            float m01 = (du2.x - du1.x * e2x / length1) / e2y;
            float m11 = (du2.y - du1.y * e2x / length1) / e2y;
            float sumSquares = m00 * m00 + m01 * m01 + m10 * m10 + m11 * m11;
            float det = m00 * m11 - m01 * m10;
            float stretch = Mathf.Sqrt(0.5f * (sumSquares + Mathf.Sqrt(Mathf.Max(sumSquares * sumSquares - 4f * det * det, 0f))));
            float uvReach = reach * stretch + 1.5f / MaskSize;

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int k = 0; k < nearCount; k++)
            {
                Vector3 offset = centers[near[k]] - a;
                float d20 = Vector3.Dot(offset, e1);
                float d21 = Vector3.Dot(offset, e2);
                float s = (d11 * d20 - d01 * d21) / planeDenom;
                float t = (d00 * d21 - d01 * d20) / planeDenom;
                Vector2 uv = ua + du1 * s + du2 * t;
                minX = Mathf.Min(minX, uv.x - uvReach);
                maxX = Mathf.Max(maxX, uv.x + uvReach);
                minY = Mathf.Min(minY, uv.y - uvReach);
                maxY = Mathf.Max(maxY, uv.y + uvReach);
            }

            x0 = Mathf.Max(x0, Mathf.FloorToInt(minX * MaskSize - 0.5f));
            x1 = Mathf.Min(x1, Mathf.CeilToInt(maxX * MaskSize - 0.5f));
            y0 = Mathf.Max(y0, Mathf.FloorToInt(minY * MaskSize - 0.5f));
            y1 = Mathf.Min(y1, Mathf.CeilToInt(maxY * MaskSize - 0.5f));
            return x0 <= x1 && y0 <= y1;
        }

        // Distance from brush point 'index' (offset in the mesh's own space) as a fraction of the radius, squared; 1 or more
        // is outside. The shapes other than round are measured along that point's axes in the surface's plane and reach
        // no further than the radius along its normal, so they do not paint through to the far side of thin parts.
        private static float BrushDistanceSquared(Vector3 offset, Brush brush, int index)
        {
            if (brush.Projected)
            {
                // Follow the view ray from the texel to the plane of the brush point's surface, and measure there. The
                // depth is how far along the ray that is. Rays almost parallel to the plane are limited, so a surface seen
                // edge-on does not stretch the brush without end.
                Vector3 normal = brush.Depth[index];
                float across = Vector3.Dot(brush.View, normal);
                if (Mathf.Abs(across) < MinProjectionCosine)
                {
                    across = across < 0f ? -MinProjectionCosine : MinProjectionCosine;
                }
                float along = Vector3.Dot(offset, normal) / across;
                if (Mathf.Abs(along) >= brush.Radius)
                {
                    return float.MaxValue;
                }
                offset -= brush.View * along;
                if (brush.Shape == BrushShape.Round)
                {
                    float pu = Vector3.Dot(offset, brush.Right[index]);
                    float pv = Vector3.Dot(offset, brush.Up[index]);
                    return (pu * pu + pv * pv) / brush.RadiusSquared;
                }
            }
            else if (brush.Shape == BrushShape.Round)
            {
                return offset.sqrMagnitude / brush.RadiusSquared;
            }
            else
            {
                float depth = Mathf.Abs(Vector3.Dot(offset, brush.Depth[index])) / brush.Radius;
                if (depth >= 1f)
                {
                    return float.MaxValue;
                }
            }

            float u = Vector3.Dot(offset, brush.Right[index]) / brush.Radius;
            float v = Vector3.Dot(offset, brush.Up[index]) / brush.Radius;
            float distance;
            switch (brush.Shape)
            {
                case BrushShape.Square:
                    distance = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v));
                    break;
                case BrushShape.Diamond:
                    distance = Mathf.Abs(u) + Mathf.Abs(v);
                    break;
                case BrushShape.Line:
                    distance = BarDistance(Mathf.Abs(v), Mathf.Abs(u), 1f);
                    break;
                case BrushShape.Dots:
                    distance = float.MaxValue;
                    foreach (float centre in DotCentres)
                    {
                        distance = Mathf.Min(distance, BarDistance(Mathf.Abs(v - centre), Mathf.Abs(u), BarHalfThickness));
                    }
                    break;
                default:
                    distance = StarDistance(u, v);
                    break;
            }
            return distance * distance;
        }

        // For a bar of half length halfLength and half thickness BarHalfThickness: 0 where the bar is thickest inside, 1 on
        // its edge, more outside. Measured from the edge inwards in units of the half thickness, so the hardness fades the
        // ends and the sides over the same width.
        private static float BarDistance(float along, float across, float halfLength)
        {
            float depth = Mathf.Min(halfLength - along, BarHalfThickness - across);
            return Mathf.Max(0f, 1f - depth / BarHalfThickness);
        }

        // Distance from the centre of a five-pointed star with one point up and outer radius 1, as a fraction of the
        // star's edge in that direction: 1 on the edge, so the brush fades from the edge inwards like the other shapes.
        public static float StarDistance(float u, float v)
        {
            float length = Mathf.Sqrt(u * u + v * v);
            if (length < 1e-6f)
            {
                return 0f;
            }

            // Angle from the nearest point, folded into one half of a point: 0 at the tip, 36 degrees at the inner corner.
            float angle = Mathf.Repeat(Mathf.Atan2(v, u) * Mathf.Rad2Deg - 90f, 72f);
            if (angle > 36f)
            {
                angle = 72f - angle;
            }

            // Where the ray at that angle crosses the edge from the tip (1, 0) to the inner corner.
            float radians = angle * Mathf.Deg2Rad;
            Vector2 direction = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
            Vector2 tip = new Vector2(1f, 0f);
            Vector2 edge = new Vector2(StarInnerRadius * Mathf.Cos(36f * Mathf.Deg2Rad), StarInnerRadius * Mathf.Sin(36f * Mathf.Deg2Rad)) - tip;
            float boundary = (tip.x * edge.y - tip.y * edge.x) / (direction.x * edge.y - direction.y * edge.x);
            return length / boundary;
        }

        // Brush strength at a distance from the centre (0 at the centre, 1 at the edge): full inside the hard core, then a
        // smooth fade to zero at the edge.
        private static float Falloff(float distance, float hardness)
        {
            if (distance >= 1f)
            {
                return 0f;
            }
            if (distance <= hardness)
            {
                return 1f;
            }

            float t = (distance - hardness) / (1f - hardness);
            return 1f - t * t * (3f - 2f * t);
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

        // Smallest squared distance from any of the points to the box around the triangle.
        // Writes the indices of the points within reach (squared distance) of a box into 'near' and returns how many.
        private static int PointsNearBox(Vector3[] points, Vector3 min, Vector3 max, float reachSquared, int[] near)
        {
            int count = 0;
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 point = points[i];
                Vector3 nearest = new Vector3(
                    Mathf.Clamp(point.x, min.x, max.x),
                    Mathf.Clamp(point.y, min.y, max.y),
                    Mathf.Clamp(point.z, min.z, max.z));
                if ((nearest - point).sqrMagnitude < reachSquared)
                {
                    near[count++] = i;
                }
            }
            return count;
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
                case 3: return new Color(0f, 0f, 0f, 1f);
                default: return new Color(0f, 0f, 0f, 0f); // eraser
            }
        }
    }
}
