namespace ProgressOnderwijsUtils.Markdown;

/// <summary>
/// Renders inline content to a single line of CommonMark.
/// 
/// CommonMark only recognizes ** and _ as emphasis depending on the characters around them, so nested styles cannot simply be concatenated.
/// Therefore the content is first flattened into runs that each have a set of styles; the delimiters are then written where the styles change.
/// </summary>
sealed partial class MarkdownInlineRenderer
{
    readonly record struct Run(UnstyledInline Node, InlineStyle Styles);

    readonly StringBuilder output = new();

    /// <summary>
    /// The position and value of the last character of the output, if that is an unencoded character of text; null otherwise.
    /// </summary>
    (int Position, Rune Rune)? lastTextRune;

    /// <summary>
    /// Whether a letter that directly follows would prevent the last closing delimiter from being recognized.
    /// </summary>
    bool encodeNextRune;

    public static string Render(InlineNode[] nodes)
    {
        var renderer = new MarkdownInlineRenderer();
        renderer.AppendRuns(Trim(ToRuns(nodes, InlineStyle.None)));
        return renderer.output.ToString();
    }

    public static int LongestBacktickRun(string text)
    {
        var longest = 0;
        var current = 0;
        foreach (var c in text) {
            current = c == '`' ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }
        return longest;
    }

    /// <summary>
    /// Determines the styles of all nodes, except for outerStyles: those already apply, so they need no delimiters.
    /// </summary>
    static List<Run> ToRuns(InlineNode[] nodes, InlineStyle outerStyles)
    {
        var runs = new List<Run>();
        Flatten(nodes, InlineStyle.None, runs);
        return SplitWhitespace(Merge([.. runs.Select(run => run with { Styles = run.Styles & ~outerStyles, }),]));
    }

    static void Flatten(InlineNode[] nodes, InlineStyle styles, List<Run> runs)
    {
        foreach (var node in nodes) {
            if (node is StyledInline styled) {
                Flatten(styled.Content, styles | styled.Style, runs);
            } else if (node is UnstyledInline unstyled && !IsEmpty(unstyled)) {
                runs.Add(new(unstyled, styles));
            }
        }
    }

    static bool IsEmpty(UnstyledInline node)
        => node switch {
            TextInline text => text.Text == "",
            CodeInline code => code.Code == "",
            LinkInline link => Trim(ToRuns(link.Content, InlineStyle.None)).Count == 0,
            ImageInline => false,
        };

    /// <summary>
    /// Merges adjacent text and adjacent code: their delimiters would otherwise touch, which has another meaning.
    /// </summary>
    static List<Run> Merge(List<Run> runs)
    {
        var merged = new List<Run>();
        foreach (var run in runs) {
            UnstyledInline? combined = merged.Count > 0 && merged[^1].Styles == run.Styles
                ? (merged[^1].Node, run.Node) switch {
                    (TextInline a, TextInline b) => new TextInline(a.Text + b.Text),
                    (CodeInline a, CodeInline b) => new CodeInline(a.Code + b.Code),
                    _ => null,
                }
                : null;
            if (combined != null) {
                merged[^1] = run with { Node = combined, };
            } else {
                merged.Add(run);
            }
        }
        return merged;
    }

    /// <summary>
    /// Styled content cannot start or end with whitespace in CommonMark. Therefore whitespace becomes separate runs, that only keep the styles that continue on both sides.
    /// </summary>
    static List<Run> SplitWhitespace(List<Run> runs)
    {
        var split = new List<Run>();
        foreach (var run in runs) {
            if (run.Node is TextInline text) {
                foreach (Match part in WhitespaceOrOther().Matches(LineBreaks().Replace(text.Text, " "))) {
                    split.Add(run with { Node = new TextInline(part.Value), });
                }
            } else {
                split.Add(run);
            }
        }

        var before = new InlineStyle[split.Count];
        var after = new InlineStyle[split.Count];
        var styles = InlineStyle.None;
        for (var i = 0; i < split.Count; i++) {
            styles = IsWhitespace(split[i]) ? styles & split[i].Styles : split[i].Styles;
            before[i] = styles;
        }
        styles = InlineStyle.None;
        for (var i = split.Count - 1; i >= 0; i--) {
            styles = IsWhitespace(split[i]) ? styles & split[i].Styles : split[i].Styles;
            after[i] = styles;
        }
        return [.. split.Select((run, i) => run with { Styles = before[i] & after[i], }),];
    }

