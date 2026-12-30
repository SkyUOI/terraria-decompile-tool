// Adapted from tModLoader setup/Core/FormatTask.cs (MIT License, Copyright 2019 tModLoader Team).

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Formatting;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Options;

namespace TerrariaDecompileTool.Formatting;

public static class CSharpSourceFormatter
{
    private static readonly AdhocWorkspace Workspace = CreateWorkspace();

    private static AdhocWorkspace CreateWorkspace()
    {
        var workspace = new AdhocWorkspace();
        OptionSet optionSet = workspace.CurrentSolution.Options
            .WithChangedOption(FormattingOptions.UseTabs, LanguageNames.CSharp, true)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInProperties, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInAccessors, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInAnonymousMethods, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInControlBlocks, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInAnonymousTypes, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInObjectCollectionArrayInitializers, false)
            .WithChangedOption(CSharpFormattingOptions.NewLinesForBracesInLambdaExpressionBody, false)
            .WithChangedOption(CSharpFormattingOptions.IndentSwitchCaseSection, true)
            .WithChangedOption(CSharpFormattingOptions.IndentSwitchCaseSectionWhenBlock, false);

        workspace.TryApplyChanges(workspace.CurrentSolution.WithOptions(optionSet));
        return workspace;
    }

    public static string Format(string source, bool aggressive = true, CancellationToken cancellationToken = default)
    {
        // Use a larger stack for very large vanilla files (e.g. Main.cs, WorldGen.cs, Player.cs, Item.cs).
        if (source.Length > 1_000_000)
        {
            var tcs = new TaskCompletionSource<string>();
            var thread = new Thread(() =>
            {
                try
                {
                    tcs.SetResult(FormatCore(source, aggressive, cancellationToken));
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }, maxStackSize: 4_000_000)
            {
                IsBackground = true,
            };
            thread.Start();
            return tcs.Task.GetAwaiter().GetResult();
        }

        return FormatCore(source, aggressive, cancellationToken);
    }

    private static string FormatCore(string source, bool aggressive, CancellationToken cancellationToken)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(preprocessorSymbols: ["SERVER"]),
            cancellationToken: cancellationToken);

        SyntaxNode node = tree.GetRoot(cancellationToken);
        if (aggressive)
        {
            node = new NoNewlineBetweenFieldsRewriter().Visit(node);
            node = new RemoveBracesFromSingleStatementRewriter().Visit(node);
        }

        node = new AddVisualNewlinesRewriter().Visit(node)!;
        node = new FileScopedNamespaceRewriter().Visit(node)!;
        node = Formatter.Format(node, Workspace, cancellationToken: cancellationToken);
        node = new CollectionInitializerFormatter().Visit(node);
        return node.ToFullString();
    }
}
