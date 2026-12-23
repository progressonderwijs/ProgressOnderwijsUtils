namespace ProgressOnderwijsUtils.Markdown;

[Flags]
enum InlineStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
}

closed record InlineNode;

sealed record StyledInline(InlineStyle Style, InlineNode[] Content) : InlineNode;

/// <summary>
/// The nodes that remain after the styles have been flattened into runs.
/// </summary>
closed record UnstyledInline : InlineNode;

sealed record TextInline(string Text) : UnstyledInline;

sealed record CodeInline(string Code) : UnstyledInline;

sealed record LinkInline(InlineNode[] Content, Uri Destination) : UnstyledInline;

sealed record ImageInline(string AlternativeText, Uri Source) : UnstyledInline;
