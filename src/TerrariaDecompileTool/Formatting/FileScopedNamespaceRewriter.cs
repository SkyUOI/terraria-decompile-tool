// Adapted from tModLoader setup/Core/Formatting/FileScopedNamespaceRewriter.cs (MIT License, Copyright 2019 tModLoader Team).

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TerrariaDecompileTool.Formatting;

internal sealed class FileScopedNamespaceRewriter : CSharpSyntaxRewriter
{
    public override SyntaxNode? VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
    {
        if (node.Parent is not CompilationUnitSyntax cu || cu.Members.Count != 1)
            return base.VisitNamespaceDeclaration(node);

        return SyntaxFactory.FileScopedNamespaceDeclaration(
                node.AttributeLists,
                node.Modifiers,
                node.NamespaceKeyword,
                node.Name.WithoutTrailingTrivia(),
                SyntaxFactory.Token(SyntaxKind.SemicolonToken).WithTrailingTrivia(
                    node.Name.GetTrailingTrivia().Add(SyntaxFactory.EndOfLine(Environment.NewLine))),
                node.Externs,
                node.Usings,
                Unindent(node.Members))
            .WithTriviaFrom(node);
    }

    private static SyntaxList<MemberDeclarationSyntax> Unindent(SyntaxList<MemberDeclarationSyntax> members) =>
        new UnindentRewriter().VisitList(members);
}
