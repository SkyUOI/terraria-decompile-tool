// Adapted from tModLoader setup/Core/Formatting/RemoveBracesFromSingleStatementRewriter.cs (MIT License, Copyright 2019 tModLoader Team).

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TerrariaDecompileTool.Formatting;

internal sealed class RemoveBracesFromSingleStatementRewriter : CSharpSyntaxRewriter
{
    private readonly SyntaxAnnotation processedAnnotation = new();

    public override SyntaxNode? VisitIfStatement(IfStatementSyntax node)
    {
        if (node.HasAnnotation(processedAnnotation))
            return base.VisitIfStatement(node);

        if (NoClausesNeedBraces(node))
            node = RemoveClauseBraces(node);

        node = AnnotateTreeProcessed(node);
        return base.VisitIfStatement(node);
    }

    private IfStatementSyntax AnnotateTreeProcessed(IfStatementSyntax node)
    {
        if (node.Else?.Statement is IfStatementSyntax elseIfStmt)
            node = node.WithElse(node.Else.WithStatement(AnnotateTreeProcessed(elseIfStmt)));

        return node.WithAdditionalAnnotations(processedAnnotation);
    }

    private bool NoClausesNeedBraces(IfStatementSyntax ifStmt)
    {
        while (true)
        {
            if (!StatementIsSingleLine(ifStmt.Statement))
                return false;

            StatementSyntax? elseStmt = ifStmt.Else?.Statement;
            if (elseStmt == null)
                return true;

            if (elseStmt is IfStatementSyntax elseIfStmt)
                ifStmt = elseIfStmt;
            else
                return StatementIsSingleLine(elseStmt);
        }
    }

    private static bool StatementIsSingleLine(StatementSyntax node)
    {
        return node switch
        {
            BlockSyntax block => block.Statements.Count == 1 &&
                                 block.GetLeadingTrivia().All(SyntaxUtils.IsWhitespace) &&
                                 block.GetTrailingTrivia().All(SyntaxUtils.IsWhitespace) &&
                                 StatementIsSingleLine(block.Statements[0]),
            IfStatementSyntax => false,
            LabeledStatementSyntax => false,
            LocalDeclarationStatementSyntax => false,
            _ => node.SpansSingleLine(),
        };
    }

    private static IfStatementSyntax RemoveClauseBraces(IfStatementSyntax node)
    {
        if (node.Statement is BlockSyntax block)
        {
            node = node
                .WithStatement(RemoveBraces(block))
                .WithCloseParenToken(EnsureEndsLine(node.CloseParenToken));
        }

        if (node.Else is ElseClauseSyntax elseClause)
        {
            if (elseClause.Statement is IfStatementSyntax elseIf)
            {
                elseClause = elseClause.WithStatement(RemoveClauseBraces(elseIf));
            }
            else if (elseClause.Statement is BlockSyntax elseBlock)
            {
                elseClause = elseClause
                    .WithStatement(RemoveBraces(elseBlock))
                    .WithElseKeyword(EnsureEndsLine(elseClause.ElseKeyword));
            }

            node = node.WithElse(elseClause);
        }

        return node;
    }

    private static SyntaxToken EnsureEndsLine(SyntaxToken token) =>
        token.WithTrailingTrivia(EnsureEndsLine(token.TrailingTrivia));

    private static StatementSyntax EnsureEndsLine(StatementSyntax node) =>
        node.WithTrailingTrivia(EnsureEndsLine(node.GetTrailingTrivia()));

    private static SyntaxTriviaList EnsureEndsLine(SyntaxTriviaList trivia) =>
        trivia.LastOrDefault().IsKind(SyntaxKind.EndOfLineTrivia)
            ? trivia
            : trivia.Add(SyntaxFactory.EndOfLine(Environment.NewLine));

    private static StatementSyntax RemoveBraces(BlockSyntax block) => EnsureEndsLine(block.Statements[0]);

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax method)
    {
        if (method.Body != null &&
            StatementIsSingleLine(method.Body) &&
            method.Body.DescendantTrivia().All(SyntaxUtils.IsWhitespace) &&
            method.Body.Statements[0] is ReturnStatementSyntax returnStatement &&
            returnStatement.Expression != null)
        {
            method = method
                .WithBody(null)
                .WithExpressionBody(SyntaxFactory.ArrowExpressionClause(returnStatement.Expression))
                .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
        }

        return base.VisitMethodDeclaration(method);
    }
}
