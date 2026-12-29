using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class PvpMapTests
{
    [TestMethod]
    public void SceneMarkersFollowEveryFrameWithoutMovingTheCombatSnapshot()
    {
        var player = PvpTestData.Actor(2);
        var scanned = player.Position;
        for (var frame = 1; frame <= 12; frame++)
        {
            var current = scanned + new Vector3(0.05f, 0.01f, -0.02f) * frame;
            Assert.AreEqual(current, player.ScenePosition(player.Id, current));
            Assert.AreEqual(scanned, player.Position);
        }
        var landing = new Vector3(-20, 3, 40);
        Assert.AreEqual(landing, player.ScenePosition(player.Id, landing));
        Assert.AreEqual(scanned, player.Position);
    }

    [TestMethod]
    public void SceneMarkersRejectReusedSlotsAndInvalidCoordinates()
    {
        var player = PvpTestData.Actor(2);
        Assert.IsNull(player.ScenePosition(3, Vector3.One));
        Assert.IsNull(player.ScenePosition(2, new(float.NaN, 0, 1)));
        Assert.IsNull(player.ScenePosition(2, new(0, float.PositiveInfinity, 1)));
        Assert.AreEqual(Vector3.Zero, player.ScenePosition(2, Vector3.Zero));
    }

    [TestMethod]
    public void FrontlineRadarUsesBattalionRegardlessOfEnemyOrCustomMarkerSettings()
    {
        var d = new PvpDisplay { FollowTeam = false, EnemyColor = Vector4.One, AllyColor = Vector4.Zero };
        var unit = PvpTestData.Actor(2);
        var colors = new[] { new Vector4(0.96f, 0.36f, 0.40f, 1), new Vector4(0.98f, 0.77f, 0.27f, 1),
            new Vector4(0.27f, 0.65f, 0.96f, 1) };
        CollectionAssert.AreEqual(new[] { "黑涡团", "双蛇党", "恒辉队" }, PvpObjectives.Names);
        foreach (var enemy in new[] { true, false })
        {
            unit.Enemy = enemy;
            var fallback = enemy ? d.EnemyColor : d.AllyColor;
            for (var i = 0; i < colors.Length; i++)
            {
                unit.Team = i;
                Assert.AreEqual(colors[i], d.RadarTint(PvpDuty.Frontline, unit));
                Assert.AreEqual(fallback, d.MarkerTint(PvpDuty.Frontline, unit));
                Assert.AreEqual(fallback, d.RadarTint(PvpDuty.Crystal, unit));
                Assert.AreEqual(fallback, d.RadarTint(PvpDuty.Other, unit));
            }
            foreach (var unknown in new[] { -1, 3, 4, 255 })
            {
                unit.Team = unknown;
                Assert.AreEqual(fallback, d.RadarTint(PvpDuty.Frontline, unit));
            }
        }
        d.FollowTeam = true;
        var markerColors = new[] { d.TeamOne, d.TeamTwo, d.TeamThree };
        for (var i = 0; i < colors.Length; i++)
        {
            unit.Team = i;
            Assert.AreEqual(markerColors[i], d.MarkerTint(PvpDuty.Frontline, unit));
            Assert.AreEqual(colors[i], d.RadarTint(PvpDuty.Frontline, unit));
        }
    }

    [TestMethod]
    public void JournalIconsSkipClassesInsertedBetweenJobs()
    {
        Assert.AreEqual(0u, PvpJobGlyph.Icon(0));
        Assert.AreEqual(62308u, PvpJobGlyph.Icon(26));
        Assert.AreEqual(62309u, PvpJobGlyph.Icon(29));
        Assert.AreEqual(62401u, PvpJobGlyph.Icon(19));
        Assert.AreEqual(62408u, PvpJobGlyph.Icon(27));
        Assert.AreEqual(62411u, PvpJobGlyph.Icon(31));
        Assert.AreEqual(62422u, PvpJobGlyph.Icon(42));
        var icons = PvpJobs.All.Select(PvpJobGlyph.Icon).ToArray();
        Assert.IsTrue(icons.All(id => id is >= 62401 and <= 62422));
        Assert.AreEqual(PvpJobs.All.Length, icons.Distinct().Count());
    }

    [TestMethod]
    public void GlowKeepsWhiteStrokesAndTransparentEdgesAcrossAllTiles()
    {
        byte[] source = [24, 136, 200, 118, 255, 255, 255, 255, 25, 131, 205, 0, 144, 194, 227, 255];
        var atlas = PvpJobGlyph.Atlas(source, 2);
        Assert.AreEqual(4 * source.Length, atlas.Length);
        CollectionAssert.AreEqual(new byte[] { 179, 67, 75, 118 }, atlas[..4]);
        CollectionAssert.AreEqual(new byte[] { 183, 144, 50, 118 }, atlas[8..12]);
        CollectionAssert.AreEqual(new byte[] { 50, 121, 179, 118 }, atlas[16..20]);
        CollectionAssert.AreEqual(new byte[] { 255, 255, 255, 118 }, atlas[24..28]);
        for (var i = 0; i < 32; i += 8)
        {
            CollectionAssert.AreEqual(new byte[] { 255, 255, 255, 255 }, atlas[(i + 4)..(i + 8)]);
            Assert.AreEqual((byte)0, atlas[i + 35]);
            Assert.IsTrue(atlas[i + 36] >= atlas[i] && atlas[i + 37] >= atlas[i + 1]);
        }
        Assert.AreEqual((byte)24, source[0]);
        Assert.AreEqual((byte)118, source[3]);
    }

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
    public void FullWidthMapLabelsKeepTimeProgressAndScoreSeparate()
    {
        var points = new PvpObjectives();
        points.Observe(431, 0, 1, 2, "恒辉队 亚拉戈石文 ６０％ １５秒", 1000);
        points.Observe(431, 0, 3, 4, "黑涡团 亚拉戈石文 ０１：３０", 1000);
        Assert.AreEqual(60, points.Points[0].Percent);
        Assert.AreEqual(15, points.Points[0].Seconds);
        Assert.AreEqual(90, points.Points[1].Seconds);
        Assert.AreEqual(1308, PvpObjectives.Score("０１：３０ 双蛇党 １，３０８ ／ １６００"));
    }

    [TestMethod]
    [DataRow("/ 1600")]
    [DataRow("黑涡团 — / 1,600")]
    [DataRow("双蛇党 ／ １，６００")]
    public void ScoreLimitAloneIsNotTheCurrentScore(string label)
        => Assert.IsNull(PvpObjectives.Score(label));

    [TestMethod]
    public void ExpiredOvooProgressDoesNotKeepAddingPointsOnAnotherMap()
    {
        var points = new PvpObjectives();
        points.Observe(888, 60596, 1, 2, "10% 3秒", 1000);
        points.Observe(888, 60596, 3, 4, "50%", 1000);
        Assert.AreEqual(96, points.Pending[2]);
        points.Advance(4000);
        Assert.AreEqual(80, points.Pending[2]);
        points.Advance(31000);
        Assert.IsNull(points.Pending[2]);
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
