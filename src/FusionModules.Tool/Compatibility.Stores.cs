namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Compatibility"/>: a package's one store of a process — Marten's IDocumentStore — that several
/// services configure each for itself. It is join's problem too, which stops there; convert names it first, before the
/// host is written.
/// </summary>
internal static partial class Compatibility
{
    private static IEnumerable<Card> Stores(List<HostInfo> modules, ISolutionView view, SourceFiles files)
    {
        foreach (var (service, method, _) in Joiner.OneStore)
        {
            var calls = new List<(string Service, string File, int Line, string Text)>();
            foreach (var module in modules)
            {
                foreach (var file in files.Own(module.Service).Where(file => files.Lines(file).Any(line => line.Contains(method, StringComparison.Ordinal))))
                {
                    calls.AddRange(Joiner.StoreCalls(string.Join('\n', files.Lines(file)), method).Select(call => (module.Service, file, call.Line, call.Text)));
                }
            }

            var services = calls.Select(call => call.Service).Distinct(StringComparer.Ordinal).ToList();
            if (services.Count < 2 || calls.Select(call => call.Text).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var store = service[(service.LastIndexOf('.') + 1)..];
            var sessions = services.SelectMany(owner => files.Own(owner))
                .SelectMany(file => files.Lines(file).Select((line, index) => (File: file, Index: index, Text: line)))
                .Where(line => Joiner.TakesASession(line.Text)).ToList();
            yield return new Card
            {
                Kind = "one-per-process",
                Key = $"one-per-process|{service}",
                Title = $"{store}: {string.Join(" and ", services)} each configure one with {method}, and one process has one",
                Why = "In one host the last registration is every module's: its database, its schema and its documents' identities. The others read and write there, and nothing fails at the start. join stops at it.",
                Choice = $"Leave {method} to one module and give each other module a store of its own (AddMartenStore<I<Module>Store>, an interface of the module's that extends {store}), taken where its sessions are: it opens them from that store.",
                OwnersEdit = true,
                BeforeJoin = true,
                Services = [with(global::System.StringComparer.Ordinal), .. services],
                Places =
                [
                    .. calls.Select(call => Waiting(view, call.File, call.Line - 1, files.Lines(call.File)[call.Line - 1])),
                    .. sessions.Select(session => Waiting(view, session.File, session.Index, session.Text)),
                ],
            };
        }
    }
}
