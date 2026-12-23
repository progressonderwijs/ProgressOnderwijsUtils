using System.Linq;
using System.Threading.Tasks;
using ExpressionToCodeLib;
using Microsoft.CodeAnalysis;
using Xunit;

namespace ProgressOnderwijsUtils.Analyzers.Tests;

/// <summary>
/// Verifies that markdown that is nested incorrectly does not compile.
/// </summary>
public sealed class MarkdownCompileErrorTest
{
    static async Task<string[]> CompileErrors(string expression)
    {
        var source = $$"""
            using System;
            using ProgressOnderwijsUtils.Markdown;
            class C
            {
                object M(Uri uri, MarkdownBuilder builder)
                    => {{expression}};
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new IfNotFalseAnalyzer(), source);
        return [.. diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()),];
    }

    [Theory]
    [InlineData("""builder.Paragraph("text")""")]
    [InlineData("""builder.Paragraph($"a {Md.Code("b")} {Md.Link("c", uri)} {1}")""")]
    [InlineData("""builder.Paragraph(Md.Bold(Md.Link(Md.Italic("a"), uri)))""")]
    [InlineData("""builder.Paragraph(Md.Bold((MarkdownInline)$"a {Md.Link("b", uri)}"))""")]
    [InlineData("""Md.Link($"a {Md.Bold($"b {Md.Italic("c")}")} {Md.Image("d", uri)}", uri)""")]
    [InlineData("""builder.BulletList("a", $"b {Md.Link("c", uri)}", Md.Code("d"), builder.Paragraph("e"))""")]
    [InlineData("""builder.Quote(builder.Quote($"a {Md.Code("b")}"))""")]
    public async Task ValidNestingCompiles(string expression)
    {
        var errors = await CompileErrors(expression);
        PAssert.That(() => errors.None());
    }

    [Theory]
    [InlineData("""builder.Paragraph(builder.Paragraph("a"))""", "CS1503")]
    [InlineData("""builder.Paragraph($"a {builder.Paragraph("b")}")""", null)]
    [InlineData("""builder.Heading1(builder.Heading2("a"))""", "CS1503")]
    [InlineData("""builder.BulletList($"a {builder.Paragraph("b")}")""", null)]
    [InlineData("""Md.Bold(builder.Paragraph("a"))""", "CS1503")]
    [InlineData("""Md.Link(Md.Link("a", uri), uri)""", "CS1503")]
    [InlineData("""Md.Link($"a {Md.Link("b", uri)}", uri)""", null)]
    [InlineData("""Md.Link(Md.Bold(Md.Link("a", uri)), uri)""", "CS1503")]
    [InlineData("""Md.Link("a", "https://example.com")""", "CS1503")]
    [InlineData("""builder.BulletList()""", "CS7036")]
    [InlineData("""builder.Paragraph($"{new object()}")""", null)]
    public async Task InvalidNestingDoesNotCompile(string expression, string? errorCode)
    {
        var errors = await CompileErrors(expression);
        PAssert.That(() => errors.Length > 0 && errors.All(error => errorCode == null || error.Contains(errorCode)));
        TestContext.Current.TestOutputHelper?.WriteLine(errors.JoinStrings("\n"));
    }
}
