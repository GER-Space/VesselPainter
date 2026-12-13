using System.Collections.Generic;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Builds the second UV set (UV1) used for the paint mask.
    //
    // Triangles that share an edge (same vertex indices) form an island. If two islands overlap in UV0 (mirrored or
    // repeated parts of the texture), the islands are moved apart. If nothing overlaps, UV1 is a copy of UV0 and nothing
    // is moved. Each island keeps its shape; only the scale changes, and only when the islands do not fit in the square.
    public static class UvLayout
    {
        private const float Epsilon = 1e-5f;
        private const float Padding = 0.004f;
        private const float ShrinkFactor = 0.9f;
        private const int MaxShrinkSteps = 40;
        // Halvings between the largest scale that did not fit and the first that did.
        private const int RefineSteps = 10;
        // Largest grid used to find overlapping triangles, in cells per side.
        private const int MaxGrid = 256;

        public struct Result
        {
            public Vector2[] Uv;     // one per vertex (per vertex of the split mesh when VertexSource is set)
            // When islands that are moved apart share vertices (mirrored halves meeting on the mirror line), those vertices
            // are split so each island has its own: VertexSource gives the original vertex of every vertex of the split
            // mesh (the first ones are the originals, the copies follow), and Triangles the triangles using them. Both
            // are null when nothing was split.
            public int[] VertexSource;
            public int[] Triangles;
            public int Islands;
            public bool Overlapping; // UV0 had overlapping islands
            public bool OutOfRange;  // UV0 had islands outside the unit square
            public bool Packed;      // islands were moved into a new layout
            public float Scale;      // size factor applied to all islands
        }

        public static Result Build(Vector2[] uv0, int[] triangles)
        {
            var result = new Result { Uv = (Vector2[])uv0.Clone(), Scale = 1f };
            int triCount = triangles.Length / 3;
            if (triCount == 0)
            {
                return result;
            }

            int[] islandOfTriangle = FindIslands(uv0, triangles, out result.Islands);

            var min = new Vector2[result.Islands];
            var max = new Vector2[result.Islands];
            for (int i = 0; i < result.Islands; i++)
            {
                min[i] = new Vector2(float.MaxValue, float.MaxValue);
                max[i] = new Vector2(float.MinValue, float.MinValue);
            }
            for (int t = 0; t < triCount; t++)
            {
                int island = islandOfTriangle[t];
                for (int c = 0; c < 3; c++)
                {
                    Vector2 p = uv0[triangles[t * 3 + c]];
                    min[island] = Vector2.Min(min[island], p);
                    max[island] = Vector2.Max(max[island], p);
                }
            }

            result.Overlapping = AnyOverlap(uv0, triangles, islandOfTriangle, min, max);
            result.OutOfRange = false;
            for (int i = 0; i < result.Islands; i++)
            {
                if (min[i].x < -Epsilon || min[i].y < -Epsilon || max[i].x > 1f + Epsilon || max[i].y > 1f + Epsilon)
                {
                    result.OutOfRange = true;
                    break;
                }
            }

            // The mask needs every island inside the unit square, so repack when a part is tiled outside it too.
            if (!result.Overlapping && !result.OutOfRange)
            {
                return result;
            }

            var size = new Vector2[result.Islands];
            var order = new int[result.Islands];
            for (int i = 0; i < result.Islands; i++)
            {
                size[i] = max[i] - min[i];
                order[i] = i;
            }
            // Tallest islands first, so shelves stay well filled.
            System.Array.Sort(order, (a, b) => size[b].y.CompareTo(size[a].y));

            Vector2[] place;
            float scale;
            if (!Pack(size, order, out place, out scale))
            {
                return result; // does not fit even when shrunk; UV0 stays as it is
            }

            // A vertex can have only one UV1, so a vertex used by triangles of two islands gets a copy for the second.
            int[] splitTriangles;
            int[] vertexSource = SplitSharedVertices(uv0.Length, triangles, islandOfTriangle, out splitTriangles);
            int vertexCount = vertexSource != null ? vertexSource.Length : uv0.Length;
            int[] tris = splitTriangles ?? triangles;

            var uv1 = new Vector2[vertexCount];
            for (int t = 0; t < triCount; t++)
            {
                int island = islandOfTriangle[t];
                for (int c = 0; c < 3; c++)
                {
                    int v = tris[t * 3 + c];
                    int original = vertexSource != null ? vertexSource[v] : v;
                    uv1[v] = place[island] + (uv0[original] - min[island]) * scale;
                }
            }

            result.Uv = uv1;
            result.VertexSource = vertexSource;
            result.Triangles = splitTriangles;
            result.Packed = true;
            result.Scale = scale;
            return result;
        }

        // Gives every island its own vertices: a vertex already used by another island is copied. Returns the original
        // vertex of each vertex (originals first) and the triangles with the copies, or null when no vertex is shared.
        private static int[] SplitSharedVertices(int vertexCount, int[] triangles, int[] islandOfTriangle, out int[] splitTriangles)
        {
            splitTriangles = null;
            var islandOfVertex = new int[vertexCount];
            for (int v = 0; v < vertexCount; v++)
            {
                islandOfVertex[v] = -1;
            }

            List<int> source = null;
            Dictionary<long, int> copies = null;
            for (int i = 0; i < triangles.Length; i++)
            {
                int v = triangles[i];
                int island = islandOfTriangle[i / 3];
                if (islandOfVertex[v] < 0)
                {
                    islandOfVertex[v] = island;
                    continue;
                }
                if (islandOfVertex[v] == island)
                {
                    continue;
                }

                if (source == null)
                {
                    source = new List<int>(vertexCount + 16);
                    for (int k = 0; k < vertexCount; k++)
                    {
                        source.Add(k);
                    }
                    copies = new Dictionary<long, int>(EdgeKeyComparer.Instance);
                    splitTriangles = (int[])triangles.Clone();
                }

                long key = ((long)island << 32) | (uint)v;
                int copy;
                if (!copies.TryGetValue(key, out copy))
                {
                    copy = source.Count;
                    source.Add(v);
                    copies[key] = copy;
                }
                splitTriangles[i] = copy;
            }
            return source != null ? source.ToArray() : null;
        }

        // Island id per triangle. Triangles join when they share an edge with the same vertex indices and their UV triangles
        // wind the same way. Mirrored halves of a model often share the vertices on the mirror line, so without the winding
        // test both halves were one island, and their overlap in UV space was never checked (only different islands are
        // compared), so they were not repacked. Mirroring flips the winding, so the halves now become separate islands.
        private static int[] FindIslands(Vector2[] uv, int[] triangles, out int islandCount)
        {
            int triCount = triangles.Length / 3;
            int[] parent = new int[triCount];
            for (int i = 0; i < triCount; i++)
            {
                parent[i] = i;
            }

            // One owner per edge and winding. Degenerate triangles cover no texels and count as the first winding.
            var ownerForward = new Dictionary<long, int>(triangles.Length, EdgeKeyComparer.Instance);
            var ownerMirrored = new Dictionary<long, int>(triangles.Length, EdgeKeyComparer.Instance);
            for (int t = 0; t < triCount; t++)
            {
                Vector2 a = uv[triangles[t * 3]];
                Vector2 b = uv[triangles[t * 3 + 1]];
                Vector2 c = uv[triangles[t * 3 + 2]];
                float signedArea = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
                Dictionary<long, int> edgeOwner = signedArea < -Epsilon * Epsilon ? ownerMirrored : ownerForward;

                for (int e = 0; e < 3; e++)
                {
                    long key = EdgeKey(triangles[t * 3 + e], triangles[t * 3 + (e + 1) % 3]);
                    int other;
                    if (edgeOwner.TryGetValue(key, out other))
                    {
                        Union(parent, t, other);
                    }
                    else
                    {
                        edgeOwner[key] = t;
                    }
                }
            }

            var ids = new int[triCount];
            var rootToId = new Dictionary<int, int>();
            islandCount = 0;
            for (int t = 0; t < triCount; t++)
            {
                int root = Find(parent, t);
                int id;
                if (!rootToId.TryGetValue(root, out id))
                {
                    id = islandCount++;
                    rootToId[root] = id;
                }
                ids[t] = id;
            }
            return ids;
        }

        // True when triangles of two different islands overlap in UV0. Only triangles whose bounding boxes share a cell of
        // a grid over the UV area are compared, and only when their boxes overlap, so the cost grows with the number of
        // triangles instead of with the product of island sizes. Degenerate triangles cover no texels and are ignored.
        private static bool AnyOverlap(Vector2[] uv, int[] triangles, int[] islandOfTriangle, Vector2[] islandMin, Vector2[] islandMax)
        {
            // Without two island boxes that overlap, no triangles can.
            if (!AnyBoxesOverlap(islandMin, islandMax))
            {
                return false;
            }

            int triCount = triangles.Length / 3;
            var triMin = new Vector2[triCount];
            var triMax = new Vector2[triCount];
            var usable = new bool[triCount];
            Vector2 areaMin = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 areaMax = new Vector2(float.MinValue, float.MinValue);
            for (int t = 0; t < triCount; t++)
            {
                Vector2 a = uv[triangles[t * 3]];
                Vector2 b = uv[triangles[t * 3 + 1]];
                Vector2 c = uv[triangles[t * 3 + 2]];
                triMin[t] = Vector2.Min(a, Vector2.Min(b, c));
                triMax[t] = Vector2.Max(a, Vector2.Max(b, c));
                usable[t] = Area(a, b, c) >= Epsilon;
                if (usable[t])
                {
                    areaMin = Vector2.Min(areaMin, triMin[t]);
                    areaMax = Vector2.Max(areaMax, triMax[t]);
                }
            }

            // About two triangles per cell on average, within limits.
            int grid = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(triCount * 0.5f)), 1, MaxGrid);
            Vector2 extent = Vector2.Max(areaMax - areaMin, new Vector2(Epsilon, Epsilon));
            float cellsX = grid / extent.x;
            float cellsY = grid / extent.y;

            var cells = new List<int>[grid * grid];
            for (int t = 0; t < triCount; t++)
            {
                if (!usable[t])
                {
                    continue;
                }

                int x0 = Cell(triMin[t].x - areaMin.x, cellsX, grid);
                int x1 = Cell(triMax[t].x - areaMin.x, cellsX, grid);
                int y0 = Cell(triMin[t].y - areaMin.y, cellsY, grid);
                int y1 = Cell(triMax[t].y - areaMin.y, cellsY, grid);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        int cell = y * grid + x;
                        List<int> list = cells[cell];
                        if (list == null)
                        {
                            list = new List<int>();
                            cells[cell] = list;
                        }

                        // Compare with the triangles already in this cell. A pair that shares several cells is tested
                        // only in the first cell of its common area (the cell of the larger of the two box minimums).
                        for (int k = 0; k < list.Count; k++)
                        {
                            int other = list[k];
                            if (islandOfTriangle[other] == islandOfTriangle[t] || !BoxesOverlap(triMin[t], triMax[t], triMin[other], triMax[other]))
                            {
                                continue;
                            }

                            int firstX = Cell(Mathf.Max(triMin[t].x, triMin[other].x) - areaMin.x, cellsX, grid);
                            int firstY = Cell(Mathf.Max(triMin[t].y, triMin[other].y) - areaMin.y, cellsY, grid);
                            if (firstX != x || firstY != y)
                            {
                                continue;
                            }

                            if (TrianglesOverlap(uv, triangles, t, other))
                            {
                                return true;
                            }
                        }
                        list.Add(t);
                    }
                }
            }
            return false;
        }

        private static bool AnyBoxesOverlap(Vector2[] min, Vector2[] max)
        {
            // Sweep along x: sort the boxes by their left edge and compare each with the boxes still open.
            int count = min.Length;
            var order = new int[count];
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
            }
            System.Array.Sort(order, (a, b) => min[a].x.CompareTo(min[b].x));

            for (int i = 0; i < count; i++)
            {
                int a = order[i];
                for (int j = i + 1; j < count; j++)
                {
                    int b = order[j];
                    if (min[b].x >= max[a].x - Epsilon)
                    {
                        break; // this box and all after it start right of box a
                    }
                    if (BoxesOverlap(min[a], max[a], min[b], max[b]))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool BoxesOverlap(Vector2 minA, Vector2 maxA, Vector2 minB, Vector2 maxB)
        {
            return maxA.x > minB.x + Epsilon && maxB.x > minA.x + Epsilon && maxA.y > minB.y + Epsilon && maxB.y > minA.y + Epsilon;
        }

        private static int Cell(float offset, float cellsPerUnit, int grid)
        {
            return Mathf.Clamp((int)(offset * cellsPerUnit), 0, grid - 1);
        }

        // Separating axis test on two UV triangles, without allocations: they overlap unless an edge normal of either
        // triangle separates them. Both triangles are known to have area.
        private static bool TrianglesOverlap(Vector2[] uv, int[] triangles, int a, int b)
        {
            Vector2 a0 = uv[triangles[a * 3]];
            Vector2 a1 = uv[triangles[a * 3 + 1]];
            Vector2 a2 = uv[triangles[a * 3 + 2]];
            Vector2 b0 = uv[triangles[b * 3]];
            Vector2 b1 = uv[triangles[b * 3 + 1]];
            Vector2 b2 = uv[triangles[b * 3 + 2]];

            return !Separates(a0, a1, a0, a1, a2, b0, b1, b2) && !Separates(a1, a2, a0, a1, a2, b0, b1, b2)
                && !Separates(a2, a0, a0, a1, a2, b0, b1, b2) && !Separates(b0, b1, b0, b1, b2, a0, a1, a2)
                && !Separates(b1, b2, b0, b1, b2, a0, a1, a2) && !Separates(b2, b0, b0, b1, b2, a0, a1, a2);
        }

        // True when the normal of the edge from e0 to e1 (of triangle o) separates triangle o from triangle p.
        private static bool Separates(Vector2 e0, Vector2 e1, Vector2 o0, Vector2 o1, Vector2 o2, Vector2 p0, Vector2 p1, Vector2 p2)
        {
            float ax = e0.y - e1.y;
            float ay = e1.x - e0.x;
            if (ax * ax + ay * ay < Epsilon * Epsilon)
            {
                return false;
            }

            float o0d = o0.x * ax + o0.y * ay;
            float o1d = o1.x * ax + o1.y * ay;
            float o2d = o2.x * ax + o2.y * ay;
            float p0d = p0.x * ax + p0.y * ay;
            float p1d = p1.x * ax + p1.y * ay;
            float p2d = p2.x * ax + p2.y * ay;
            float minO = Mathf.Min(o0d, Mathf.Min(o1d, o2d));
            float maxO = Mathf.Max(o0d, Mathf.Max(o1d, o2d));
            float minP = Mathf.Min(p0d, Mathf.Min(p1d, p2d));
            float maxP = Mathf.Max(p0d, Mathf.Max(p1d, p2d));
            return maxO <= minP + Epsilon || maxP <= minO + Epsilon;
        }

        private static float Area(Vector2 a, Vector2 b, Vector2 c)
        {
            return Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
        }

        // Shelf packing into the unit square, with all islands scaled by the same factor, as large as fits: the islands
        // cannot be larger in total than the square, so the search starts there, shrinks until a layout fits, then
        // narrows down between the last size that did not fit and the first that did. Only tested layouts are used.
        private static bool Pack(Vector2[] size, int[] order, out Vector2[] place, out float scale)
        {
            place = new Vector2[size.Length];

            float area = 0f;
            foreach (Vector2 s in size)
            {
                area += s.x * s.y;
            }

            float tooBig = float.NaN;
            scale = Mathf.Min(1f, area > 0f ? 1f / Mathf.Sqrt(area) : 1f);
            bool fits = false;
            for (int step = 0; step < MaxShrinkSteps; step++)
            {
                if (TryShelf(size, order, scale, place))
                {
                    fits = true;
                    break;
                }
                tooBig = scale;
                scale *= ShrinkFactor;
            }
            if (!fits)
            {
                return false;
            }
            if (float.IsNaN(tooBig))
            {
                return true; // fits at the largest possible size
            }

            float good = scale;
            var trial = new Vector2[size.Length];
            for (int i = 0; i < RefineSteps; i++)
            {
                float middle = (good + tooBig) * 0.5f;
                if (TryShelf(size, order, middle, trial))
                {
                    good = middle;
                    System.Array.Copy(trial, place, place.Length);
                }
                else
                {
                    tooBig = middle;
                }
            }
            scale = good;
            return true;
        }

        private static bool TryShelf(Vector2[] size, int[] order, float scale, Vector2[] place)
        {
            float x = 0f, y = 0f, rowHeight = 0f;
            foreach (int i in order)
            {
                float w = size[i].x * scale;
                float h = size[i].y * scale;
                if (w > 1f || h > 1f)
                {
                    return false;
                }

                if (x + w > 1f)
                {
                    x = 0f;
                    y += rowHeight + Padding;
                    rowHeight = 0f;
                }
                if (y + h > 1f)
                {
                    return false;
                }

                place[i] = new Vector2(x, y);
                x += w + Padding;
                rowHeight = Mathf.Max(rowHeight, h);
            }
            return true;
        }

        // Hash for edge keys. The default hash of a long is its low half XOR its high half; the two vertex indices of an
        // edge are usually close together, so that leaves very few distinct hashes and the dictionary degrades to a list
        // (half a second for a mesh of 13,000 triangles). Multiplying by a large odd constant spreads the keys out.
        internal sealed class EdgeKeyComparer : IEqualityComparer<long>
        {
            public static readonly EdgeKeyComparer Instance = new EdgeKeyComparer();

            public bool Equals(long a, long b)
            {
                return a == b;
            }

            public int GetHashCode(long key)
            {
                ulong mixed = (ulong)key * 0x9E3779B97F4A7C15UL;
                return (int)(mixed >> 32);
            }
        }

        internal static long EdgeKey(int a, int b)
        {
            int low = Mathf.Min(a, b);
            int high = Mathf.Max(a, b);
            return ((long)low << 32) | (uint)high;
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }

        private static void Union(int[] parent, int a, int b)
        {
            int ra = Find(parent, a);
            int rb = Find(parent, b);
            if (ra != rb)
            {
                parent[rb] = ra;
            }
        }
    }
}
