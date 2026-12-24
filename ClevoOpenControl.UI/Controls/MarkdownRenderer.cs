// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Small dependency-free Markdown to RichTextBlock renderer for release notes.
/// Supports headings, lists, fenced code, blockquotes, rules and common inline spans.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly Regex InlinePattern = new(
        @"(\*\*(?<bold>.+?)\*\*)|(\*(?<italic>[^*\n]+?)\*)|(`(?<code>[^`\n]+?)`)|(\[(?<text>[^\]]+)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\))",
        RegexOptions.Compiled);

    public static RichTextBlock Render(string? markdown, FrameworkElement? themeSource = null)
    {
        var target = new RichTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = ResolveFont(),
            FontSize = 13,
        };
        RenderInto(target, markdown, themeSource);
        return target;
    }

    public static void RenderInto(RichTextBlock target, string? markdown) =>
        RenderInto(target, markdown, null);

    public static void RenderInto(RichTextBlock target, string? markdown, FrameworkElement? themeSource)
    {
        target.Blocks.Clear();
        var source = themeSource ?? target;
        target.FontFamily = ResolveFont();
        target.FontSize = 13;
        target.Foreground = ThemeResources.PrimaryText(source);
        if (string.IsNullOrWhiteSpace(markdown)) return;
        var secondary = ThemeResources.SecondaryText(source);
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
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                    FontSize = 12,
                    Foreground = secondary,
                    Margin = new Thickness(0, 4, 0, 8),
                    LineHeight = 18,
                    TextAlignment = TextAlignment.Left,
                };
                p.Inlines.Add(new Run { Text = string.Join('\n', code) });
                target.Blocks.Add(p);
                continue;
            }

            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                string text = trimmed[Math.Min(level, trimmed.Length)..].Trim();
                var p = new Paragraph
                {
                    FontSize = level <= 1 ? 16 : level == 2 ? 14 : 13,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, level <= 1 ? 2 : 10, 0, 4),
                    TextAlignment = TextAlignment.Left,
                };
                AddInlines(p, text, source);
                target.Blocks.Add(p);
                i++;
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                var p = new Paragraph
                {
                    Foreground = secondary,
                    Margin = new Thickness(0, 8, 0, 8),
                    TextAlignment = TextAlignment.Left,
                };
                p.Inlines.Add(new Run { Text = "────────────────────────────" });
                target.Blocks.Add(p);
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
                    Foreground = secondary,
                    Margin = new Thickness(14, 4, 0, 8),
                    TextAlignment = TextAlignment.Left,
                };
                AddInlines(p, "▎ " + string.Join(" ", quote), source);
                target.Blocks.Add(p);
                continue;
            }

            if (IsBullet(trimmed, out string firstItem))
            {
                while (i < lines.Length && IsBullet(lines[i].TrimStart(), out var item))
                {
                    var p = BuildParagraph("• " + item, source);
                    p.Margin = new Thickness(14, 2, 0, 6);
                    target.Blocks.Add(p);
                    i++;
                }
                continue;
            }

            if (IsOrdered(trimmed, out _))
            {
                int number = 1;
                while (i < lines.Length && IsOrdered(lines[i].TrimStart(), out var item))
                {
                    var p = BuildParagraph($"{number}. {item}", source);
                    p.Margin = new Thickness(14, 2, 0, 6);
                    target.Blocks.Add(p);
                    number++;
                    i++;
                }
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
            if (paragraphLines.Count > 0)
                target.Blocks.Add(BuildParagraph(string.Join(" ", paragraphLines), source));
        }
    }

    private static Paragraph BuildParagraph(string text, FrameworkElement themeSource)
    {
        var p = new Paragraph
        {
            Margin = new Thickness(0, 2, 0, 6),
            LineHeight = 20,
            TextAlignment = TextAlignment.Left,
        };
        AddInlines(p, text, themeSource);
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

    private static void AddInlines(Paragraph paragraph, string text, FrameworkElement themeSource)
    {
        var primary = ThemeResources.PrimaryText(themeSource);
        var accent = ThemeResources.Brush(themeSource, "AccentTextFillColorPrimaryBrush",
            ThemeResources.AccentColor(themeSource));
        int pos = 0;
        foreach (Match match in InlinePattern.Matches(text))
        {
            if (match.Index > pos)
                paragraph.Inlines.Add(new Run { Text = text[pos..match.Index], Foreground = primary });
            if (match.Groups["bold"].Success)
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = match.Groups["bold"].Value,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                });
            }
            else if (match.Groups["italic"].Success)
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = match.Groups["italic"].Value,
                    FontStyle = Windows.UI.Text.FontStyle.Italic,
                    Foreground = primary,
                });
            }
            else if (match.Groups["code"].Success)
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = match.Groups["code"].Value,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                    FontSize = 12,
                    Foreground = primary,
                });
            }
            else if (match.Groups["text"].Success && match.Groups["url"].Success)
            {
                string url = match.Groups["url"].Value;
                if (AppEnvironment.TryGetWebUri(url, out var safeUri))
                {
                    var link = new Hyperlink { Foreground = accent, NavigateUri = safeUri };
                    link.Inlines.Add(new Run { Text = match.Groups["text"].Value });
                    paragraph.Inlines.Add(link);
                }
                else
                {
                    paragraph.Inlines.Add(new Run { Text = match.Groups["text"].Value, Foreground = primary });
                }
            }
            pos = match.Index + match.Length;
        }
        if (pos < text.Length) paragraph.Inlines.Add(new Run { Text = text[pos..], Foreground = primary });
    }

    private static FontFamily ResolveFont() =>
        ThemeResources.TryResource("AppFontFamily", out FontFamily font)
            ? font
            : new FontFamily("Segoe UI, Microsoft YaHei UI, Segoe UI Variable Text");
}
