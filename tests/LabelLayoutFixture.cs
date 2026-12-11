using System;
using System.Linq;
using RevitModeler;

class LabelLayoutFixture
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static int Main()
    {
        var head = new LabelBox(-2, -1, 2, 1);
        var empty = new LabelBox[0];
        Func<LabelBox, double, double, bool> any = (box, x, y) => true;
        var first = LabelSearch.Candidates(head, 2, 1, empty, any).First();
        Check(first.SequenceEqual(new double[] { 0, 0 }), "Preserve a clear position");

        var neighbor = new LabelBox(-5, -1, 1, 1);
        var options = LabelSearch.Candidates(head, 2, 1, new[] { neighbor }, any).ToArray();
        Check(options.Length > 0, "Find another nearby position");
        Check(options.All(p => !head.Shift(p[0], p[1]).Expand(1).Overlaps(neighbor)), "Preserve the paper gap");
        Check(options.All(p => p[0]*p[0]+p[1]*p[1] <= 32*32), "Respect the search radius");
        var distances = options.Select(p => p[0]*p[0]+p[1]*p[1]);
        Check(distances.SequenceEqual(distances.OrderBy(d => d)), "Prefer nearby space");
        var twice = LabelSearch.Candidates(new LabelBox(-4,-2,4,2), 4, 2,
            new[] { new LabelBox(-10,-2,2,2) }, any).First();
        Check(twice[0] == 2*options[0][0] && twice[1] == 2*options[0][1], "View scale invariance");
        Check(!LabelSearch.Candidates(head, 2, 1, new[] { head.Expand(40) }, any).Any(), "Report no fit");
        var tray = new LabelStroke(0, 0, 100, 100, 1.5);
        Check(!tray.Intersects(new LabelBox(1,60,10,70)), "Use the free space beside a diagonal tray");
        Check(tray.Intersects(new LabelBox(9,10,11,12)), "Reject a tag on the tray");
        Check(tray.Intersects(new LabelBox(-1,-1,0,0)), "Include the end of a tray");

        var crop = new[] { new double[] {-8,-8}, new double[] {8,-8}, new double[] {8,8},
            new double[] {1,8}, new double[] {1,0}, new double[] {-1,0},
            new double[] {-1,8}, new double[] {-8,8} };
        Check(!new LabelBox(-3,1,3,3).Inside(crop), "Reject crossing a notch despite all four corners inside");
        Check(new LabelBox(-3,-5,3,-1).Inside(crop), "Allow a fully contained label");
        Check(!new LabelBox(-3,-9,3,-8).Inside(crop), "Reject touching a crop boundary");
        var crowded = new[] { head, head.Shift(6,0), head.Shift(0,-6) };
        var placement = LabelSearch.Candidates(head, 2, 1, crowded, (box,x,y) => box.Inside(crop)).ToArray();
        Check(placement.Length > 0, "Find a usable space in the cropped view");
        Check(placement.All(p => head.Shift(p[0],p[1]).Inside(crop)), "Respect obstacles and crop together");
        return 0;
    }
}
