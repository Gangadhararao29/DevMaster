using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevMaster.Core.Interfaces;
using DevMaster.Core.Validation;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DevMaster.Desktop.Services;

public sealed record MarkdownOutlineItem(int Level, string Title, string ElementTag);

public sealed record MarkdownRenderOutput(FlowDocument Document, IReadOnlyList<MarkdownOutlineItem> Outline);

/// <summary>
/// Converts Markdown source via Markdig into a native WPF FlowDocument with safe hyperlinks,
/// syntax-styled code blocks, tables, heading outline tags, and bounded relative image resolution.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public static async Task<MarkdownRenderOutput> RenderAsync(
        string markdown,
        string? projectId,
        string? repositoryId,
        IRepositoryReadmeService? readmeService,
        CancellationToken cancellationToken = default)
    {
        markdown = NormalizeSafeHtml(markdown);

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(12),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            LineHeight = 22,
            Foreground = TryFindBrush("TextPrimaryBrush") ?? Brushes.Black
        };

        var outline = new List<MarkdownOutlineItem>();
        var ast = Markdown.Parse(markdown ?? string.Empty, Pipeline);
        var headingCounter = 0;

        foreach (var block in ast)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wpfBlock = await ConvertBlockAsync(block, projectId, repositoryId, readmeService, outline, () => ++headingCounter, cancellationToken)
                .ConfigureAwait(true);
            if (wpfBlock is not null)
            {
                doc.Blocks.Add(wpfBlock);
            }
        }

        return new MarkdownRenderOutput(doc, outline);
    }

    private static async Task<System.Windows.Documents.Block?> ConvertBlockAsync(
        Markdig.Syntax.Block block,
        string? projectId,
        string? repositoryId,
        IRepositoryReadmeService? readmeService,
        List<MarkdownOutlineItem> outline,
        Func<int> nextHeadingId,
        CancellationToken cancellationToken)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var para = new Paragraph
                {
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, heading.Level == 1 ? 6 : 14, 0, 6),
                    FontSize = heading.Level switch
                    {
                        1 => 24,
                        2 => 20,
                        3 => 17,
                        4 => 15,
                        _ => 14
                    }
                };
                var tag = $"heading-{nextHeadingId()}";
                para.Tag = tag;
                await AppendInlinesAsync(para.Inlines, heading.Inline, projectId, repositoryId, readmeService, cancellationToken);
                var plainTitle = ExtractPlainText(heading.Inline);
                if (!string.IsNullOrWhiteSpace(plainTitle))
                {
                    outline.Add(new MarkdownOutlineItem(heading.Level, plainTitle, tag));
                }
                return para;
            }

            case ParagraphBlock paragraph:
            {
                var para = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
                await AppendInlinesAsync(para.Inlines, paragraph.Inline, projectId, repositoryId, readmeService, cancellationToken);
                return para;
            }

            case CodeBlock codeBlock:
            {
                var text = codeBlock.Lines.ToString();
                var codePara = new Paragraph(new Run(text))
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 12.5,
                    Margin = new Thickness(0),
                    Padding = new Thickness(12),
                    Background = TryFindBrush("SurfaceSecondaryBrush") ?? new SolidColorBrush(Color.FromRgb(243, 244, 246)),
                    Foreground = TryFindBrush("TextPrimaryBrush") ?? Brushes.Black
                };
                return codePara;
            }

            case QuoteBlock quote:
            {
                var section = new Section
                {
                    BorderBrush = TryFindBrush("AccentBrush") ?? Brushes.Teal,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 2, 0, 2),
                    Margin = new Thickness(0, 6, 0, 10)
                };
                foreach (var child in quote)
                {
                    var converted = await ConvertBlockAsync(child, projectId, repositoryId, readmeService, outline, nextHeadingId, cancellationToken);
                    if (converted is not null)
                    {
                        section.Blocks.Add(converted);
                    }
                }
                return section;
            }

            case ListBlock listBlock:
            {
                var wpfList = new System.Windows.Documents.List
                {
                    MarkerStyle = listBlock.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(16, 0, 0, 10)
                };

                foreach (var itemObj in listBlock)
                {
                    if (itemObj is not ListItemBlock item) continue;
                    var listItem = new ListItem();
                    foreach (var child in item)
                    {
                        var converted = await ConvertBlockAsync(child, projectId, repositoryId, readmeService, outline, nextHeadingId, cancellationToken);
                        if (converted is not null)
                        {
                            listItem.Blocks.Add(converted);
                        }
                    }
                    wpfList.ListItems.Add(listItem);
                }
                return wpfList;
            }

            case Markdig.Extensions.Tables.Table mdTable:
            {
                var table = new System.Windows.Documents.Table
                {
                    CellSpacing = 0,
                    Margin = new Thickness(0, 4, 0, 12),
                    BorderBrush = TryFindBrush("BorderSubtleBrush") ?? Brushes.LightGray,
                    BorderThickness = new Thickness(1)
                };

                var rowGroup = new TableRowGroup();
                foreach (var rowObj in mdTable)
                {
                    if (rowObj is not Markdig.Extensions.Tables.TableRow mdRow) continue;
                    var wpfRow = new System.Windows.Documents.TableRow();
                    foreach (var cellObj in mdRow)
                    {
                        if (cellObj is not Markdig.Extensions.Tables.TableCell mdCell) continue;
                        var cell = new System.Windows.Documents.TableCell
                        {
                            Padding = new Thickness(8, 6, 8, 6),
                            BorderBrush = TryFindBrush("BorderSubtleBrush") ?? Brushes.LightGray,
                            BorderThickness = new Thickness(0.5),
                            FontWeight = mdRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal
                        };
                        foreach (var child in mdCell)
                        {
                            var converted = await ConvertBlockAsync(child, projectId, repositoryId, readmeService, outline, nextHeadingId, cancellationToken);
                            if (converted is not null)
                            {
                                cell.Blocks.Add(converted);
                            }
                        }
                        wpfRow.Cells.Add(cell);
                    }
                    rowGroup.Rows.Add(wpfRow);
                }
                table.RowGroups.Add(rowGroup);
                return table;
            }

            case ThematicBreakBlock:
                return new BlockUIContainer(new Separator { Margin = new Thickness(0, 8, 0, 8) });

            default:
                return null;
        }
    }

    private static async Task AppendInlinesAsync(
        InlineCollection target,
        ContainerInline? container,
        string? projectId,
        string? repositoryId,
        IRepositoryReadmeService? readmeService,
        CancellationToken cancellationToken)
    {
        if (container is null) return;

        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;

                case LineBreakInline lb:
                    target.Add(lb.IsHard ? new LineBreak() : new Run(" "));
                    break;

                case CodeInline code:
                    target.Add(new Run(code.Content)
                    {
                        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                        FontSize = 12.5,
                        Background = TryFindBrush("SurfaceSecondaryBrush") ?? Brushes.LightGray
                    });
                    break;

                case EmphasisInline emphasis:
                {
                    Span span = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    await AppendInlinesAsync(span.Inlines, emphasis, projectId, repositoryId, readmeService, cancellationToken);
                    target.Add(span);
                    break;
                }

                case LinkInline link:
                {
                    if (link.IsImage)
                    {
                        var imgControl = await TryLoadSafeImageAsync(link.Url, link.Title, projectId, repositoryId, readmeService, cancellationToken);
                        if (imgControl is not null)
                        {
                            target.Add(new InlineUIContainer(imgControl));
                        }
                        else
                        {
                            target.Add(new Run($"[Image: {ExtractPlainText(link)}]"));
                        }
                        break;
                    }

                    if (!string.IsNullOrWhiteSpace(link.Url) && CommandSecurity.IsSafeHttpUrl(link.Url))
                    {
                        var hyperlink = new Hyperlink
                        {
                            NavigateUri = new Uri(link.Url, UriKind.Absolute),
                            ToolTip = link.Url
                        };
                        hyperlink.Click += (_, _) =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = link.Url,
                                    UseShellExecute = true
                                });
                            }
                            catch
                            {
                                // Best effort
                            }
                        };
                        await AppendInlinesAsync(hyperlink.Inlines, link, projectId, repositoryId, readmeService, cancellationToken);
                        target.Add(hyperlink);
                    }
                    else
                    {
                        await AppendInlinesAsync(target, link, projectId, repositoryId, readmeService, cancellationToken);
                    }
                    break;
                }

                case AutolinkInline autoLink:
                    if (CommandSecurity.IsSafeHttpUrl(autoLink.Url))
                    {
                        var hl = new Hyperlink(new Run(autoLink.Url))
                        {
                            NavigateUri = new Uri(autoLink.Url, UriKind.Absolute)
                        };
                        hl.Click += (_, _) =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo { FileName = autoLink.Url, UseShellExecute = true });
                            }
                            catch
                            {
                            }
                        };
                        target.Add(hl);
                    }
                    else
                    {
                        target.Add(new Run(autoLink.Url));
                    }
                    break;

                case ContainerInline nested:
                    await AppendInlinesAsync(target, nested, projectId, repositoryId, readmeService, cancellationToken);
                    break;
            }
        }
    }

    private static async Task<Image?> TryLoadSafeImageAsync(
        string? url,
        string? title,
        string? projectId,
        string? repositoryId,
        IRepositoryReadmeService? readmeService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            string.IsNullOrWhiteSpace(projectId) ||
            string.IsNullOrWhiteSpace(repositoryId) ||
            readmeService is null)
        {
            return null;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            return null; // Only load local repo-relative images offline/safely
        }

        var asset = await readmeService.GetReadmeAssetAsync(projectId, repositoryId, url, cancellationToken)
            .ConfigureAwait(true);
        if (!asset.Found || asset.Bytes is null || asset.Bytes.Length == 0)
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(asset.Bytes);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 640;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            var image = new Image
            {
                Source = bmp,
                MaxWidth = 640,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 6, 0, 6),
                ToolTip = string.IsNullOrWhiteSpace(title) ? url : title,
                CacheMode = new BitmapCache()
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractPlainText(ContainerInline? inline)
    {
        if (inline is null) return string.Empty;
        var parts = new List<string>();
        foreach (var item in inline)
        {
            if (item is LiteralInline lit) parts.Add(lit.Content.ToString());
            else if (item is CodeInline code) parts.Add(code.Content);
            else if (item is ContainerInline nested) parts.Add(ExtractPlainText(nested));
        }
        return string.Concat(parts).Trim();
    }

    private static string NormalizeSafeHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var protectedCode = new List<string>();
        var marker = $"DEVMASTER_CODE_{Guid.NewGuid():N}_";
        string ProtectCode(Match match)
        {
            var token = $"{marker}{protectedCode.Count}_END";
            protectedCode.Add(match.Value);
            return token;
        }

        // HTML-like examples and entities inside Markdown code must remain literal.
        var normalized = Regex.Replace(
            markdown,
            @"(?ms)^[ \t]{0,3}(`{3,}|~{3,})[^\r\n]*\r?\n.*?^[ \t]{0,3}\1[ \t]*$",
            ProtectCode);
        normalized = Regex.Replace(
            normalized,
            @"(?<!`)(`+)(?!`)(?:(?!\1).)*?(?<!`)\1(?!`)",
            ProtectCode,
            RegexOptions.Singleline);

        normalized = Regex.Replace(normalized, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);
        normalized = Regex.Replace(
            normalized,
            @"(?is)<(script|style|iframe|object|embed)\b[^>]*>.*?</\1\s*>",
            string.Empty);
        normalized = Regex.Replace(normalized, @"(?i)</?(form|button)\b[^>]*>", string.Empty);

        normalized = Regex.Replace(
            normalized,
            @"(?i)<h([1-6])\b[^>]*>(.*?)</h\1\s*>",
            match => $"{new string('#', int.Parse(match.Groups[1].Value))} {match.Groups[2].Value}",
            RegexOptions.Singleline);

        normalized = Regex.Replace(
            normalized,
            @"(?i)<img\b([^>]*)>",
            match =>
            {
                var attributes = match.Groups[1].Value;
                var src = GetHtmlAttribute(attributes, "src");
                if (string.IsNullOrWhiteSpace(src))
                {
                    return string.Empty;
                }

                var alt = GetHtmlAttribute(attributes, "alt");
                return $"![{alt}]({src})";
            },
            RegexOptions.IgnoreCase);

        normalized = Regex.Replace(
            normalized,
            @"(?is)<a\b[^>]*href\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))[^>]*>(.*?)</a\s*>",
            match =>
            {
                var href = match.Groups[1].Success
                    ? match.Groups[1].Value
                    : match.Groups[2].Success
                        ? match.Groups[2].Value
                        : match.Groups[3].Value;
                var text = Regex.Replace(match.Groups[4].Value, @"<[^>]+>", string.Empty);
                text = WebUtility.HtmlDecode(text).Trim();
                return string.IsNullOrWhiteSpace(text) ? string.Empty : $"[{text}]({href})";
            });

        normalized = Regex.Replace(
            normalized,
            @"(?i)<br\s*/?>|<hr\s*/?>",
            Environment.NewLine);
        normalized = Regex.Replace(
            normalized,
            @"(?i)</?\s*(?:div|p|section|article|header|footer|aside|main)\b[^>]*>",
            Environment.NewLine + Environment.NewLine);
        normalized = Regex.Replace(normalized, @"(?i)</?\s*(?:b|strong|i|em|u|span|sub|sup|code)\b[^>]*>", string.Empty);
        normalized = Regex.Replace(normalized, @"<[^>]+>", string.Empty);
        normalized = WebUtility.HtmlDecode(normalized);

        normalized = Regex.Replace(normalized, @"\r\n|\r|\n", Environment.NewLine);
        for (var i = 0; i < protectedCode.Count; i++)
        {
            normalized = normalized.Replace($"{marker}{i}_END", protectedCode[i], StringComparison.Ordinal);
        }

        return normalized;
    }

    private static string GetHtmlAttribute(string attributes, string name)
    {
        var match = Regex.Match(
            attributes,
            $@"(?i)\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))");

        if (!match.Success)
        {
            return string.Empty;
        }

        return match.Groups[1].Success
            ? match.Groups[1].Value
            : match.Groups[2].Success
                ? match.Groups[2].Value
                : match.Groups[3].Value;
    }

    private static Brush? TryFindBrush(string resourceKey) =>
        System.Windows.Application.Current?.TryFindResource(resourceKey) as Brush;
}
