// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Small dependency-free Markdown to FlowDocument renderer for GitHub release notes.
/// Supports headings, lists, fenced code, blockquotes, rules and common inline spans.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly Regex InlinePattern = new(
        @"(\*\*(?<bold>.+?)\*\*)|(\*(?<italic>[^*\n]+?)\*)|(`(?<code>[^`\n]+?)`)|(\[(?<text>[^\]]+)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\))",
        RegexOptions.Compiled);

    public static FlowDocument Render(string? markdown)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0, 0, 14, 0),
            FontFamily = ResolveFont(),
            FontSize = 13,
            LineHeight = 20,
            TextAlignment = TextAlignment.Left,
            Foreground = ResolveBrush("TextFillColorPrimaryBrush", Brushes.Gainsboro),
        };
        TextOptions.SetTextFormattingMode(doc, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(doc, TextRenderingMode.ClearType);
        if (string.IsNullOrWhiteSpace(markdown)) return doc;
        if (markdown.Length > 512 * 1024) markdown = markdown[..(512 * 1024)];

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { i++; continue; }

            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                i++;
                var code = new List<string>();
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    code.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                var p = new Paragraph
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                    FontSize = 12,
                    Foreground = ResolveBrush("TextFillColorSecondaryBrush", Brushes.LightGray),
                    Margin = new Thickness(0, 4, 0, 8),
                    LineHeight = 18,
                    TextAlignment = TextAlignment.Left,
                };
                p.Inlines.Add(new Run(string.Join('\n', code)));
                doc.Blocks.Add(p);
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                int level = trimmed.TakeWhile(c => c == '#').Count();
                string text = trimmed[Math.Min(level, trimmed.Length)..].Trim();
                var p = new Paragraph
                {
                    FontSize = level <= 1 ? 16 : level == 2 ? 14 : 13,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, level <= 1 ? 2 : 10, 0, 4),
                    TextAlignment = TextAlignment.Left,
                };
                AddInlines(p, text);
                doc.Blocks.Add(p);
                i++;
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                doc.Blocks.Add(new Paragraph
                {
                    BorderBrush = ResolveBrush("CardStrokeColorDefaultBrush", Brushes.DimGray),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Margin = new Thickness(0, 8, 0, 8),
                    TextAlignment = TextAlignment.Left,
                });
                i++;
                continue;
            }

            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                var quote = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith(">", StringComparison.Ordinal))
                {
                    quote.Add(lines[i].TrimStart()[1..].TrimStart());
                    i++;
                }
                var p = new Paragraph
                {
                    Padding = new Thickness(10, 2, 0, 2),
                    BorderBrush = ResolveBrush("AccentFillColorDefaultBrush", Brushes.SteelBlue),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Foreground = ResolveBrush("TextFillColorSecondaryBrush", Brushes.LightGray),
                    Margin = new Thickness(0, 4, 0, 8),
                    TextAlignment = TextAlignment.Left,
                };
                AddInlines(p, string.Join(" ", quote));
                doc.Blocks.Add(p);
                continue;
            }

            if (IsBullet(trimmed, out string firstItem))
            {
                var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(16, 2, 0, 6) };
                while (i < lines.Length && IsBullet(lines[i].TrimStart(), out var item))
                {
                    var li = new ListItem(BuildParagraph(item));
                    list.ListItems.Add(li);
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            if (IsOrdered(trimmed, out _))
            {
                var list = new List { MarkerStyle = TextMarkerStyle.Decimal, Margin = new Thickness(16, 2, 0, 6) };
                while (i < lines.Length && IsOrdered(lines[i].TrimStart(), out var item))
                {
                    list.ListItems.Add(new ListItem(BuildParagraph(item)));
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            var paragraphLines = new List<string>();
            while (i < lines.Length)
            {
                var next = lines[i].TrimStart();
                if (string.IsNullOrWhiteSpace(next) || next.StartsWith("#", StringComparison.Ordinal) ||
                    next.StartsWith("```", StringComparison.Ordinal) || IsBullet(next, out _) || IsOrdered(next, out _) ||
                    next.StartsWith(">", StringComparison.Ordinal) || next is "---" or "***" or "___")
                    break;
                paragraphLines.Add(lines[i].Trim());
                i++;
            }
            doc.Blocks.Add(BuildParagraph(string.Join(" ", paragraphLines)));
        }
        return doc;
    }

    private static Paragraph BuildParagraph(string text)
    {
        var p = new Paragraph
        {
            Margin = new Thickness(0, 2, 0, 6),
            LineHeight = 20,
            TextAlignment = TextAlignment.Left,
        };
        AddInlines(p, text);
        return p;
    }

    private static bool IsBullet(string line, out string item)
    {
        item = string.Empty;
        if (line.Length >= 2 && (line[0] == '-' || line[0] == '*' || line[0] == '+' || line[0] == '•') && char.IsWhiteSpace(line[1]))
        {
            item = line[2..].Trim();
            return true;
        }
        return false;
    }

    private static bool IsOrdered(string line, out string item)
    {
        item = string.Empty;
        int idx = 0;
        while (idx < line.Length && char.IsDigit(line[idx])) idx++;
        if (idx > 0 && idx + 1 < line.Length && line[idx] == '.' && char.IsWhiteSpace(line[idx + 1]))
        {
            item = line[(idx + 2)..].Trim();
            return true;
        }
        return false;
    }

    private static void AddInlines(Paragraph paragraph, string text)
    {
        var primary = ResolveBrush("TextFillColorPrimaryBrush", Brushes.Gainsboro);
        var secondary = ResolveBrush("TextFillColorSecondaryBrush", Brushes.LightGray);
        var accent = ResolveBrush("AccentTextFillColorPrimaryBrush", Brushes.SkyBlue);
        int pos = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > pos)
                paragraph.Inlines.Add(new Run(text[pos..match.Index]) { Foreground = primary });
            if (match.Groups["bold"].Success)
            {
                paragraph.Inlines.Add(new Run(match.Groups["bold"].Value) { FontWeight = FontWeights.SemiBold, Foreground = primary });
            }
            else if (match.Groups["italic"].Success)
            {
                paragraph.Inlines.Add(new Run(match.Groups["italic"].Value) { FontStyle = FontStyles.Italic, Foreground = primary });
            }
            else if (match.Groups["code"].Success)
            {
                paragraph.Inlines.Add(new Run(match.Groups["code"].Value)
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                    FontSize = 13,
                    Foreground = primary,
                });
            }
            else if (match.Groups["text"].Success && match.Groups["url"].Success)
            {
                string url = match.Groups["url"].Value;
                if (AppEnvironment.TryGetWebUri(url, out var safeUri))
                {
                    var link = new Hyperlink(new Run(match.Groups["text"].Value)) { Foreground = accent, TextDecorations = null };
                    try
                    {
                        link.NavigateUri = safeUri;
                        link.RequestNavigate += (_, args) =>
                        {
                            AppEnvironment.OpenUrl(safeUri.AbsoluteUri);
                            args.Handled = true;
                        };
                    }
                    catch { }
                    paragraph.Inlines.Add(link);
                }
                else
                {
                    paragraph.Inlines.Add(new Run(match.Groups["text"].Value) { Foreground = primary });
                }
            }
            pos = match.Index + match.Length;
        }
        if (pos < text.Length) paragraph.Inlines.Add(new Run(text[pos..]) { Foreground = primary });
    }

    private static Brush ResolveBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static FontFamily ResolveFont() =>
        Application.Current?.TryFindResource("AppFontFamily") as FontFamily
        ?? new FontFamily("Segoe UI, Microsoft YaHei UI, Segoe UI Variable Text");
}
