namespace ProgressOnderwijsUtils.Markdown;

/// <summary>
/// The inline elements of markdown, for use within the text passed to a <see cref="MarkdownBuilder"/>.
/// </summary>
/// <remarks>
/// An interpolated string passed directly to Bold or Italic may not contain links, because the compiler then picks the overload without links.
/// If you need that, use a cast: <c>Md.Bold((MarkdownInline)$"see {Md.Link("the docs", uri)}")</c>.
/// Pass interpolated strings containing markdown elements directly, or assign them to <see cref="MarkdownInline"/> or <see cref="MarkdownText"/> variables.
/// If such an interpolation becomes a <see cref="string"/> first (for example via <c>var text = $"..."</c> or string concatenation), its markdown elements become type names instead of rendered markdown.
/// </remarks>
public static class Md
{
    [Pure]
    [OverloadResolutionPriority(1)] // for interpolated strings, which convert to both types
    public static MarkdownText Bold(MarkdownText content)
        => new(new StyledInline(InlineStyle.Bold, content.Nodes));

    [Pure]
    public static MarkdownInline Bold(MarkdownInline content)
        => new(new StyledInline(InlineStyle.Bold, content.Nodes));

    [Pure]
    [OverloadResolutionPriority(1)] // for interpolated strings, which convert to both types
    public static MarkdownText Italic(MarkdownText content)
        => new(new StyledInline(InlineStyle.Italic, content.Nodes));

    [Pure]
    public static MarkdownInline Italic(MarkdownInline content)
        => new(new StyledInline(InlineStyle.Italic, content.Nodes));

    [Pure]
    public static MarkdownText Code(string code)
        => new(new CodeInline(code));

    /// <summary>
    /// A link; its content cannot contain another link. A link without content is not rendered.
    /// </summary>
    [Pure]
    public static MarkdownInline Link(MarkdownText content, Uri destination)
        => new(new LinkInline(content.Nodes, destination));

    [Pure]
    public static MarkdownText Image(string alternativeText, Uri source)
        => new(new ImageInline(alternativeText, source));
}
