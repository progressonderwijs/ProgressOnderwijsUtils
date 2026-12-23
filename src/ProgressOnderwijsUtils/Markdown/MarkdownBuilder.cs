namespace ProgressOnderwijsUtils.Markdown;

/// <summary>
/// Builds CommonMark text (https://spec.commonmark.org/) out of blocks such as paragraphs and lists. Nesting that CommonMark does not support does not compile.
/// Builders are immutable: every method returns a new builder. Blocks without content are not rendered.
/// </summary>
[DebuggerDisplay("{ToCommonMark(),nq}")]
public sealed partial class MarkdownBuilder
{
    readonly MarkdownBlock[] blocks;

    public MarkdownBuilder()
        : this([]) { }

    MarkdownBuilder(MarkdownBlock[] blocks)
        => this.blocks = blocks;

    MarkdownBuilder With(MarkdownBlock block)
        => new([.. blocks, block,]);

    [Pure]
    public MarkdownBuilder Heading1(MarkdownInline content)
        => Heading(1, content);

    [Pure]
    public MarkdownBuilder Heading2(MarkdownInline content)
        => Heading(2, content);

    [Pure]
    public MarkdownBuilder Heading3(MarkdownInline content)
        => Heading(3, content);

    [Pure]
    public MarkdownBuilder Heading4(MarkdownInline content)
        => Heading(4, content);

    [Pure]
    public MarkdownBuilder Heading5(MarkdownInline content)
        => Heading(5, content);

    [Pure]
    public MarkdownBuilder Heading6(MarkdownInline content)
        => Heading(6, content);

    MarkdownBuilder Heading(int level, MarkdownInline content)
        => MarkdownInlineRenderer.Render(content.Nodes) is not "" and var line
            ? With(new LeafBlock($"{new string('#', level)} {line}"))
            : this;

    /// <summary>
    /// A paragraph; line breaks within the content are rendered as spaces.
    /// </summary>
    [Pure]
    public MarkdownBuilder Paragraph(MarkdownInline content)
        => MarkdownInlineRenderer.Render(content.Nodes) is not "" and var line
            ? With(new ParagraphBlock(line))
            : this;

    [Pure]
    public MarkdownBuilder BulletList(MarkdownListItem first, params MarkdownListItem[] rest)
        => List(false, first, rest);

    [Pure]
    public MarkdownBuilder NumberedList(MarkdownListItem first, params MarkdownListItem[] rest)
        => List(true, first, rest);

    MarkdownBuilder List(bool isNumbered, MarkdownListItem first, MarkdownListItem[] rest)
    {
        MarkdownBlock[][] items = [.. rest.Prepend(first).Select(item => item.Blocks.blocks).Where(itemBlocks => itemBlocks.Length > 0),];
        return items.Length > 0 ? With(new ListBlock(isNumbered, items)) : this;
    }

    [Pure]
    public MarkdownBuilder Quote(MarkdownInline content)
        => Quote(new MarkdownBuilder().Paragraph(content));

    [Pure]
    public MarkdownBuilder Quote(MarkdownBuilder content)
        => content.blocks.Length > 0 ? With(new QuoteBlock(content.blocks)) : this;

    [Pure]
    public MarkdownBuilder CodeBlock(string code)
        => CodeBlock("", code);

    /// <param name="language">The language for syntax highlighting, e.g. "json". Characters that cannot occur in a language name are ignored.</param>
    /// <param name="code">The code, which is rendered literally, except that lines with only spaces or tabs become empty: CommonMark ignores that whitespace within lists.</param>
    [Pure]
    public MarkdownBuilder CodeBlock(string language, string code)
    {
        if (code == "") {
            return this;
        }
        var info = string.Concat(language.Where(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '#' or '.' or '_'));
        var fence = new string('`', Math.Max(3, MarkdownInlineRenderer.LongestBacktickRun(code) + 1));
        var normalizedCode = WhitespaceOnlyLines().Replace(code.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '\uFFFD'), "");
        var lineEnd = normalizedCode.EndsWith('\n') ? "" : "\n";
        return With(new LeafBlock($"{fence}{info}\n{normalizedCode}{lineEnd}{fence}"));
    }

    /// <summary>
    /// A horizontal line.
    /// </summary>
    [Pure]
    public MarkdownBuilder Rule()
        => With(new LeafBlock("___")); // Not --- or ***, because those merge with a preceding list marker.

    /// <summary>
    /// Adds all blocks of another builder.
    /// </summary>
    [Pure]
    public MarkdownBuilder Append(MarkdownBuilder other)
        => new([.. blocks, .. other.blocks,]);

    [Pure]
    public string ToCommonMark()
        => MarkdownBlock.RenderAll(blocks, "\n\n");

    [GeneratedRegex("^[ \t]+$", RegexOptions.Multiline)]
    private static partial Regex WhitespaceOnlyLines();
}
