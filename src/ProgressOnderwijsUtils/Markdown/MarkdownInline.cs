using System.ComponentModel;
using System.Numerics;

namespace ProgressOnderwijsUtils.Markdown;

/// <summary>
/// Inline markdown without links. Strings and interpolated strings convert to this; their text is escaped.
/// </summary>
[InterpolatedStringHandler]
public struct MarkdownText
{
    InlineNode[]? nodes;

    internal readonly InlineNode[] Nodes
        => nodes ?? [];

    internal MarkdownText(InlineNode node)
        => nodes = [node,];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public MarkdownText(int literalLength, int formattedCount) { }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string text)
        => nodes = [.. Nodes, new TextInline(text),];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? text)
        => AppendLiteral(text ?? "");

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted<T>(T number, string? format = null)
        where T : struct, INumber<T>
        => AppendLiteral(number.ToString(format, CultureInfo.InvariantCulture));

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(MarkdownText content)
        => nodes = [.. Nodes, .. content.Nodes,];

    public static implicit operator MarkdownText(string? text)
        => new(new TextInline(text ?? ""));

    /// <summary>
    /// The CommonMark for this content, for debugging: use a <see cref="MarkdownBuilder"/> to create a complete text.
    /// </summary>
    public readonly override string ToString()
        => MarkdownInlineRenderer.Render(Nodes);
}

/// <summary>
/// Inline markdown, possibly with links. Strings and interpolated strings convert to this; their text is escaped.
/// </summary>
[InterpolatedStringHandler]
public struct MarkdownInline
{
    InlineNode[]? nodes;

    internal readonly InlineNode[] Nodes
        => nodes ?? [];

    internal MarkdownInline(params InlineNode[] nodes)
        => this.nodes = nodes;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public MarkdownInline(int literalLength, int formattedCount) { }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string text)
        => nodes = [.. Nodes, new TextInline(text),];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? text)
        => AppendLiteral(text ?? "");

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted<T>(T number, string? format = null)
        where T : struct, INumber<T>
        => AppendLiteral(number.ToString(format, CultureInfo.InvariantCulture));

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(MarkdownText content)
        => nodes = [.. Nodes, .. content.Nodes,];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(MarkdownInline content)
        => nodes = [.. Nodes, .. content.Nodes,];

    public static implicit operator MarkdownInline(string? text)
        => new(new TextInline(text ?? ""));

    public static implicit operator MarkdownInline(MarkdownText content)
        => new(content.Nodes);

    /// <summary>
    /// The CommonMark for this content, for debugging: use a <see cref="MarkdownBuilder"/> to create a complete text.
    /// </summary>
    public readonly override string ToString()
        => MarkdownInlineRenderer.Render(Nodes);
}

/// <summary>
/// The content of a list item: either inline content, or the blocks of a <see cref="MarkdownBuilder"/>.
/// </summary>
[InterpolatedStringHandler]
public struct MarkdownListItem
{
    MarkdownInline inline;
    readonly MarkdownBuilder? blocks;

    internal readonly MarkdownBuilder Blocks
        => blocks ?? new MarkdownBuilder().Paragraph(inline);

    MarkdownListItem(MarkdownInline inline)
        => this.inline = inline;

    MarkdownListItem(MarkdownBuilder blocks)
        => this.blocks = blocks;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public MarkdownListItem(int literalLength, int formattedCount)
        => inline = new(literalLength, formattedCount);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string text)
        => inline.AppendLiteral(text);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? text)
        => inline.AppendFormatted(text);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted<T>(T number, string? format = null)
        where T : struct, INumber<T>
        => inline.AppendFormatted(number, format);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(MarkdownText content)
        => inline.AppendFormatted(content);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(MarkdownInline content)
        => inline.AppendFormatted(content);

    public static implicit operator MarkdownListItem(string? text)
        => new((MarkdownInline)text);

    public static implicit operator MarkdownListItem(MarkdownText content)
        => new(content);

    public static implicit operator MarkdownListItem(MarkdownInline content)
        => new(content);

    public static implicit operator MarkdownListItem(MarkdownBuilder blocks)
        => new(blocks);

    public readonly override string ToString()
        => Blocks.ToCommonMark();
}
