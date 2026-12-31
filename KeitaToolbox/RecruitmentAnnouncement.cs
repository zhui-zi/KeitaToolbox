using System;

namespace KeitaToolbox;

internal sealed class RecruitmentAnnouncement
{
    public const uint CommentLogId = 7396;
    private const string Header = "■自由留言";
    private const string LegacyMarker = "招募信息为";
    private const int MessageWindowMs = 1500;
    private enum Source { None, Echo, System, Log }
    private Source source;
    private string? comment;
    private long? expectCommentUntil;
    private long? ignoreEchoUntil;

    public void Clear()
    {
        source = Source.None;
        comment = null;
        expectCommentUntil = null;
        ignoreEchoUntil = null;
    }

    public void OnLogMessage(uint id, long now, string? value = null)
    {
        switch (id)
        {
            case CommentLogId:
                Capture(value, Source.Log);
                break;
            case 4 or 5 or 68 or 70 or 72 or 73 or 7447 or 7448 or 7468 or 7469:
                LeaveParty(now);
                break;
            case 7395 or 7455 or 7456 or 7466 or 7467:
                Clear();
                break;
        }
    }

    public void OnSystemMessage(string text, long now)
    {
        text = text.Trim();
        if (text is "退出了小队。" or "解散了小队。" or "小队解散了。" or
            "解散了跨服小队。" or "跨服小队解散了。" or
            "解散了队员招募用的团队。" or "队员招募用的团队解散了。" ||
            (text.StartsWith("离开了", StringComparison.Ordinal) && text.EndsWith("的小队。", StringComparison.Ordinal)))
        {
            LeaveParty(now);
            return;
        }

        // The log queue is processed before the corresponding rendered chat lines.
        if (source == Source.Log)
            return;

        if (text.StartsWith("加入了", StringComparison.Ordinal) &&
            text.Contains("组建的“", StringComparison.Ordinal) && text.EndsWith("队伍。", StringComparison.Ordinal))
        {
            Clear();
            return;
        }

        if (text.StartsWith(Header, StringComparison.Ordinal))
        {
            Clear();
            var inline = text[Header.Length..].TrimStart(' ', '：', ':', '\r', '\n');
            if (inline.Length > 0)
                Capture(inline, Source.System);
            else
                expectCommentUntil = now + MessageWindowMs;
            return;
        }

        if (expectCommentUntil is not { } deadline)
            return;
        expectCommentUntil = null;
        if (now <= deadline && !text.StartsWith('■') &&
            !text.StartsWith("加入了跨服小队。", StringComparison.Ordinal))
            Capture(text, Source.System);
    }

    public void OnEcho(string text, long now)
    {
        if (source is Source.System or Source.Log || now <= ignoreEchoUntil)
            return;

        text = text.Trim();
        var index = text.IndexOf(LegacyMarker, StringComparison.Ordinal);
        if (index < 0)
            return;

        var prefix = text[..index].TrimEnd(' ', '，', ',');
        if (prefix.Length != 0 && !(prefix.StartsWith("加入了", StringComparison.Ordinal) &&
                                    prefix.EndsWith("小队", StringComparison.Ordinal)))
            return;

        var value = text[(index + LegacyMarker.Length)..].TrimStart();
        if (value.StartsWith('：') || value.StartsWith(':'))
            Capture(value[1..], Source.Echo);
    }

    public (string[] EchoLines, string? Toast) Complete(RecruitmentOutput output)
    {
        var value = comment;
        Clear();
        if (value == null)
            return ([], null);

        var lines = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (output == RecruitmentOutput.Toast ? [] : lines,
            output is RecruitmentOutput.Toast or RecruitmentOutput.EchoAndToast ? string.Join(" · ", lines) : null);
    }

    private void LeaveParty(long now)
    {
        Clear();
        // A companion echo can arrive just after a quick departure.
        ignoreEchoUntil = now + MessageWindowMs;
    }

    private void Capture(string? value, Source origin)
    {
        source = origin;
        expectCommentUntil = null;
        value = value?.Trim();
        comment = value is null or "" or "无留言" ? null : value;
    }
}