    static bool IsWhitespace(Run run)
        => run.Node is TextInline { Text: var text, } && WhitespaceOnly().IsMatch(text);

    static List<Run> Trim(List<Run> runs)
    {
        var trimmed = new List<Run>(runs);
        while (trimmed.Count > 0 && trimmed[0].Node is TextInline first) {
            var text = first.Text.TrimStart(' ', '\t');
            if (text != "") {
                trimmed[0] = trimmed[0] with { Node = new TextInline(text), };
                break;
            }
            trimmed.RemoveAt(0);
        }
        while (trimmed.Count > 0 && trimmed[^1].Node is TextInline last) {
            var text = last.Text.TrimEnd(' ', '\t');
            if (text != "") {
                trimmed[^1] = trimmed[^1] with { Node = new TextInline(text), };
                break;
            }
            trimmed.RemoveAt(trimmed.Count - 1);
        }
        return trimmed;
    }

    void AppendRuns(List<Run> runs)
    {
        var openStyles = new Stack<InlineStyle>();
        for (var i = 0; i < runs.Count; i++) {
            var run = runs[i];
            while (openStyles.Any(style => !run.Styles.HasFlag(style))) {
                AppendClosingDelimiter(openStyles.Pop());
            }
            if (IsWhitespace(run)) {
                // An opening delimiter is not recognized before whitespace; a style that had to be interrupted continues after it.
                AppendNode(run);
                continue;
            }
            // The style that lasts longest must be the outer one.
            var stylesToOpen = new[] { InlineStyle.Bold, InlineStyle.Italic, }
                .Where(style => run.Styles.HasFlag(style) && !openStyles.Contains(style))
                .OrderByDescending(style => runs.Skip(i).TakeWhile(other => other.Styles.HasFlag(style)).Count())
                .ToArray();
            // A single letter directly before another opening delimiter may still be encoded, so that does not count.
            var startsWithLetter = run.Node is TextInline text && Rune.IsLetterOrDigit(text.Text.EnumerateRunes().First())
                && (text.Text.EnumerateRunes().Count() > 1 || i + 1 == runs.Count || (runs[i + 1].Styles & ~run.Styles) == InlineStyle.None);
            for (var j = 0; j < stylesToOpen.Length; j++) {
                AppendOpeningDelimiter(stylesToOpen[j], j == stylesToOpen.Length - 1 && startsWithLetter);
                openStyles.Push(stylesToOpen[j]);
            }
            AppendNode(run);
        }
        while (openStyles.Count > 0) {
            AppendClosingDelimiter(openStyles.Pop());
        }
    }

    static string Delimiter(InlineStyle style)
        => style == InlineStyle.Bold ? "**" : "_";

    void AppendOpeningDelimiter(InlineStyle style, bool isFollowedByLetter)
    {
        if (lastTextRune is var (position, rune) && MustEncodeNextToDelimiter(rune) && !(style == InlineStyle.Bold && isFollowedByLetter)) {
            output.Length = position;
            AppendEncoded(rune);
        }
        _ = AppendSyntax(Delimiter(style));
    }

    void AppendClosingDelimiter(InlineStyle style)
    {
        var isPrecededByLetter = lastTextRune is var (_, rune) && Rune.IsLetterOrDigit(rune);
        _ = AppendSyntax(Delimiter(style));
        encodeNextRune = !(style == InlineStyle.Bold && isPrecededByLetter);
    }

