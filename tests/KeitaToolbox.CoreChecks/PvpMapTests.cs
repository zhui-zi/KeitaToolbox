using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpMapTests
{
    [TestMethod]
    public void ClockAndProgressDoNotBecomeScoreValues()
    {
        Assert.IsNull(PvpObjectives.Score("黑涡团 65％"));
        Assert.IsNull(PvpObjectives.Score("01:59"));
        Assert.IsNull(PvpObjectives.Score("120秒"));
        Assert.AreEqual(907, PvpObjectives.Score("战略值: 907/1200"));
        Assert.AreEqual(1308, PvpObjectives.Score("双蛇党：1,308 / 1600"));
        Assert.AreEqual(475, PvpObjectives.Score("03:01 恒辉队 475"));
    }

    [TestMethod]
    public void UnknownTomelithRankDoesNotInventAnEstimate()
    {
        var points = new PvpObjectives();
        points.Observe(431, 0, 12, 15, "恒辉队 亚拉戈石文 60% 1:00", 1000);
        Assert.AreEqual(1, points.Points.Count);
        Assert.AreEqual(60, points.Points[0].Percent);
        Assert.AreEqual(60, points.Points[0].Seconds);
        Assert.IsNull(points.Pending[2]);
    }

    [TestMethod]
    public void CalibrationNeedsAnUnambiguousBaseline()
    {
        var a = new PvpMapAnchor(Vector2.Zero, new(200, 150), true);
        var b = new PvpMapAnchor(new(10, 0), new(200, 170), false);
        Assert.IsNull(PvpMapCalibration.Fit([a]));
        Assert.IsNull(PvpMapCalibration.Fit([a with { Local = false }, b]));
        Assert.IsNull(PvpMapCalibration.Fit([a, b with { World = Vector2.Zero }]));
        Assert.IsNull(PvpMapCalibration.Fit([a, b with { Screen = new(float.NaN) }]));
        var fit = PvpMapCalibration.Fit([a, b]);
        Assert.IsNotNull(fit);
        Assert.AreEqual(2f, fit.Value.Scale, 0.001f);
        Assert.AreEqual(new Vector2(180, 150), fit.Value.Project(new(0, 10)));
    }

    [TestMethod]
    public void CalibrationDiscardsBadIconsButCannotDiscardTheLocalPin()
    {
        PvpMapAnchor[] anchors =
        [
            new(new(0, 0), new(70, 100), false),
            new(new(0, 20), new(70, 160), false),
            new(new(10, 0), new(100, 100), false),
            new(new(-10, 1), new(800, 600), false),
        ];
        var fit = PvpMapCalibration.Fit(anchors);
        Assert.IsNotNull(fit);
        Assert.AreEqual(3, fit.Value.Matches);
        Assert.AreEqual(new Vector2(100, 160), fit.Value.Project(new(10, 20)));
        anchors[3] = anchors[3] with { Local = true };
        Assert.IsNull(PvpMapCalibration.Fit(anchors));
    }
}
