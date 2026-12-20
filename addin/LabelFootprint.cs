using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitModeler
{
    // All coordinates use the same two view axes and model-length unit.
    internal struct LabelBox
    {
        internal readonly double Left, Bottom, Right, Top;

        internal LabelBox(double left, double bottom, double right, double top)
        {
            Left = left; Bottom = bottom; Right = right; Top = top;
        }

        internal LabelBox Shift(double x, double y)
        {
            return new LabelBox(Left + x, Bottom + y, Right + x, Top + y);
        }

        internal LabelBox Expand(double gap)
        {
            return new LabelBox(Left - gap, Bottom - gap, Right + gap, Top + gap);
        }

        internal double[] ShiftBesideSupport(LabelBox support, double gap)
        {
            // Align the measured bottom edges. Leave a numerical margin because
            // touching a padded obstacle counts as an overlap.
            return new[] { support.Left - Right - gap * (1 + 1e-6), support.Bottom - Bottom };
        }

        internal double[] ShiftRightOfSupport(LabelBox support, double gap)
        {
            return new[] { support.Right - Left + gap * (1 + 1e-6), support.Bottom - Bottom };
        }

        internal double DistanceTo(double x, double y)
        {
            double dx = Math.Max(Math.Max(Left - x, x - Right), 0);
            double dy = Math.Max(Math.Max(Bottom - y, y - Top), 0);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        internal bool Overlaps(LabelBox other)
        {
            return Left <= other.Right && Right >= other.Left && Bottom <= other.Top && Top >= other.Bottom;
        }

        internal bool Contains(LabelBox other)
        {
            return Left <= other.Left && Right >= other.Right && Bottom <= other.Bottom && Top >= other.Top;
        }

        // Clip a segment to this rectangle. Also catches a crop edge cutting a
        // notch between two corners that were both inside a concave crop.
        internal bool IntersectsSegment(double x, double y, double endX, double endY)
        {
            double lo = 0, hi = 1;
            return Clip(x, endX - x, Left, Right, ref lo, ref hi)
                && Clip(y, endY - y, Bottom, Top, ref lo, ref hi);
        }

        static bool Clip(double start, double delta, double min, double max, ref double lo, ref double hi)
        {
            if (Math.Abs(delta) < 1e-10) return start >= min && start <= max;
            double a = (min - start) / delta, b = (max - start) / delta;
            lo = Math.Max(lo, Math.Min(a, b));
            hi = Math.Min(hi, Math.Max(a, b));
            return lo <= hi;
        }

        internal bool Inside(double[][] polygon)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if (IntersectsSegment(a[0], a[1], b[0], b[1])) return false;
                if ((a[1] > Bottom) != (b[1] > Bottom) &&
                    Left < (b[0] - a[0]) * (Bottom - a[1]) / (b[1] - a[1]) + a[0])
                    inside = !inside;
            }
            return inside;
        }
    }

    internal struct LabelStroke
    {
        readonly double x, y, endX, endY, radius;
        internal readonly LabelBox Bounds;

        internal LabelStroke(double x, double y, double endX, double endY, double radius)
        {
            this.x = x; this.y = y; this.endX = endX; this.endY = endY; this.radius = radius;
            Bounds = new LabelBox(Math.Min(x,endX), Math.Min(y,endY), Math.Max(x,endX), Math.Max(y,endY)).Expand(radius);
        }

        internal bool Intersects(LabelBox label)
        {
            return label.Expand(radius).IntersectsSegment(x, y, endX, endY);
        }
    }

    internal static class LabelSearch
    {
        // Pre-sort once. Prefer the shortest displacement, breaking ties to the
        // right and above the target. Distances and clearance scale with the view.
        static readonly int[][] Offsets = (from x in Enumerable.Range(-16, 33)
            from y in Enumerable.Range(-16, 33)
            let distance = x * x + y * y where distance <= 16 * 16
            orderby distance, x descending, y descending select new[] { x, y }).ToArray();

        internal static IEnumerable<double[]> Candidates(LabelBox original, double step,
            double gap, IList<LabelBox> obstacles, Func<LabelBox, double, double, bool> allowed)
        {
            var neighborhood = original.Expand(16 * step + gap);
            var nearby = obstacles.Where(neighborhood.Overlaps).ToArray();
            foreach (var offset in Offsets)
            {
                double x = step * offset[0], y = step * offset[1];
                var box = original.Shift(x, y);
                var padded = box.Expand(gap);
                if (!nearby.Any(padded.Overlaps) && allowed(box, x, y))
                    yield return new[] { x, y };
            }
        }
    }
}
