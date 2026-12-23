namespace ProgressOnderwijsUtils.Markdown;

closed record MarkdownBlock
{
    /// <param name="alternateMarker">Whether to use the other kind of list marker, to separate a list from the one directly before it.</param>
    protected abstract string Render(bool alternateMarker);

    public static string RenderAll(MarkdownBlock[] blocks, string separator)
    {
        var sb = new StringBuilder();
        ListBlock? previousList = null;
        var alternateMarker = false;
        foreach (var block in blocks) {
            var list = block as ListBlock;
            alternateMarker = list != null && previousList?.IsNumbered == list.IsNumbered && !alternateMarker;
            if (sb.Length > 0) {
                _ = sb.Append(separator);
            }
            _ = sb.Append(block.Render(alternateMarker));
            previousList = list;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Prefixes all lines; does not add trailing spaces to empty lines.
    /// </summary>
    protected static string PrefixLines(string text, string firstPrefix, string otherPrefix)
        => text.Split('\n')
            .Select((line, index) => index == 0
                ? firstPrefix + line
                : line == ""
                    ? otherPrefix.TrimEnd()
                    : otherPrefix + line
            )
            .JoinStrings("\n");
}

sealed record LeafBlock(string Text) : MarkdownBlock
{
    protected override string Render(bool alternateMarker)
        => Text;
}

sealed record ParagraphBlock(string Text) : MarkdownBlock
{
    protected override string Render(bool alternateMarker)
        => Text;
}

sealed record QuoteBlock(MarkdownBlock[] Content) : MarkdownBlock
{
    protected override string Render(bool alternateMarker)
        => PrefixLines(RenderAll(Content, "\n\n"), "> ", "> ");
}

sealed record ListBlock(bool IsNumbered, MarkdownBlock[][] Items) : MarkdownBlock
{
    protected override string Render(bool alternateMarker)
    {
        // Without blank lines the list is "tight": viewers then show it compactly. That is only possible for simple items.
        var isTight = Items.All(item => item is [ParagraphBlock,] or [ParagraphBlock, ListBlock,]);
        var renderedItems = Items.Select((item, index) => {
                var marker = IsNumbered
                    ? $"{(index + 1).ToStringInvariant()}{(alternateMarker ? ')' : '.')} "
                    : alternateMarker
                        ? "* "
                        : "- ";
                return PrefixLines(RenderAll(item, isTight ? "\n" : "\n\n"), marker, new(' ', marker.Length));
            }
        );
        return renderedItems.JoinStrings(isTight ? "\n" : "\n\n");
    }
}
