using System.Text.RegularExpressions;

namespace MoyuReader.Core;

public sealed class Chapter
{
    public string Title;
    public int Start;   // 字符偏移（含标题行）
    public int End;     // 独占尾（下一章起点）

    public override string ToString() => Title;
}

/// <summary>
/// 章节解析器：单次逐行扫描，识别常见章节标题格式；
/// 无章节时按固定 5000 字符分段兜底。
/// </summary>
public static class ChapterParser
{
    private const int FallbackBlock = 5000;
    private const int MaxTitleLen = 50; // 章节标题行长度上限，过滤正文误判

    // 第xxx章/卷/节/回/集/部/篇（前缀允许少量空白）
    private static readonly Regex NumberedRx = new(
        @"^\s{0,4}第[0-9零一二三四五六七八九十百千万两〇]{1,10}[章卷节回集部篇]",
        RegexOptions.Compiled);

    // 序章/楔子/番外 等独立标题行
    private static readonly Regex SpecialRx = new(
        @"^\s{0,4}(序章|序言|序幕|自序|楔子|引子|番外|外传|尾声|后记|终章|大结局|结局|终卷)([\s：:、．.].{0,30})?\s*$",
        RegexOptions.Compiled);

    public static List<Chapter> Parse(string text)
    {
        var chapters = new List<Chapter>();
        int pos = 0, len = text.Length;

        while (pos < len)
        {
            int lineEnd = text.IndexOf('\n', pos);
            if (lineEnd < 0) lineEnd = len;
            int lineLen = lineEnd - pos;
            if (lineLen > 0 && text[pos + lineLen - 1] == '\r') lineLen--;

            if (lineLen > 0 && lineLen <= MaxTitleLen)
            {
                char first = FirstNonSpace(text, pos, lineLen);
                // 快速预筛：仅当行首字符可能是标题才跑正则
                if (first == '第' || first == '序' || first == '楔' || first == '引' ||
                    first == '番' || first == '外' || first == '尾' || first == '后' ||
                    first == '终' || first == '大' || first == '结' || first == '自')
                {
                    string line = text.Substring(pos, lineLen);
                    if (NumberedRx.IsMatch(line) || SpecialRx.IsMatch(line))
                    {
                        if (chapters.Count > 0) chapters[^1].End = pos;
                        chapters.Add(new Chapter { Title = line.Trim(), Start = pos, End = len });
                    }
                }
            }
            pos = lineEnd + 1;
        }

        if (chapters.Count == 0)
        {
            // 兜底：每 5000 字符一段
            for (int s = 0; s < len; s += FallbackBlock)
            {
                int e = Math.Min(s + FallbackBlock, len);
                chapters.Add(new Chapter { Title = $"第 {s / FallbackBlock + 1} 段", Start = s, End = e });
            }
            if (chapters.Count == 0)
                chapters.Add(new Chapter { Title = "(空文件)", Start = 0, End = 0 });
        }
        else if (chapters[0].Start > 0)
        {
            // 第一章之前的内容作为"开头"
            chapters.Insert(0, new Chapter { Title = "（开头）", Start = 0, End = chapters[0].Start });
        }

        return chapters;
    }

    private static char FirstNonSpace(string text, int pos, int lineLen)
    {
        for (int i = 0; i < lineLen; i++)
        {
            char c = text[pos + i];
            if (c != ' ' && c != '\t' && c != '\u3000') return c;
        }
        return '\0';
    }
}
