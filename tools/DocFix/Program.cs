using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// 用于修订 Markdown 文档的辅助工具：按「起始标记」定位块并替换。
// 之所以用 C# 而不是 PowerShell：PS 5.1 按 ANSI 解析脚本，含中文的 heredoc 极易乱码。
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("用法: DocFix <md文件> <命令> [参数...]"); return 2; }
        var path = args[0];
        var cmd = args[1];
        var utf8 = new UTF8Encoding(false);
        var lines = new List<string>(File.ReadAllLines(path, utf8));

        switch (cmd)
        {
            case "replace-block":
            {
                // replace-block <起始前缀> <结束前缀(不含)> <内容文件>
                var startPrefix = args[2];
                var endPrefix = args[3];
                var contentFile = args[4];
                var newLines = File.ReadAllLines(contentFile, utf8);

                int s = lines.FindIndex(l => l.StartsWith(startPrefix, StringComparison.Ordinal));
                if (s < 0) { Console.Error.WriteLine($"未找到起始：{startPrefix}"); return 1; }
                int e = lines.FindIndex(s + 1, l => l.StartsWith(endPrefix, StringComparison.Ordinal));
                if (e < 0) { Console.Error.WriteLine($"未找到结束：{endPrefix}"); return 1; }

                lines.RemoveRange(s, e - s);
                lines.InsertRange(s, newLines);
                Console.WriteLine($"替换 L{s + 1}..L{e}（{e - s} 行 → {newLines.Length} 行）");
                break;
            }
            case "replace-line":
            {
                // replace-line <行首前缀> <内容文件(单行)>
                var startPrefix = args[2];
                var contentFile = args[3];
                var newText = File.ReadAllText(contentFile, utf8).TrimEnd('\r', '\n');

                int s = lines.FindIndex(l => l.StartsWith(startPrefix, StringComparison.Ordinal));
                if (s < 0) { Console.Error.WriteLine($"未找到行首：{startPrefix}"); return 1; }
                Console.WriteLine($"替换 L{s + 1}");
                Console.WriteLine($"  旧: {Trunc(lines[s])}");
                Console.WriteLine($"  新: {Trunc(newText)}");
                lines[s] = newText;
                break;
            }
            case "insert-after":
            {
                // insert-after <行首前缀> <内容文件>
                var startPrefix = args[2];
                var contentFile = args[3];
                var newLines = File.ReadAllLines(contentFile, utf8);

                int s = lines.FindIndex(l => l.StartsWith(startPrefix, StringComparison.Ordinal));
                if (s < 0) { Console.Error.WriteLine($"未找到行首：{startPrefix}"); return 1; }
                lines.InsertRange(s + 1, newLines);
                Console.WriteLine($"在 L{s + 1} 后插入 {newLines.Length} 行");
                break;
            }
            case "show":
            {
                // show <正则>
                var pattern = args[2];
                var re = new System.Text.RegularExpressions.Regex(pattern);
                for (int i = 0; i < lines.Count; i++)
                    if (re.IsMatch(lines[i])) Console.WriteLine($"L{i + 1}: {Trunc(lines[i], 100)}");
                return 0;
            }
            default:
                Console.Error.WriteLine($"未知命令：{cmd}");
                return 2;
        }

        File.WriteAllLines(path, lines, utf8);
        Console.WriteLine("已保存");
        return 0;
    }

    private static string Trunc(string s, int n = 70) => s.Length <= n ? s : s[..n] + "…";
}