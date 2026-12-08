using System.Collections.Generic;
using UnityEngine;

namespace VesselPainter.Paint
{
    // A painting area: a rectangle or lasso drawn on screen, kept with the view of the camera it was drawn from.
    // A point of the craft is inside when, seen from that view, it lies inside the shape and its surface faces that camera.
    // So the area stays on the same surfaces when the camera moves, and the far side of a part is not included.
    // Surfaces hidden behind other parts are not excluded.
    public class PaintSelection
    {
        // Largest side of the inside/outside bitmap, in cells. Larger shapes use cells of several pixels.
        private const int MaxBitmapSide = 1024;

        private readonly Matrix4x4 worldToClip;
        private readonly Rect pixelRect;
        private readonly Vector3 cameraPosition;
        private readonly int left;
        private readonly int bottom;
        private readonly int width;
        private readonly int height;
        private readonly int cell;
        private readonly bool[] inside;

        // Points on the craft along the edge of the shape, to show the area from any view.
        public readonly List<Vector3> Outline = new List<Vector3>();

        // polygon: the shape in screen pixels (origin at the bottom left, like Input.mousePosition), at least 3 points.
        public PaintSelection(Camera camera, List<Vector2> polygon)
            : this(camera.projectionMatrix * camera.worldToCameraMatrix, camera.pixelRect, camera.transform.position, polygon)
        {
        }

        // The view as a world-to-clip matrix, the camera's pixel rectangle and its position.
        internal PaintSelection(Matrix4x4 worldToClip, Rect pixelRect, Vector3 cameraPosition, List<Vector2> polygon)
        {
            this.worldToClip = worldToClip;
            this.pixelRect = pixelRect;
            this.cameraPosition = cameraPosition;

            Vector2 min = polygon[0];
            Vector2 max = polygon[0];
            foreach (Vector2 p in polygon)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            left = Mathf.FloorToInt(min.x);
            bottom = Mathf.FloorToInt(min.y);
            int pixelsWide = Mathf.CeilToInt(max.x) - left + 1;
            int pixelsHigh = Mathf.CeilToInt(max.y) - bottom + 1;
            cell = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(pixelsWide, pixelsHigh) / (float)MaxBitmapSide));
            width = Mathf.Max(1, Mathf.CeilToInt(pixelsWide / (float)cell));
            height = Mathf.Max(1, Mathf.CeilToInt(pixelsHigh / (float)cell));
            inside = new bool[width * height];
            Fill(polygon);
        }

        public bool IsEmpty
        {
            get
            {
                foreach (bool b in inside)
                {
                    if (b)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        // True when a world point with its surface normal lies inside the area and faces the camera it was drawn from.
        public bool Contains(Vector3 world, Vector3 normal)
        {
            if (Vector3.Dot(normal, cameraPosition - world) <= 0f)
            {
                return false;
            }

            Vector4 clip = worldToClip * new Vector4(world.x, world.y, world.z, 1f);
            if (clip.w <= 1e-6f)
            {
                return false;
            }

            float x = pixelRect.x + (clip.x / clip.w * 0.5f + 0.5f) * pixelRect.width;
            float y = pixelRect.y + (clip.y / clip.w * 0.5f + 0.5f) * pixelRect.height;
            int cx = Mathf.FloorToInt((x - left) / cell);
            int cy = Mathf.FloorToInt((y - bottom) / cell);
            return cx >= 0 && cy >= 0 && cx < width && cy < height && inside[cy * width + cx];
        }

        // Marks the cells whose centres lie inside the polygon (even-odd rule), one row at a time.
        private void Fill(List<Vector2> polygon)
        {
            var crossings = new List<float>();
            for (int row = 0; row < height; row++)
            {
                float y = bottom + (row + 0.5f) * cell;
                crossings.Clear();
                for (int i = 0; i < polygon.Count; i++)
                {
                    Vector2 a = polygon[i];
                    Vector2 b = polygon[(i + 1) % polygon.Count];
                    if ((a.y <= y && b.y > y) || (b.y <= y && a.y > y))
                    {
                        crossings.Add(a.x + (y - a.y) / (b.y - a.y) * (b.x - a.x));
                    }
                }
                crossings.Sort();

                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    int from = Mathf.Max(0, Mathf.CeilToInt((crossings[k] - left) / cell - 0.5f));
                    int to = Mathf.Min(width - 1, Mathf.FloorToInt((crossings[k + 1] - left) / cell - 0.5f));
                    for (int column = from; column <= to; column++)
                    {
                        inside[row * width + column] = true;
                    }
                }
            }
        }
    }
}
