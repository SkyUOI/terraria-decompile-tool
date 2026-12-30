// Adapted from tModLoader setup/Core/Formatting/SyntaxUtils.cs (MIT License, Copyright 2019 tModLoader Team).

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace TerrariaDecompileTool.Formatting;

internal static class SyntaxUtils
{
    public static bool SpansSingleLine(this SyntaxNode node) =>
        !node.DescendantTrivia(node.Span).Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));

    public static bool IsWhitespace(this SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);

    public static string GetIndentation(this SyntaxNode node) => GetIndentation(node.SyntaxTree, node.SpanStart);

    public static string GetIndentation(this SyntaxToken node) => GetIndentation(node.SyntaxTree, node.SpanStart);

    private static string GetIndentation(SyntaxTree? tree, int position)
    {
        if (tree is null)
            return string.Empty;

        int start = tree.GetText().Lines.GetLineFromPosition(position).Start;
        SyntaxTrivia whitespace = tree.GetRoot().FindTrivia(start, true);
        return whitespace.ToFullString();
    }

    public static SyntaxToken WithLeadingWhitespace(this SyntaxToken node, string indent) =>
        WithLeadingWhitespace((SyntaxNodeOrToken)node, indent).AsToken();

    private static SyntaxNodeOrToken WithLeadingWhitespace(this SyntaxNodeOrToken node, string indent)
    {
        SyntaxTriviaList t = node.GetLeadingTrivia();
        if (t.Count == 0 || !t.Last().IsKind(SyntaxKind.WhitespaceTrivia))
            t = t.Add(SyntaxFactory.Whitespace(indent));
        else if (t.Last().ToFullString() == indent)
            return node;
        else
            t = t.Replace(t.Last(), SyntaxFactory.Whitespace(indent));

        return node.WithLeadingTrivia(t);
    }
}
