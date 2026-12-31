using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class AdventurerPlateNamesTests
{
    [TestMethod]
    [DataRow(10, 134, "战队演武逆红一式")]
    [DataRow(11, 291, "大惊小怪")]
    [DataRow(2, 29069, "列阵")]
    public void UnnamedPoseUsesItsReferencedSheet(int type, int referenceId, string expected)
    {
        var actual = AdventurerPlateNames.Pose(" ", (byte)type, (uint)referenceId,
            id => id switch { 134 => "战队演武逆红一式", 291 => "大惊小怪", _ => null },
            id => id switch { 134 => "水流环", 29069 => "列阵", _ => null });

        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    public void ExplicitPoseNameTakesPrecedenceOverEmote()
    {
        Assert.AreEqual("陆行鸟之笔",
            AdventurerPlateNames.Pose("陆行鸟之笔", 11, 224, _ => "黑色陆行鸟之笔", _ => null));
    }

    [TestMethod]
    [DataRow(10, 0)]
    [DataRow(11, 999)]
    [DataRow(20, 134)]
    [DataRow(0, 134)]
    public void MissingReferenceNeverBorrowsAnUnrelatedName(int type, int referenceId)
    {
        Assert.IsNull(AdventurerPlateNames.Pose("", (byte)type, (uint)referenceId,
            id => id == 999 ? null : "其他动作", _ => "其他技能"));
    }

    [TestMethod]
    [DataRow("表情：吃惊", "吃惊")]
    [DataRow("微笑", "微笑")]
    [DataRow(null, null)]
    public void ExpressionOmitsTheExistingLabel(string? name, string? expected)
    {
        Assert.AreEqual(expected, AdventurerPlateNames.Expression(name));
    }
}
