/*
 * 文件职责：从已核验的公告和发行说明中选取当前语言的内容。
 * 旧版仍能显示全文。只在显示时分段，下载信息、签名原文和已读时间保持原样。
 */
namespace Sidetto.App;

internal static class LocalizedNotes
{
    /// <summary>发行说明沿用 Markdown 二级标题。单语、空段和重复标题都保留原文。</summary>
    internal static string ForDisplay(string notes)
    {
        if (!TrySplit(notes, "\n## English\n", out var chinese, out var english)) return notes;
        return (DisplayLanguage.IsEnglish ? english : chinese).ReplaceLineEndings();
    }

    /// <summary>公告为纯文本，英文标题占独立一行。两种语言共用一个发布时间和适用版本范围。</summary>
    internal static (string Title, string Body) Notice(string title, string body)
    {
        if (TrySplit(body, "\n\nEnglish\n\n", out var chinese, out var english))
        {
            int line = english.IndexOf('\n');
            if (line is > 0 and <= 36 && !string.IsNullOrWhiteSpace(english[(line + 1)..]))
                return DisplayLanguage.IsEnglish
                    ? (english[..line], english[(line + 1)..].Trim().ReplaceLineEndings())
                    : (title, chinese.ReplaceLineEndings());
        }
        return (title, body.ReplaceLineEndings());
    }

    /// <summary>忽略不同平台的换行符，仅接受一处分隔标记和两段非空正文。</summary>
    private static bool TrySplit(string body, string marker, out string chinese, out string english)
    {
        var sections = body.ReplaceLineEndings("\n").Split(marker, 3, StringSplitOptions.TrimEntries);
        chinese = sections[0];
        english = sections.Length == 2 ? sections[1] : "";
        return chinese.Length > 0 && english.Length > 0;
    }
}