    /// <summary>
    /// Whitespace and punctuation may always precede or follow a delimiter. Encoding any other character works because then the delimiter is next to &amp; or ; instead.
    /// </summary>
    static bool MustEncodeNextToDelimiter(Rune rune)
        => !IsWhitespace(rune) && !(rune.IsAscii && (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune)));

    static bool IsWhitespace(Rune rune)
        => rune.Value is ' ' or '\t' or '\f' || Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator;

    void AppendEncoded(Rune rune)
        => output.Append("&#").Append(rune.Value.ToStringInvariant()).Append(';');

    StringBuilder AppendSyntax(string syntax)
    {
        lastTextRune = null;
        encodeNextRune = false;
        return output.Append(syntax);
    }

    void AppendNode(Run run)
        => _ = run.Node switch {
            TextInline text => AppendText(text.Text),
            CodeInline code => AppendCode(code.Code),
            LinkInline link => AppendLink(link, run.Styles),
            ImageInline image => AppendImage(image),
        };

    StringBuilder AppendLink(LinkInline link, InlineStyle outerStyles)
    {
        if (lastTextRune is (var position, { Value: '!', })) {
            _ = output.Insert(position, '\\'); // otherwise this would be an image
        }
        _ = AppendSyntax("[");
        AppendRuns(ToRuns(link.Content, outerStyles));
        return AppendSyntax($"]({EscapeDestination(link.Destination)})");
    }

    StringBuilder AppendImage(ImageInline image)
    {
        _ = AppendSyntax("![");
        _ = AppendText(LineBreaks().Replace(image.AlternativeText, " "));
        return AppendSyntax($"]({EscapeDestination(image.Source)})");
    }

    StringBuilder AppendText(string text)
    {
        // At the start of a block, "1." or "1)" would start a list.
        var listDelimiterPosition = output.Length == 0 && ListNumber().Match(text) is { Success: true, Length: var length, } ? length - 1 : -1;
        var position = 0;
        var previous = default(Rune?);
        foreach (var rune in text.EnumerateRunes()) {
            var nextPosition = position + rune.Utf16SequenceLength;
            var mustEscape = rune.Value switch {
                '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '~' or '|' => true,
                '#' => previous is not { } letter || !Rune.IsLetterOrDigit(letter), // "C#" is fine, but not at the start or end of a heading
                '&' => EntityLikeAtPosition().IsMatch(text, position),
                '-' or '+' or '>' => output.Length == 0,
                _ => position == listDelimiterPosition,
            };
            if (mustEscape) {
                _ = output.Append('\\');
            }
            var startPosition = output.Length;
            if (encodeNextRune && MustEncodeNextToDelimiter(rune)) {
                AppendEncoded(rune);
                lastTextRune = null;
            } else {
                _ = output.Append(rune.Value == 0 ? "\uFFFD" : rune.ToString());
                lastTextRune = (startPosition, rune);
            }
            encodeNextRune = false;
            previous = rune;
            position = nextPosition;
        }
        return output;
    }

    StringBuilder AppendCode(string code)
    {
        var singleLine = code.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\0', '\uFFFD');
        var delimiter = new string('`', LongestBacktickRun(singleLine) + 1);
        // CommonMark removes one space from both sides, if both are there and there is anything else.
        var needsPadding = singleLine.StartsWith('`') || singleLine.EndsWith('`')
            || singleLine.StartsWith(' ') && singleLine.EndsWith(' ') && singleLine.Trim(' ') != "";
        var padding = needsPadding ? " " : "";
        return AppendSyntax($"{delimiter}{padding}{singleLine}{padding}{delimiter}");
    }

    static string EscapeDestination(Uri uri)
    {
        var escaped = new StringBuilder();
        foreach (var c in uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString) {
            _ = c switch {
                <= ' ' or '\x7f' or '<' or '>' or '"' or '\\' or '`' => escaped.Append(CultureInfo.InvariantCulture, $"%{(int)c:X2}"),
                '(' or ')' => escaped.Append('\\').Append(c),
                _ => escaped.Append(c),
            };
        }
        return EntityLike().Replace(escaped.ToString(), "&amp;");
    }

    [GeneratedRegex(@"[ \t]*[\r\n]\s*")]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"[ \t\f\p{Zs}]+|[^ \t\f\p{Zs}]+")]
    private static partial Regex WhitespaceOrOther();

    [GeneratedRegex(@"\A[ \t\f\p{Zs}]*\z")]
    private static partial Regex WhitespaceOnly();

    [GeneratedRegex(@"\A[0-9]{1,9}[.)](?=[ \t]|\z)")]
    private static partial Regex ListNumber();

    [GeneratedRegex(@"&(?=#?[A-Za-z0-9]+;)")]
    private static partial Regex EntityLike();

    // Without \G this would search the rest of the text for every ampersand.
    [GeneratedRegex(@"\G&#?[A-Za-z0-9]+;")]
    private static partial Regex EntityLikeAtPosition();
}
