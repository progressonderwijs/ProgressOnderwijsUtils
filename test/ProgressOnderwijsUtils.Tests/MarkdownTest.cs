using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using ProgressOnderwijsUtils.Markdown;

namespace ProgressOnderwijsUtils.Tests;

// Within the namespace, so that these take precedence over the internal types of our own renderer.
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

public sealed class MarkdownTest
{
    static readonly Uri docs = new("https://example.com/docs?a=1&b=2");

    static MarkdownBuilder CompleteDocument()
        => new MarkdownBuilder()
            .Heading1("Students")
            .Heading2($"Get {Md.Code("student")}")
            .Paragraph(
                $"""
                Pass {Md.Code("id")}, see {Md.Link("the docs", docs)}.
                This is {Md.Bold("required")}, {Md.Italic($"at most {10} {Md.Bold("digits")}")} & <not> *optional*.
                """
            )
            .BulletList("first", $"second {Md.Italic("item")}", new MarkdownBuilder().Paragraph("third").NumberedList("one", "two"))
            .BulletList("another list", new MarkdownBuilder().Paragraph("with code").CodeBlock("json", "{\n\n  \"id\": 1\n}"))
            .Quote("Quoted")
            .Quote(new MarkdownBuilder().Heading3("Title").Paragraph("Text"))
            .Rule()
            .Paragraph(Md.Link(Md.Image("logo", new("img/logo (1).png", UriKind.Relative)), new("#anchor", UriKind.Relative)))
            .CodeBlock("```\nfenced\n```");

    [Fact]
    public void CompleteDocumentIsUnchanged()
        => ApprovalTest.CreateHere().AssertUnchangedAndSave(CompleteDocument().ToCommonMark());

    static string Inline(MarkdownInline content)
        => new MarkdownBuilder().Paragraph(content).ToCommonMark();

    // The content is a parameter, because expression trees do not support interpolated string handlers.
    static void AssertInline(MarkdownInline content, string expected)
    {
        var actual = Inline(content);
        PAssert.That(() => actual == expected);
    }

    [Fact]
    public void TextIsEscapedOnlyWhereNeeded()
    {
        AssertInline("Hello, world! (a-b) C# 1.5 R&D", "Hello, world! (a-b) C# 1.5 R&D");
        AssertInline("*a* _b_ `c` [d](e) <f> \\ ~g~ |", @"\*a\* \_b\_ \`c\` \[d\](e) \<f> \\ \~g\~ \|");
        AssertInline("&amp; &#65;", @"\&amp; \&#65;".Replace("&#", @"&\#"));
        AssertInline("# a", @"\# a");
        AssertInline("- a", @"\- a");
        AssertInline("+ a", @"\+ a");
        AssertInline("> a", @"\> a");
        AssertInline("12. a", @"12\. a");
        AssertInline("1) a", @"1\) a");
        PAssert.That(() => new MarkdownBuilder().Heading1("a #").ToCommonMark() == @"# a \#");
    }

    [Fact]
    public void LineBreaksInTextBecomeSpaces()
        => AssertInline(" a  \r\n\n   b\rc\n", "a b c");

    [Fact]
    public void InterpolatedNumbersAreCultureInvariant()
        => AssertInline($"{1.5} {1234.5m:N2} {null}", "1.5 1,234.50");

    [Fact]
    public void EmptyContentRendersNothing()
    {
        var empty = new MarkdownBuilder()
            .Heading1("")
            .Paragraph(" \n ")
            .Paragraph($"{Md.Bold("")}{Md.Italic(" ")}{Md.Code("")}{Md.Link("", docs)}")
            .Paragraph(default)
            .BulletList("", default(MarkdownListItem))
            .NumberedList(new MarkdownBuilder())
            .Quote("")
            .CodeBlock("json", "");
        PAssert.That(() => empty.ToCommonMark() == "");
    }

