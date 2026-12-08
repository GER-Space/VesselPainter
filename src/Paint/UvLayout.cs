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

        public struct Result
        {
            public Vector2[] Uv;     // one per vertex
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

            int[] islandOfTriangle = FindIslands(triangles, out result.Islands);

            var members = new List<int>[result.Islands];
            for (int i = 0; i < members.Length; i++)
            {
                members[i] = new List<int>();
            }
            for (int t = 0; t < triCount; t++)
            {
                members[islandOfTriangle[t]].Add(t);
            }

            var min = new Vector2[result.Islands];
            var max = new Vector2[result.Islands];
            for (int i = 0; i < result.Islands; i++)
            {
                min[i] = new Vector2(float.MaxValue, float.MaxValue);
                max[i] = new Vector2(float.MinValue, float.MinValue);
                foreach (int t in members[i])
                {
                    for (int c = 0; c < 3; c++)
                    {
                        Vector2 p = uv0[triangles[t * 3 + c]];
                        min[i] = Vector2.Min(min[i], p);
                        max[i] = Vector2.Max(max[i], p);
                    }
                }
            }

            result.Overlapping = AnyOverlap(uv0, triangles, members, min, max);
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

            var uv1 = new Vector2[uv0.Length];
            for (int t = 0; t < triCount; t++)
            {
                int island = islandOfTriangle[t];
                for (int c = 0; c < 3; c++)
                {
                    int v = triangles[t * 3 + c];
                    uv1[v] = place[island] + (uv0[v] - min[island]) * scale;
                }
            }

            result.Uv = uv1;
            result.Packed = true;
            result.Scale = scale;
            return result;
        }

        // Island id per triangle. Triangles join when they share an edge with the same vertex indices.
        private static int[] FindIslands(int[] triangles, out int islandCount)
        {
            int triCount = triangles.Length / 3;
            int[] parent = new int[triCount];
            for (int i = 0; i < triCount; i++)
            {
                parent[i] = i;
            }

            var edgeOwner = new Dictionary<long, int>();
            for (int t = 0; t < triCount; t++)
            {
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

        private static bool AnyOverlap(Vector2[] uv, int[] triangles, List<int>[] members, Vector2[] min, Vector2[] max)
        {
            for (int i = 0; i < members.Length; i++)
            {
                for (int j = i + 1; j < members.Length; j++)
                {
                    // Cheap test first: bounding boxes must overlap.
                    if (max[i].x <= min[j].x + Epsilon || max[j].x <= min[i].x + Epsilon
                        || max[i].y <= min[j].y + Epsilon || max[j].y <= min[i].y + Epsilon)
                    {
                        continue;
                    }

                    foreach (int a in members[i])
                    {
                        foreach (int b in members[j])
                        {
                            if (TrianglesOverlap(uv, triangles, a, b))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            return false;
        }

        private static bool TrianglesOverlap(Vector2[] uv, int[] triangles, int a, int b)
        {
            Vector2 a0 = uv[triangles[a * 3]];
            Vector2 a1 = uv[triangles[a * 3 + 1]];
            Vector2 a2 = uv[triangles[a * 3 + 2]];
            Vector2 b0 = uv[triangles[b * 3]];
            Vector2 b1 = uv[triangles[b * 3 + 1]];
            Vector2 b2 = uv[triangles[b * 3 + 2]];

            if (Area(a0, a1, a2) < Epsilon || Area(b0, b1, b2) < Epsilon)
            {
                return false; // degenerate in UV space: nothing visible to overlap
            }

            // Separating axis test: the triangles overlap unless some edge normal separates them.
            Vector2[] pa = { a0, a1, a2 };
            Vector2[] pb = { b0, b1, b2 };
            return !Separated(pa, pb) && !Separated(pb, pa);
        }

        // True when an edge of 'owner' has a separating axis from 'other'.
        private static bool Separated(Vector2[] owner, Vector2[] other)
        {
            for (int e = 0; e < 3; e++)
            {
                Vector2 edge = owner[(e + 1) % 3] - owner[e];
                Vector2 axis = new Vector2(-edge.y, edge.x);
                if (axis.sqrMagnitude < Epsilon * Epsilon)
                {
                    continue;
                }

                float minOwner, maxOwner, minOther, maxOther;
                Project(owner, axis, out minOwner, out maxOwner);
                Project(other, axis, out minOther, out maxOther);
                if (maxOwner <= minOther + Epsilon || maxOther <= minOwner + Epsilon)
                {
                    return true;
                }
            }
            return false;
        }

        private static void Project(Vector2[] points, Vector2 axis, out float min, out float max)
        {
            min = max = Vector2.Dot(points[0], axis);
            for (int i = 1; i < points.Length; i++)
            {
                float d = Vector2.Dot(points[i], axis);
                min = Mathf.Min(min, d);
                max = Mathf.Max(max, d);
            }
        }

        private static float Area(Vector2 a, Vector2 b, Vector2 c)
        {
            return Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
        }

        // Shelf packing into the unit square. Shrinks all islands by the same factor until they fit.
        private static bool Pack(Vector2[] size, int[] order, out Vector2[] place, out float scale)
        {
            place = new Vector2[size.Length];
            scale = 1f;
            for (int step = 0; step < MaxShrinkSteps; step++)
            {
                if (TryShelf(size, order, scale, place))
                {
                    return true;
                }
                scale *= ShrinkFactor;
            }
            return false;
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

        private static long EdgeKey(int a, int b)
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
