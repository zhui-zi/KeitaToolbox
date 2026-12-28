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

    [TestMethod]
    public void NearbyScoreUsesHudScaleAndSkipsTimersPercentagesAndOtherTeams()
    {
        List<(float X, float Y, string Text)> labels =
        [
            (80, 0, "双蛇党 500"), (100, 0, "65％"), (150, 2, "12:01"),
            (160, 23, "333"), (300, 16, "1,234"), (360, 0, "907/1600"),
        ];
        Assert.IsNull(PvpObjectives.NearbyScore(labels, 0, 0, 1));
        Assert.AreEqual(1234, PvpObjectives.NearbyScore(labels, 0, 0, 2));
        labels.RemoveAt(4);
        Assert.AreEqual(907, PvpObjectives.NearbyScore(labels, 0, 0, 2));
    }

    [TestMethod]
    public void ViewingADifferentMapPreservesCaptureTimeWithoutInventingNewCaptures()
    {
        var o = new PvpObjectives();
        o.Observe(888, 60585, 1, 2, "", 1000);
        o.Begin();
        o.Observe(888, 60586, 1, 2, "", 1300);
        o.Observe(888, 60585, 3, 4, "", 1300);
        o.Advance(7500);
        Assert.AreEqual(24, o.Points[0].Seconds);
        Assert.AreEqual(64, o.Pending[0]);
        o.Begin();
        o.Observe(888, 60586, 1, 2, "", 8300);
        o.Observe(888, 60586, 3, 4, "", 8300);
        Assert.AreEqual(23, o.Points[0].Seconds);
        Assert.IsNull(o.Points[1].Seconds);
        Assert.AreEqual(64, o.Pending[0]);
        o.Reset();
        Assert.IsEmpty(o.Points);
    }

    [TestMethod]
    public void CachedCalibrationFollowsPlayerMovementWithoutMovingFixedPins()
    {
        var enemy = new Vector2(7, 11);
        for (var axis = 0; axis < 4; axis++)
        {
            var fit = new PvpMapCalibration(new(320, 150), 4, axis, 2);
            foreach (var player in new[] { Vector2.Zero, new Vector2(3, 10), new Vector2(18, 3) })
            {
                var view = fit.View(Vector2.Zero, new(800, 600), player);
                Assert.IsLessThan(0.001f, Vector2.Distance(fit.Project(enemy), view.Transform(enemy - player)));
            }
        }
    }

    [TestMethod]
    public void EdgesKeepTheHorizontalSideAcrossTheCameraPlane()
    {
        var viewport = new Vector2(1920, 1080);
        foreach (var w in new[] { -4f, -0.000001f, 0f, 0.000001f, 4f })
        {
            var right = PvpGeometry.EdgeDirection(new(2, 0, 0, w), viewport);
            var left = PvpGeometry.EdgeDirection(new(-2, 0, 0, w), viewport);
            Assert.IsTrue(right.X > 0 && left.X < 0);
            Assert.AreEqual(-left.X, right.X);
        }
        Assert.AreEqual(Vector2.UnitY, PvpGeometry.EdgeDirection(new(0, 0, 0, -1), viewport));
        Assert.AreEqual(Vector2.Zero, PvpGeometry.EdgeDirection(new(float.NaN, 1, 2, 3), viewport));
    }
}
