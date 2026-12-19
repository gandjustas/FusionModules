using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace FusionModules.CodeFixes;

/// <summary>
/// Fix all, one document after another, each through the fix itself. The batch fixer merges text
/// changes and cannot add the files these fixes create — and <c>dotnet format</c> fixes everything
/// through this. A later document sees what an earlier one added: the module a program was
/// converted into, the classes an earlier context was given.
/// </summary>
internal sealed class DocumentByDocumentFixAll(string title, string equivalenceKey, Func<Document, CancellationToken, Task<Solution>> fix) : FixAllProvider
{
    public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() =>
        [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution];

    public override async Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
    {
        var documents = new List<DocumentId>();
        if (fixAllContext.Scope == FixAllScope.Document)
        {
            if (fixAllContext.Document is { } document)
            {
                documents.Add(document.Id);
            }
        }
        else
        {
            var projects = fixAllContext.Scope == FixAllScope.Solution
                ? fixAllContext.Solution.Projects
                : [fixAllContext.Project];
            foreach (var project in projects)
            {
                var diagnostics = await fixAllContext.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
                documents.AddRange(diagnostics
                    .Select(diagnostic => project.GetDocument(diagnostic.Location.SourceTree)?.Id)
                    .OfType<DocumentId>()
                    .Distinct());
            }
        }

        if (documents.Count == 0)
        {
            return null;
        }

        return CodeAction.Create(
            title,
            async cancellationToken =>
            {
                var solution = fixAllContext.Solution;
                foreach (var id in documents)
                {
                    if (solution.GetDocument(id) is { } document)
                    {
                        solution = await fix(document, cancellationToken).ConfigureAwait(false);
                    }
                }

                return solution;
            },
            equivalenceKey);
    }
}