    [Fact]
    public void EmphasisIsRecognizedRegardlessOfItsSurroundings()
    {
        AssertInline($"{Md.Bold("a")}b", "**a**b");
        AssertInline($"{Md.Bold("a.")}b", "**a.**&#98;");
        AssertInline($"a{Md.Italic("b")}c", "&#97;_b_&#99;");
        AssertInline($"a{Md.Bold(" b ")}c", "a **b** c");
        AssertInline($"{Md.Italic("a")}b{Md.Bold(Md.Code("c"))}", "_a_&#98;**`c`**");
        AssertInline($"{Md.Italic($"a{Md.Bold("b.")}")}{Md.Bold(" c")}", "_a**b.**_ **c**");
        AssertInline(Md.Bold($"a {Md.Bold("b")} c"), "**a b c**");
        AssertInline($"{Md.Bold("a")}{Md.Bold("b")}", "**ab**");
        AssertInline($"{Md.Bold("a")} {Md.Bold("b")}", "**a** **b**");
        AssertInline(Md.Bold((MarkdownInline)$"see {Md.Link("x", docs)}"), "**see [x](https://example.com/docs?a=1&b=2)**");
    }

    [Fact]
    public void CodeDelimitersFitTheContent()
    {
        AssertInline(Md.Code("a`b"), "``a`b``");
        AssertInline(Md.Code("`"), "`` ` ``");
        AssertInline(Md.Code(" a "), "`  a  `");
        AssertInline($"{Md.Code("a")}{Md.Code("b")}", "`ab`");
        PAssert.That(() => new MarkdownBuilder().CodeBlock("a b\n`c#", "x").ToCommonMark() == "```abc#\nx\n```");
    }

    [Theory]
    [InlineData("x", "```\nx\n```")]
    [InlineData("x\n", "```\nx\n```")]
    [InlineData("x\r\n", "```\nx\n```")]
    [InlineData("x\n\n", "```\nx\n\n```")]
    public void CodeBlockDoesNotAddABlankLineAfterAFinalLineBreak(string code, string expected)
        => PAssert.That(() => new MarkdownBuilder().CodeBlock(code).ToCommonMark() == expected);

    [Fact]
    public void ManyAmpersandsAreEscapedCorrectly()
    {
        // This takes about half a minute if every ampersand searches the rest of the text.
        var ampersands = new string('&', 40_000);
        AssertInline($"{ampersands}amp;", $@"{ampersands[1..]}\&amp;");
    }

    [Fact]
    public void ExclamationMarkBeforeLinkDoesNotMakeAnImage()
        => AssertInline($"Look!{Md.Link("x", docs)}", @"Look\![x](https://example.com/docs?a=1&b=2)");

    [Theory]
    [InlineData("https://example.com/a b?c=(d)&copy;=1")]
    [InlineData("../relative/a_b*c.html")]
    [InlineData("a (b)<c>`d`\\e\n&amp;")]
    [InlineData("#anchor")]
    [InlineData("")]
    [InlineData("mailto:someone@example.com")]
    public void DestinationsAreParsedBack(string address)
    {
        var uri = new Uri(address, UriKind.RelativeOrAbsolute);
        var link = Markdown.Parse(Inline(Md.Link("x", uri))).Descendants<LinkInline>().Single();
        var expected = uri.IsAbsoluteUri ? uri.AbsoluteUri : address.Replace(" ", "%20").Replace("<", "%3C").Replace(">", "%3E").Replace("`", "%60").Replace("\\", "%5C").Replace("\n", "%0A");
        PAssert.That(() => (link.Url ?? "") == expected);
    }

    [Fact]
    public void BuildersAreImmutable()
    {
        var start = new MarkdownBuilder().Paragraph("a");
        _ = start.Paragraph("b");
        var withC = start.Paragraph("c");
        PAssert.That(() => start.ToCommonMark() == "a");
        PAssert.That(() => start.Append(withC).ToCommonMark() == "a\n\na\n\nc");
    }

