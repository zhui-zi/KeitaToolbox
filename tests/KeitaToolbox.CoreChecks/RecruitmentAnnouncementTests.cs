using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace KeitaToolbox.CoreChecks;

[TestClass]
public sealed class RecruitmentAnnouncementTests
{
    private readonly RecruitmentAnnouncement recruitment = new();

    [TestMethod]
    public void ExistingSettingsDefaultToLocalEcho()
    {
        var settings = JsonConvert.DeserializeObject<DutySettings>("{}")!;
        Assert.AreEqual(RecruitmentOutput.Echo, settings.RecruitmentOutput);
        foreach (var output in Enum.GetValues<RecruitmentOutput>())
        {
            settings.RecruitmentOutput = output;
            var saved = JsonConvert.SerializeObject(settings);
            Assert.AreEqual(output, JsonConvert.DeserializeObject<DutySettings>(saved)!.RecruitmentOutput);
        }
    }

    [TestMethod]
    public void NativeCommentNeedsNoThirdPartyEcho()
    {
        recruitment.OnLogMessage(7455, 0);
        recruitment.OnLogMessage(7395, 0);
        recruitment.OnLogMessage(7396, 0, "  练习后半，打两把  ");
        recruitment.OnLogMessage(7446, 0);
        var output = recruitment.Complete(RecruitmentOutput.Echo);
        CollectionAssert.AreEqual(new[] { "练习后半，打两把" }, output.EchoLines);
        Assert.IsNull(output.Toast);
        AssertEmpty();
    }

    [TestMethod]
    public void RenderedJoinMessagesWorkWithoutQueuedLogEvents()
    {
        recruitment.OnSystemMessage("加入了队长组建的“歼灭战”队伍。", 100);
        recruitment.OnSystemMessage("■目的", 100);
        recruitment.OnSystemMessage("练习", 100);
        recruitment.OnSystemMessage("■自由留言", 100);
        recruitment.OnSystemMessage("  先看宏  ", 105);
        recruitment.OnSystemMessage("加入了跨服小队。", 110);
        var output = recruitment.Complete(RecruitmentOutput.Toast);
        Assert.AreEqual("先看宏", output.Toast);
        Assert.IsEmpty(output.EchoLines);
        AssertEmpty();
    }

    [TestMethod]
    public void DualOutputSplitsEchoLinesAndShowsOneToast()
    {
        recruitment.OnSystemMessage("■自由留言\r\n第一行\r\n \n 第二行\r第三行 ", 42);
        var output = recruitment.Complete(RecruitmentOutput.EchoAndToast);
        CollectionAssert.AreEqual(new[] { "第一行", "第二行", "第三行" }, output.EchoLines);
        Assert.AreEqual("第一行 · 第二行 · 第三行", output.Toast);
        AssertEmpty();
    }

    [TestMethod]
    [DataRow("加入了正常小队，招募信息为：")]
    [DataRow("加入了挖宝小队，招募信息为：")]
    [DataRow("招募信息为: ")]
    public void LegacyEchoStillWorksAndCannotTriggerItself(string prefix)
    {
        recruitment.OnEcho(prefix + "  传送后集合", 150);
        Assert.AreEqual("传送后集合", recruitment.Complete(RecruitmentOutput.Toast).Toast);
        recruitment.OnEcho("[招募] " + prefix + "传送后集合", 150);
        AssertEmpty();
    }

    [TestMethod]
    public void DuplicateSourcesProduceOneResultAndPreservePlainText()
    {
        const string comment = "/p 请勿解散小队 <se.1>";
        recruitment.OnLogMessage(7396, 0, comment);
        recruitment.OnSystemMessage("■自由留言", 0);
        recruitment.OnSystemMessage(comment, 1);
        recruitment.OnEcho("加入了正常小队，招募信息为：" + comment, 150);
        CollectionAssert.AreEqual(new[] { comment }, recruitment.Complete(RecruitmentOutput.Echo).EchoLines);
        AssertEmpty();
    }

    [TestMethod]
    public void APartyMemberLeavingDoesNotClearTheComment()
    {
        recruitment.OnLogMessage(7396, 0, "等补人");
        recruitment.OnLogMessage(69, 0);
        recruitment.OnSystemMessage("队友离开了小队。", 5);
        recruitment.OnSystemMessage("无法解散小队。", 6);
        Assert.AreEqual("等补人", recruitment.Complete(RecruitmentOutput.Toast).Toast);
    }

