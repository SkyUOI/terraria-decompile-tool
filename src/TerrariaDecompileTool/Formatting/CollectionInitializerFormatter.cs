// Adapted from tModLoader setup/Core/Formatting/CollectionInitializerFormatter.cs (MIT License, Copyright 2019 tModLoader Team).

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TerrariaDecompileTool.Formatting;

internal sealed class CollectionInitializerFormatter : CSharpSyntaxRewriter
{
    private readonly Dictionary<SyntaxToken, SyntaxToken> changes = [];

    public override SyntaxNode? VisitInitializerExpression(InitializerExpressionSyntax node)
    {
        if (!node.DescendantTrivia().All(SyntaxUtils.IsWhitespace))
            return node;

        if (node.IsKind(SyntaxKind.ComplexElementInitializerExpression))
            node = VisitElementInitializer(node);

        if (node.IsKind(SyntaxKind.CollectionInitializerExpression) || node.IsKind(SyntaxKind.ArrayInitializerExpression))
            FixIndentation(node);

        return base.VisitInitializerExpression(node);
    }

    private void FixIndentation(InitializerExpressionSyntax node)
    {
        string indent = node.GetIndentation();

        SyntaxNodeOrToken prevNode = node.OpenBraceToken;
        foreach (SyntaxNodeOrToken nodeOrToken in node.Expressions.GetWithSeparators())
        {
            if (nodeOrToken.IsNode && prevNode.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia))
            {
                SyntaxToken tok = nodeOrToken.AsNode()!.GetFirstToken();
                AddChange(tok, tok.WithLeadingWhitespace(indent + '\t'));
            }
            prevNode = nodeOrToken;
        }

        if (prevNode.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia))
            AddChange(node.CloseBraceToken, node.CloseBraceToken.WithLeadingWhitespace(indent));
    }

    private void AddChange(SyntaxToken node, SyntaxToken replacement)
    {
        if (node != replacement)
            changes.TryAdd(node, replacement);
    }

    public override SyntaxToken VisitToken(SyntaxToken token)
    {
        if (changes.TryGetValue(token, out SyntaxToken replacement))
            token = replacement;

        return base.VisitToken(token);
    }

    private static InitializerExpressionSyntax VisitElementInitializer(InitializerExpressionSyntax node)
    {
        if (node.Expressions.Count != 2 || !node.Expressions.All(SyntaxUtils.SpansSingleLine))
            return node;

        SeparatedSyntaxList<ExpressionSyntax> exprs = node.Expressions;
        exprs = SyntaxFactory.SeparatedList<ExpressionSyntax>(SyntaxFactory.NodeOrTokenList(
            exprs[0].WithoutTrivia(),
            exprs.GetSeparator(0).WithLeadingTrivia().WithTrailingTrivia(SyntaxFactory.Whitespace(" ")),
            exprs[1].WithLeadingTrivia().WithTrailingTrivia(SyntaxFactory.Whitespace(" "))));

        SyntaxToken closeBrace = node.CloseBraceToken.WithLeadingTrivia(SyntaxTriviaList.Empty);
        if (node.Parent is InitializerExpressionSyntax parent && node != parent.Expressions.Last())
            closeBrace = closeBrace.WithTrailingTrivia(SyntaxTriviaList.Empty);

        return node
            .WithOpenBraceToken(node.OpenBraceToken.WithTrailingTrivia(SyntaxFactory.Whitespace(" ")))
            .WithExpressions(exprs)
            .WithCloseBraceToken(closeBrace);
    }
}