    [Fact]
    public async Task OpenApiKeepsTheText()
    {
        var markdown = CompleteDocument().ToCommonMark();
        var document = new OpenApiDocument { Info = new() { Title = "Test", Version = "1", Description = markdown, }, Paths = [], };
        var json = await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_2, TestContext.Current.CancellationToken);
        var parsed = JsonNode.Parse(json).AssertNotNull();
        PAssert.That(() => parsed["openapi"].AssertNotNull().GetValue<string>().StartsWith("3.2", StringComparison.Ordinal));
        PAssert.That(() => parsed["info"].AssertNotNull()["description"].AssertNotNull().GetValue<string>() == markdown);
    }

    /// <summary>
    /// Compares random documents with what an independent parser makes of them, with and without the GitHub extensions that a viewer may use.
    /// Whitespace in text is ignored, since the renderer may move it out of emphasis.
    /// </summary>
    [Fact]
    public void RandomDocumentsAreParsedBackToTheSameStructure()
    {
        var pipelines = new[] {
            new MarkdownPipelineBuilder().Build(),
            new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseTaskLists().Build(),
        };
        var checkedCount = 0;
        for (var seed = 0; seed < 20_000; seed++) {
            var (builder, expected) = new RandomMarkdown(seed).Blocks(seed % 4);
            var markdown = builder.ToCommonMark();
            if (Regex.IsMatch(markdown, @"&#\d+;")) {
                // Markdig looks at the decoded character next to a delimiter where CommonMark prescribes the literal one, so it does not recognize this emphasis.
                continue;
            }
            checkedCount++;
            foreach (var pipeline in pipelines) {
                var actual = Describe(Markdown.Parse(markdown, pipeline));
                if (actual != expected) {
                    Assert.Fail($"Seed {seed}\nExpected: {expected}\nActual:   {actual}\nMarkdown:\n{markdown}");
                }
            }
        }
        PAssert.That(() => checkedCount > 5_000);
    }

    static string Describe(ContainerBlock blocks)
        => string.Concat(
            blocks.Select(block => block switch {
                    HeadingBlock heading => $"h{heading.Level}({Describe(heading.Inline, "")})",
                    ParagraphBlock paragraph => $"p({Describe(paragraph.Inline, "")})",
                    FencedCodeBlock code => $"code({code.Info}|{code.Lines.ToString()})",
                    ThematicBreakBlock => "hr()",
                    QuoteBlock quote => $"quote({Describe(quote)})",
                    ListBlock list => $"{(list.IsOrdered ? "ol" : "ul")}({Describe(list)})",
                    ListItemBlock item => $"li({Describe(item)})",
                    _ => $"UNEXPECTED {block.GetType().Name}",
                }
            )
        );

    static string Describe(ContainerInline? inlines, string styles)
        => string.Concat(
            inlines.AssertNotNull().Select(inline => inline switch {
                    LiteralInline literal => DescribeText(literal.Content.ToString(), styles),
                    HtmlEntityInline entity => DescribeText(entity.Transcoded.ToString(), styles),
                    CodeInline code => DescribeText(code.Content, $"{styles}c"),
                    EmphasisInline { DelimiterChar: '*', DelimiterCount: 2, } bold => Describe(bold, AddStyle(styles, 'b')),
                    EmphasisInline { DelimiterChar: '_', DelimiterCount: 1, } italic => Describe(italic, AddStyle(styles, 'i')),
                    LinkInline { IsImage: true, } image => $"img[{image.Url}|{Describe(image, "")}]{styles} ",
                    LinkInline link => $"a[{link.Url}|{Describe(link, styles)}]",
                    _ => $"UNEXPECTED {inline.GetType().Name}",
                }
            )
        );

    static string AddStyle(string styles, char style)
        => styles.Contains(style) ? styles : string.Concat((styles + style).Order());

    static string DescribeText(string text, string styles)
        => string.Concat(text.Where(c => !char.IsWhiteSpace(c)).Select(c => $"{c}{styles} "));

    sealed class RandomMarkdown(int seed)
    {
        readonly Random random = new(seed);

        static readonly string[] fragments = [
            "a", "b", "1", " ", " ", "\n", ".", ")", "(", "!", "#", "-", "+", "=", ">", "<", "*", "_", "`", "``", "~", "|", "[", "]", ":", "\\", "&", "&amp;", "\"", "é", "€", "“", "😀", "\u00A0", "\t",
            "1.", "- ", "<b>", "[x] ", "---", "word",
        ];

        string Text()
            => string.Concat(Enumerable.Range(0, random.Next(4)).Select(_ => fragments[random.Next(fragments.Length)]));

        (MarkdownText markdown, string expected) TextPart(int depth, string styles)
        {
            switch (random.Next(depth > 0 ? 6 : 3)) {
                case 0:
                    var code = Text();
                    return (Md.Code(code), DescribeText(code, $"{styles}c"));
                case 1 when random.Next(3) == 0:
                    var alternativeText = Text();
                    return (Md.Image(alternativeText, new("i", UriKind.Relative)), $"img[i|{DescribeText(alternativeText, "")}]{styles} ");
                case 3:
                    var (bold, expectedBold) = TextParts(depth - 1, AddStyle(styles, 'b'));
                    return (Md.Bold(bold), expectedBold);
                case 4:
                    var (italic, expectedItalic) = TextParts(depth - 1, AddStyle(styles, 'i'));
                    return (Md.Italic(italic), expectedItalic);
                default:
                    var text = Text();
                    return (text, DescribeText(text, styles));
            }
        }

        (MarkdownText markdown, string expected) TextParts(int depth, string styles)
        {
            var (a, expectedA) = TextPart(depth, styles);
            var (b, expectedB) = TextPart(depth, styles);
            var (c, expectedC) = TextPart(depth, styles);
            return ($"{a}{b}{c}", expectedA + expectedB + expectedC);
        }

        (MarkdownInline markdown, string expected) InlinePart(int depth, string styles)
        {
            switch (random.Next(depth > 0 ? 5 : 2)) {
                case 0:
                    var (content, expectedContent) = TextParts(depth, styles);
                    return expectedContent == "" ? ("", "") : (Md.Link(content, new("l", UriKind.Relative)), $"a[l|{expectedContent}]");
                case 2:
                    var (bold, expectedBold) = InlineParts(depth - 1, AddStyle(styles, 'b'));
                    return (Md.Bold(bold), expectedBold);
                case 3:
                    var (italic, expectedItalic) = InlineParts(depth - 1, AddStyle(styles, 'i'));
                    return (Md.Italic(italic), expectedItalic);
                default:
                    return TextPart(depth, styles);
            }
        }

        (MarkdownInline markdown, string expected) InlineParts(int depth, string styles)
        {
            var (a, expectedA) = InlinePart(depth, styles);
            var (b, expectedB) = InlinePart(depth, styles);
            var (c, expectedC) = InlinePart(depth, styles);
            return ($"{a}{b}{c}", expectedA + expectedB + expectedC);
        }

        /// <summary>
        /// Always contains a visible character, so that the block is never empty.
        /// </summary>
        (MarkdownInline markdown, string expected) NonEmptyInline()
        {
            var (content, expected) = InlineParts(2, "");
            return expected != "" ? (content, expected) : ("x", "x ");
        }

        public (MarkdownBuilder markdown, string expected) Blocks(int depth)
        {
            var builder = new MarkdownBuilder();
            var expected = "";
            for (var count = random.Next(1, 4); count > 0; count--) {
                var (content, expectedContent) = NonEmptyInline();
                switch (random.Next(depth > 0 ? 8 : 4)) {
                    case 0:
                        builder = builder.Heading2(content);
                        expected += $"h2({expectedContent})";
                        break;
                    case 1:
                        var code = Text().Replace("\t", "") + "x\n\n  y";
                        builder = builder.CodeBlock("json", code);
                        expected += $"code(json|{Regex.Replace(code, "^ +$", "", RegexOptions.Multiline)})";
                        break;
                    case 2 when random.Next(2) == 0:
                        builder = builder.Rule();
                        expected += "hr()";
                        break;
                    case 4:
                        var (quote, expectedQuote) = Blocks(depth - 1);
                        builder = builder.Quote(quote);
                        expected += $"quote({expectedQuote})";
                        break;
                    case 5 or 6:
                        var (nested, expectedNested) = Blocks(depth - 1);
                        var isNumbered = random.Next(2) == 0;
                        builder = isNumbered ? builder.NumberedList(content, nested, content) : builder.BulletList(content, nested, content);
                        expected += $"{(isNumbered ? "ol" : "ul")}(li(p({expectedContent}))li({expectedNested})li(p({expectedContent})))";
                        break;
                    default:
                        builder = builder.Paragraph(content);
                        expected += $"p({expectedContent})";
                        break;
                }
            }
            return (builder, expected);
        }
    }
}