    [TestMethod]
    public void LocalLeaveDisbandOrNewListingClearsPreviousComment()
    {
        foreach (var id in new uint[] { 4, 5, 68, 70, 72, 73, 7447, 7448, 7455, 7456, 7466, 7467, 7468, 7469 })
        {
            recruitment.OnLogMessage(7396, 0, "上个队伍");
            recruitment.OnLogMessage(id, 0);
            AssertEmpty();
        }
        foreach (var message in new[] { "离开了队长的小队。", "小队解散了。 ", "跨服小队解散了。", "解散了小队。" })
        {
            recruitment.OnEcho("加入了正常小队，招募信息为：之前的留言", 0);
            recruitment.OnSystemMessage(message, 100);
            AssertEmpty();
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LateEchoFromDepartedPartyCannotRepopulateTheComment(bool native)
    {
        recruitment.OnLogMessage(7396, 0, "上个队伍");
        if (native)
            recruitment.OnLogMessage(68, 100);
        else
            recruitment.OnSystemMessage("离开了队长的小队。", 100);
        recruitment.OnEcho("加入了正常小队，招募信息为：上个队伍", 150);
        AssertEmpty();
    }

    [TestMethod]
    public void NewListingAllowsLegacyEchoAfterDeparture()
    {
        recruitment.OnLogMessage(7448, 0);
        recruitment.OnLogMessage(7456, 10);
        recruitment.OnEcho("加入了正常小队，招募信息为：新队伍", 150);
        Assert.AreEqual("新队伍", recruitment.Complete(RecruitmentOutput.Toast).Toast);
    }

    [TestMethod]
    public void DepartureDoesNotPermanentlyBlockEchoOnlyListings()
    {
        recruitment.OnLogMessage(7448, 100);
        recruitment.OnEcho("加入了正常小队，招募信息为：下一队", 314100);
        Assert.AreEqual("下一队", recruitment.Complete(RecruitmentOutput.Toast).Toast);
    }

    [TestMethod]
    public void NewNativeHeaderInvalidatesStaleCommentEvenIfBodyIsMissing()
    {
        recruitment.OnLogMessage(7396, 0, "上个队伍");
        recruitment.OnLogMessage(7395, 0);
        recruitment.OnSystemMessage("■自由留言", 10);
        recruitment.OnSystemMessage("本队留言", 20);
        Assert.AreEqual("本队留言", recruitment.Complete(RecruitmentOutput.Toast).Toast);
    }

    [TestMethod]
    public void NoCommentAndMissingBodyDoNotCaptureUnrelatedMessages()
    {
        recruitment.OnLogMessage(7396, 0, "旧留言");
        recruitment.OnLogMessage(7396, 0, null);
        recruitment.OnSystemMessage("■自由留言", 0);
        recruitment.OnSystemMessage("无留言", 0);
        AssertEmpty();
        recruitment.OnSystemMessage("■自由留言", 100);
        recruitment.OnSystemMessage("■任务搜索器设置", 120);
        recruitment.OnSystemMessage("无人数限制", 200);
        AssertEmpty();
        recruitment.OnSystemMessage("■自由留言", 300);
        recruitment.OnSystemMessage("无关系统信息", 5000);
        AssertEmpty();
    }

    [TestMethod]
    public void NewEmptyHeaderCannotReuseTheLastPartysEcho()
    {
        recruitment.OnEcho("加入了正常小队，招募信息为：旧留言", 0);
        recruitment.OnSystemMessage("■自由留言", 100);
        recruitment.OnSystemMessage("加入了跨服小队。", 150);
        AssertEmpty();
    }

    [TestMethod]
    public void NativeCommentTakesPrecedenceOverAnIncompleteEcho()
    {
        recruitment.OnLogMessage(7396, 0, "本周练习，第二阶段");
        recruitment.OnSystemMessage("■自由留言", 0);
        recruitment.OnSystemMessage("加入了跨服小队。", 1);
        recruitment.OnEcho("加入了正常小队，招募信息为：本周练习", 150);
        Assert.AreEqual("本周练习，第二阶段", recruitment.Complete(RecruitmentOutput.Toast).Toast);
    }

    [TestMethod]
    public void ClearDropsBothTheCapturedTextAndThePendingHeader()
    {
        recruitment.OnLogMessage(7396, 0, "旧留言");
        recruitment.OnSystemMessage("■自由留言", 100);
        recruitment.Clear();
        recruitment.OnSystemMessage("其他消息", 150);
        AssertEmpty();
    }

    private void AssertEmpty()
    {
        var output = recruitment.Complete(RecruitmentOutput.EchoAndToast);
        Assert.IsEmpty(output.EchoLines);
        Assert.IsNull(output.Toast);
    }
}
