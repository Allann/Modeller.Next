using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Parsing;

public static partial class RmlCompiler
{
    public static bool IsRml(IEnumerable<SourceDocument> documents) => documents.Any(document =>
        document.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Any(line => line.Trim().StartsWith("rml ", StringComparison.Ordinal)));

    /// <summary>Whether a workspace's RML source needs <see cref="CompileWorkspace"/> rather than
    /// the single-context <see cref="Compile"/> — a cheap textual scan, true when more than one
    /// 'context' is declared, or when an 'import' statement appears at all. The single-context
    /// path never processes 'import' children (there is no second context to import from), so an
    /// import naming an unresolvable context must still route through <see cref="CompileWorkspace"/>
    /// to be validated rather than silently ignored.</summary>
    public static bool RequiresWorkspaceCompilation(IEnumerable<SourceDocument> documents)
    {
        var contextCount = 0;
        foreach (var line in documents.SelectMany(document =>
            document.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')).Select(line => line.Trim()))
        {
            if (line.StartsWith("context ", StringComparison.Ordinal) || line == "context") contextCount++;
            else if (line.StartsWith("import ", StringComparison.Ordinal)) return true;
        }
        return contextCount > 1;
    }

    public static ParseResult Compile(
        IEnumerable<SourceDocument> documents,
        ParseOptions options,
        CancellationToken cancellationToken = default)
    {
        var sources = documents.OrderBy(document => document.Name, StringComparer.Ordinal).ToArray();
        if (cancellationToken.IsCancellationRequested) return new(null, [], [], true);
        var parsed = ParseNodes(sources, options, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return new(null, [], [], true);
        var mistakes = parsed.Diagnostics.Concat(CheckStatements(parsed.Roots)).ToList();
        if (parsed.Diagnostics.Length > 0) return new(null, [], InDocumentOrder(mistakes), false);
        try
        {
            var model = Build(parsed.Roots, mistakes);
            if (mistakes.Count > 0) return new(null, [], InDocumentOrder(mistakes), false);
            var saf = new SourceDocument(".modeller/compiled.rml.saf", model.Saf);
            var result = DefinitionParser.Parse([saf], options, cancellationToken);
            var provenance = ToProvenance(model.Symbols);
            var diagnostics = RemapDiagnostics(result, provenance);
            return result with { Provenance = provenance, Diagnostics = diagnostics };
        }
        catch (RmlException exception)
        {
            return new(null, [], InDocumentOrder([.. mistakes, new(exception.Code, exception.Message, Span(exception.Node))]), false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new(null, [], MistakesOrInvalidSource(mistakes), false);
        }
    }

    /// <summary>
    /// Compiles a workspace that may declare more than one bounded context. Each declared
    /// declaration (entity, enumeration, fact, rule, behaviour) belongs to the nearest
    /// preceding 'context' declaration in source order. A 'context' may 'import' a fact
    /// exported by an earlier-declared context, producing a <see cref="ContextDependency"/>
    /// that a context-map projection can render as a real cross-context edge.
    /// </summary>
    public static WorkspaceParseResult CompileWorkspace(
        IEnumerable<SourceDocument> documents,
        ParseOptions options,
        CancellationToken cancellationToken = default)
    {
        var sources = documents.OrderBy(document => document.Name, StringComparer.Ordinal).ToArray();
        if (cancellationToken.IsCancellationRequested) return new([], [], [], [], true);
        var parsed = ParseNodes(sources, options, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return new([], [], [], [], true);
        var mistakes = parsed.Diagnostics.Concat(CheckStatements(parsed.Roots)).ToList();
        if (parsed.Diagnostics.Length > 0) return new([], [], [], InDocumentOrder(mistakes), false);
        try
        {
            var built = BuildWorkspace(parsed.Roots, mistakes);
            if (mistakes.Count > 0) return new([], [], [], InDocumentOrder(mistakes), false);
            var contexts = ImmutableArray.CreateBuilder<LoadedContextPackage>();
            var diagnostics = ImmutableArray.CreateBuilder<ParseDiagnostic>();
            var provenance = ToProvenance(built.Symbols);
            var cancelled = false;
            foreach (var contextModel in built.Contexts)
            {
                if (cancellationToken.IsCancellationRequested) { cancelled = true; break; }
                var saf = new SourceDocument($".modeller/compiled.{contextModel.Slug}.rml.saf", contextModel.Saf);
                var result = DefinitionParser.Parse([saf], options, cancellationToken);
                diagnostics.AddRange(RemapDiagnostics(result, provenance));
                cancelled |= result.IsCancelled;
                if (result.Package is not null) contexts.Add(result.Package);
            }
            return new(contexts.ToImmutable(), built.Dependencies, provenance, diagnostics.ToImmutable(), cancelled);
        }
        catch (RmlException exception)
        {
            return new([], [], [], InDocumentOrder([.. mistakes, new(exception.Code, exception.Message, Span(exception.Node))]), false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new([], [], [], MistakesOrInvalidSource(mistakes), false);
        }
    }

    /// <summary>Maps each identity-bearing RML symbol to the source span its declaration occupies —
    /// shared by <see cref="Compile"/> and <see cref="CompileWorkspace"/> so a generated SAF
    /// diagnostic can be relocated back to the RML line that produced it.</summary>
    private static ImmutableArray<SourceProvenance> ToProvenance(ImmutableArray<Symbol> symbols) =>
        symbols.Select(symbol => new SourceProvenance(
            symbol.Id,
            new SourceSpan(symbol.Document, symbol.Line, symbol.Column, symbol.Length),
            symbol.SemanticPath)).ToImmutableArray();

    /// <summary>Relocates each diagnostic raised against the generated SAF back to the RML source
    /// span that produced the referenced semantic identity, via <paramref name="provenance"/>.</summary>
    private static ImmutableArray<ParseDiagnostic> RemapDiagnostics(ParseResult result, ImmutableArray<SourceProvenance> provenance) =>
        result.Diagnostics.Select(diagnostic =>
        {
            var generated = result.Provenance.LastOrDefault(item => item.Span.Line == diagnostic.Location?.Line);
            var source = generated is null ? null : provenance.LastOrDefault(item =>
                item.SemanticId == generated.SemanticId && item.SemanticPath == generated.SemanticPath)
                ?? provenance.FirstOrDefault(item => item.SemanticId == generated.SemanticId);
            return diagnostic with { Location = source?.Span };
        }).ToImmutableArray();

    public static RmlSourceEdit Rename(string source, string oldName, string newName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var declaration = new Regex($"^(?<indent>\\s*)(?<kind>context|entity|lifecycle|stage|fact|rule|conclusion|behaviour|outcome|transition)\\s+{Regex.Escape(oldName)}\\s*$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        var updated = declaration.Replace(source, match => $"{match.Groups["indent"].Value}{match.Groups["kind"].Value} {newName}");
        updated = updated.Replace($"\"{oldName}\"", $"\"{newName}\"", StringComparison.Ordinal);
        return new(source, updated, !string.Equals(source, updated, StringComparison.Ordinal));
    }

    public static RmlSourceEdit EnsureIdentities(string source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length);
        for (var index = 0; index < lines.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[index]; var trimmed = line.TrimStart();
            var separator = trimmed.IndexOf(' '); var keyword = separator < 0 ? trimmed : trimmed[..separator];
            var value = separator < 0 ? string.Empty : trimmed[(separator + 1)..].TrimStart();
            var declaration = IdentityDeclarations.Contains(keyword) && !value.StartsWith('"');
            var hasIdentity = output.LastOrDefault(item => item.Trim().Length > 0)?.TrimStart().StartsWith("# @id=", StringComparison.Ordinal) == true;
            if (declaration && !hasIdentity)
            {
                var indentation = line[..(line.Length - trimmed.Length)];
                output.Add($"{indentation}# @id={Guid.CreateVersion7()}");
            }
            output.Add(line);
        }
        var updated = string.Join('\n', output);
        return new(source, updated, !string.Equals(source, updated, StringComparison.Ordinal));
    }

    public static RmlSourceEdit ApplyIdentities(string source, IReadOnlyList<string> identities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(identities);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length + identities.Count);
        var identityIndex = 0;
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = line.TrimStart();
            var separator = trimmed.IndexOf(' ');
            var keyword = separator < 0 ? trimmed : trimmed[..separator];
            var value = separator < 0 ? string.Empty : trimmed[(separator + 1)..].TrimStart();
            var declaration = IdentityDeclarations.Contains(keyword) && !value.StartsWith('"');
            var hasIdentity = output.LastOrDefault(item => item.Trim().Length > 0)?.TrimStart().StartsWith("# @id=", StringComparison.Ordinal) == true;
            if (declaration)
            {
                if (identityIndex >= identities.Count) throw new ArgumentException("The identity registry does not cover every RML declaration.", nameof(identities));
                if (!Guid.TryParse(identities[identityIndex], out var identity) || identity.Version != 7)
                    throw new ArgumentException("The identity registry contains an invalid identity.", nameof(identities));
                if (!hasIdentity)
                {
                    var indentation = line[..(line.Length - trimmed.Length)];
                    output.Add($"{indentation}# @id={identity}");
                }
                identityIndex++;
            }
            output.Add(line);
        }
        if (identityIndex != identities.Count) throw new ArgumentException("The identity registry contains unused identities.", nameof(identities));
        var updated = string.Join('\n', output);
        return new(source, updated, !string.Equals(source, updated, StringComparison.Ordinal));
    }

    /// <summary>
    /// Reads the ordered "# @id=" sequence already present in <paramref name="source"/> — the
    /// inverse of <see cref="ApplyIdentities"/>. Used by workspace export to materialize a durable
    /// registry from a document that has already had identities minted (via
    /// <see cref="EnsureIdentities"/>) or applied (via <see cref="ApplyIdentities"/>).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An identity-bearing declaration lacks a preceding "# @id=" comment, or that comment's value
    /// is not a valid UUIDv7 — the source must already be fully identified before harvesting.
    /// </exception>
    public static ImmutableArray<string> HarvestIdentities(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var identities = ImmutableArray.CreateBuilder<string>();
        string? lastNonBlank = null;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var separator = trimmed.IndexOf(' ');
            var keyword = separator < 0 ? trimmed : trimmed[..separator];
            var value = separator < 0 ? string.Empty : trimmed[(separator + 1)..].TrimStart();
            var declaration = IdentityDeclarations.Contains(keyword) && !value.StartsWith('"');
            if (declaration)
            {
                var identityMatch = lastNonBlank is null ? null : Identity().Match(lastNonBlank.TrimStart());
                if (identityMatch is not { Success: true })
                    throw new ArgumentException($"'{keyword} {value}' requires tooling-managed '# @id=<uuidv7>' metadata.", nameof(source));
                var identity = identityMatch.Groups["id"].Value;
                if (!Guid.TryParse(identity, out var parsed) || parsed.Version != 7)
                    throw new ArgumentException($"'{keyword} {value}' has an invalid identity.", nameof(source));
                identities.Add(identity);
            }
            if (trimmed.Trim().Length > 0) lastNonBlank = line;
        }
        return identities.ToImmutable();
    }

    /// <summary>Reads every statement into a tree. It continues after a mistake, so that the author sees independent
    /// mistakes together, but it does not report the side effects of an earlier mistake in the same document.</summary>
    private static (ImmutableArray<Node> Roots, ImmutableArray<ParseDiagnostic> Diagnostics) ParseNodes(
        SourceDocument[] sources, ParseOptions options, CancellationToken cancellationToken)
    {
        if (CheckSources(sources, options) is { } sourceDiagnostic) return ([], [sourceDiagnostic]);
        var lines = SourceLines(sources).ToArray();
        var reader = new NodeReader(lines, options);
        var count = 0;
        var tokenCount = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            if (cancellationToken.IsCancellationRequested) return ([], []);
            var (raw, line) = lines[index];
            tokenCount += raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            if (!raw.TrimStart().StartsWith('#')) count++;
            if (CheckLimits(tokenCount, count, options, line) is { } limitDiagnostic) return ([], [limitDiagnostic]);
            index = reader.Read(index);
        }
        reader.CloseDocument();
        return (reader.Roots.ToImmutable(), reader.Diagnostics.ToImmutable());
    }

    /// <summary>Builds the tree one line at a time and recovers from structural mistakes.</summary>
    private sealed class NodeReader((string Raw, SourceSpan Line)[] lines, ParseOptions options)
    {
        private readonly Stack<Node> _open = new();
        private string? _document;
        private string? _pendingId;
        private bool _documentHasMistake;

        public ImmutableArray<Node>.Builder Roots { get; } = ImmutableArray.CreateBuilder<Node>();
        public ImmutableArray<ParseDiagnostic>.Builder Diagnostics { get; } = ImmutableArray.CreateBuilder<ParseDiagnostic>();

        /// <summary>Reads the line at <paramref name="index"/>. Returns the index of the last line that it used.</summary>
        public int Read(int index)
        {
            var (raw, line) = lines[index];
            if (line.Document != _document) { CloseDocument(); _document = line.Document; }
            var text = raw.Trim();
            if (text.StartsWith('#')) { _pendingId = DeclaredIdentity(text) ?? _pendingId; return index; }
            if (text == "end") { CloseBlock(line); return index; }

            _open.TryPeek(out var parent);
            var keyword = text.Split(' ', 2)[0];
            if (!RmlGrammar.IsAllowedStatement(keyword, parent?.Keyword))
            {
                var startsNewDeclaration = parent is not null && StartsNewDeclaration(raw, keyword);
                Report(UnexpectedStatement(keyword, parent, startsNewDeclaration, line));
                if (!startsNewDeclaration) { _pendingId = null; return LastLineOfBlock(index, parent); }
                _open.Clear();
                parent = null;
            }
            Add(ReadStatement(raw, line, _pendingId, options), parent);
            return index;
        }

        /// <summary>Reports a block that is still open, because a block cannot continue in the next document.</summary>
        public void CloseDocument()
        {
            if (_open.TryPeek(out var unclosed) && !_documentHasMistake)
                Report(new("rml.block.unclosed", $"The '{unclosed.Keyword}' block requires 'end'.", Span(unclosed)));
            _open.Clear();
            _documentHasMistake = false;
        }

        private void CloseBlock(SourceSpan line)
        {
            if (!_open.TryPop(out _) && !_documentHasMistake)
                Report(new("rml.block.unexpected-end", "An 'end' has no open RML block.", line));
        }

        private void Add(Node node, Node? parent)
        {
            _pendingId = null;
            if (parent is not null) parent.Children.Add(node); else Roots.Add(node);
            if (RmlGrammar.OpensBlock(node.Keyword, parent?.Keyword)) _open.Push(node);
        }

        private void Report(ParseDiagnostic diagnostic)
        {
            _documentHasMistake = true;
            Diagnostics.Add(diagnostic);
        }

        /// <summary>An unindented declaration inside a block shows that the block has no 'end'. A quoted name is a reference.</summary>
        private static bool StartsNewDeclaration(string raw, string keyword) =>
            Indentation(raw) == 0 && RmlGrammar.OpensBlock(keyword, null) && !raw[keyword.Length..].TrimStart().StartsWith('"');

        /// <summary>Finds the end of the block that a rejected statement opens. The keyword is unknown, so only the
        /// indentation can show whether the next lines belong to it.</summary>
        private int LastLineOfBlock(int index, Node? parent)
        {
            var (raw, line) = lines[index];
            var indentation = Indentation(raw);
            var next = index + 1;
            while (next < lines.Length && lines[next].Line.Document == line.Document && Indentation(lines[next].Raw) > indentation) next++;
            var ownEnd = next < lines.Length && lines[next].Line.Document == line.Document && lines[next].Raw.Trim() == "end" &&
                Indentation(lines[next].Raw) == indentation && (parent is null || parent.Column - 1 < indentation);
            return ownEnd ? next : next - 1;
        }

        private static int Indentation(string raw) => raw.Length - raw.TrimStart().Length;
    }

    /// <summary>Every line that is not blank, with its location, in document order.</summary>
    private static IEnumerable<(string Raw, SourceSpan Line)> SourceLines(SourceDocument[] sources)
    {
        foreach (var source in sources)
        {
            var lines = source.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (!string.IsNullOrWhiteSpace(lines[index]))
                    yield return (lines[index], new(source.Name, index + 1, 1, lines[index].Length));
            }
        }
    }

    private static ParseDiagnostic? CheckLimits(int tokenCount, int statementCount, ParseOptions options, SourceSpan line)
    {
        if (tokenCount > options.MaximumTokens)
            return new("parse.limit.tokens", "RML source exceeds the configured token limit.", line);
        return statementCount > options.MaximumStatements
            ? new("parse.limit.statements", "RML source exceeds the configured statement limit.", line)
            : null;
    }

    /// <summary>The identity in an '# @id=' comment, or null for an ordinary comment.</summary>
    private static string? DeclaredIdentity(string comment) =>
        Identity().Match(comment) is { Success: true } match ? match.Groups["id"].Value : null;

    private static ParseDiagnostic? CheckSources(SourceDocument[] sources, ParseOptions options)
    {
        if (sources.Sum(source => source.Content.Length) > options.MaximumCharacters)
            return new("parse.limit.size", "RML source exceeds the configured character limit.", null);
        return sources.All(source => IsPackageRelative(source.Name))
            ? null
            : new("parse.path.invalid", "RML document names must remain within the package.", null);
    }

    private static Node ReadStatement(string raw, SourceSpan line, string? declaredId, ParseOptions options)
    {
        var text = raw.Trim();
        var split = text.IndexOf(' ');
        var keyword = split < 0 ? text : text[..split];
        var value = split < 0 ? string.Empty : Unquote(text[(split + 1)..].Trim());
        var id = declaredId;
        if (id is null && options.AllowTransientRmlIdentities && IdentityDeclarations.Contains(keyword) && !value.StartsWith('"'))
            id = Guid.CreateVersion7().ToString();
        return new(keyword, value, id, line.Document, line.Line, raw.IndexOf(keyword, StringComparison.Ordinal) + 1, raw.Length, []);
    }

    private static Model Build(ImmutableArray<Node> roots, List<ParseDiagnostic> mistakes)
    {
        RequireLanguageVersion1(roots);
        var context = Single(roots, "context");
        var symbols = new List<Symbol>();
        var byName = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        void Register(Node node) => RegisterSymbol(node, byName, symbols);
        void AddSymbol(Node node) => AppendSymbol(node, symbols);
        Register(context);
        foreach (var node in roots.Where(item => item.Keyword is "entity" or "enumeration" or "fact" or "rule" or "behaviour"))
            RegisterDeclaration(node, Register, AddSymbol);
        string Id(string name, Node owner) => ResolveId(name, owner, byName, mistakes);
        ValidateEntityOwnership(roots.Where(item => item.Keyword == "entity"), Id);

        var lines = new List<string> { "language 1.0", ContextHeader(context) };
        lines.AddRange(EmitDeclarations(
            roots.Where(item => item.Keyword == "entity"),
            roots.Where(item => item.Keyword == "enumeration"),
            roots.Where(item => item.Keyword == "fact"),
            roots.Where(item => item.Keyword == "rule"),
            roots.Where(item => item.Keyword == "behaviour"),
            Id, byName));
        return new(string.Join('\n', lines) + "\n", symbols.ToImmutableArray());
    }

    private static WorkspaceModel BuildWorkspace(ImmutableArray<Node> roots, List<ParseDiagnostic> mistakes)
    {
        RequireLanguageVersion1(roots);
        var contextNodes = roots.Where(item => item.Keyword == "context").ToArray();
        if (contextNodes.Length == 0) throw new RmlException("rml.statement.required", "At least one 'context' declaration is required.", roots.First());

        var symbols = new List<Symbol>();
        var byName = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        void Register(Node node) => RegisterSymbol(node, byName, symbols);
        void AddSymbol(Node node) => AppendSymbol(node, symbols);
        foreach (var context in contextNodes) Register(context);

        var ownerOf = ComputeContextOwnership(roots);
        foreach (var node in roots.Where(item => item.Keyword is "entity" or "enumeration" or "fact" or "rule" or "behaviour"))
            RegisterDeclaration(node, Register, AddSymbol);
        string Id(string name, Node owner) => ResolveId(name, owner, byName, mistakes);
        ValidateEntityOwnership(roots.Where(item => item.Keyword == "entity"), Id);

        var dependencies = ResolveImports(contextNodes, byName, ownerOf);

        var contexts = ImmutableArray.CreateBuilder<ContextModel>();
        foreach (var context in contextNodes)
        {
            bool OwnedBy(Node node) => ownerOf.GetValueOrDefault(node) == context;
            var lines = new List<string> { "language 1.0", ContextHeader(context) };
            lines.AddRange(EmitDeclarations(
                roots.Where(item => item.Keyword == "entity" && OwnedBy(item)),
                roots.Where(item => item.Keyword == "enumeration" && OwnedBy(item)),
                roots.Where(item => item.Keyword == "fact" && OwnedBy(item)),
                roots.Where(item => item.Keyword == "rule" && OwnedBy(item)),
                roots.Where(item => item.Keyword == "behaviour" && OwnedBy(item)),
                Id, byName));
            contexts.Add(new(context.Value, Slug(context.Value), string.Join('\n', lines) + "\n"));
        }

        return new(contexts.ToImmutable(), dependencies, symbols.ToImmutableArray());
    }

    private static void RequireLanguageVersion1(ImmutableArray<Node> roots)
    {
        var versions = roots.Where(item => item.Keyword == "rml").ToArray();
        var version = versions.FirstOrDefault() ?? throw new RmlException("rml.statement.required", "At least one 'rml' declaration is required.", roots.First());
        if (versions.Any(item => item.Value != "1.0")) throw new RmlException("rml.language.unsupported", $"RML version '{version.Value}' is not supported.", version);
    }

    private static string ContextHeader(Node context) =>
        $"context id={context.Id} name=\"{context.Value}\" slug={Slug(context.Value)} version={Child(context, "version").Value}";

    private static void RegisterSymbol(Node node, Dictionary<string, Node> byName, List<Symbol> symbols)
    {
        RequiredId(node);
        if (byName.TryGetValue(node.Value, out var existing))
            throw new RmlException("rml.name.duplicate", $"'{node.Keyword} {node.Value}' has the same name as '{existing.Keyword} {existing.Value}' ({existing.Document}:{existing.Line}). Names must be unique across the document.", node);
        byName.Add(node.Value, node);
        symbols.Add(new(node.Id!, node.Document, node.Line, node.Column, node.TextLength, null));
    }

    private static void AppendSymbol(Node node, List<Symbol> symbols)
    {
        RequiredId(node);
        symbols.Add(new(node.Id!, node.Document, node.Line, node.Column, node.TextLength, null));
    }

    /// <summary>Resolves a name to its identity. It records an unresolved name as a mistake and returns
    /// <see cref="Unresolved"/>, so that the build can continue and find more mistakes.</summary>
    private static string ResolveId(string name, Node owner, Dictionary<string, Node> byName, List<ParseDiagnostic> mistakes)
    {
        if (byName.TryGetValue(name, out var node)) return node.Id!;
        mistakes.Add(new("rml.reference.unresolved", $"RML reference '{name}' could not be resolved.", Span(owner)));
        return Unresolved;
    }

    private const string Unresolved = "";

    /// <summary>Validates every entity's optional 'owner' clause: the named owner must resolve to
    /// a declared entity (via <paramref name="id"/>, the same unresolved-reference mechanism a
    /// relationship's 'target' uses), an entity may never declare itself as its own owner, and the
    /// owner graph as a whole must be acyclic — no chain of 'owner' edges may loop back on the
    /// entity that started it. Cycle detection walks the functional graph formed by "at most one
    /// owner per entity" generically, so it rejects a cycle of any length, not just the 2- and
    /// 3-node shapes the acceptance scenarios happen to exercise.</summary>
    private static void ValidateEntityOwnership(IEnumerable<Node> entityNodes, Func<string, Node, string> id)
    {
        var entities = entityNodes.ToArray();
        var ownerIdByEntityId = new Dictionary<string, string>(StringComparer.Ordinal);
        var ownerNodeByEntityId = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            var ownerChild = entity.Children.SingleOrDefault(item => item.Keyword == "owner");
            if (ownerChild is null) continue;
            var ownerId = id(ownerChild.Value, ownerChild);
            if (ownerId == entity.Id)
                throw new RmlException("rml.entity.owner-self", $"Entity '{entity.Value}' cannot declare itself as its own owner.", ownerChild);
            ownerIdByEntityId[entity.Id!] = ownerId;
            ownerNodeByEntityId[entity.Id!] = ownerChild;
        }

        // Cycle detection over the owner graph, which is functional (each entity has at most one
        // outgoing 'owner' edge): walk each entity's owner chain, marking nodes 'visiting' while on
        // the current chain and 'done' once the chain is known to terminate without revisiting
        // itself. Landing back on a 'visiting' node means the chain looped back on itself.
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var start in entities)
        {
            if (state.GetValueOrDefault(start.Id!) != 0) continue;
            var chain = new List<string>();
            var current = start.Id!;
            while (true)
            {
                var currentState = state.GetValueOrDefault(current);
                if (currentState == 2) break;
                if (currentState == 1)
                {
                    var closingOwnerNode = ownerNodeByEntityId[chain[^1]];
                    throw new RmlException("rml.entity.owner-cycle", "Aggregate ownership cannot be circular.", closingOwnerNode);
                }
                state[current] = 1;
                chain.Add(current);
                if (!ownerIdByEntityId.TryGetValue(current, out var next)) break;
                current = next;
            }
            foreach (var visited in chain) state[visited] = 2;
        }
    }

    /// <summary>Registers a declaration and its identity-bearing children (lifecycle/stage,
    /// field/relationship, enumeration member, rule conclusion, behaviour outcome/transition) —
    /// shared by both the single-context and multi-context context builders.</summary>
    private static void RegisterDeclaration(Node node, Action<Node> register, Action<Node> addSymbol)
    {
        register(node);
        if (node.Keyword == "entity")
        {
            var lifecycle = node.Children.SingleOrDefault(item => item.Keyword == "lifecycle");
            if (lifecycle is not null)
            {
                register(lifecycle);
                foreach (var stage in lifecycle.Children.Where(item => item.Keyword == "stage")) register(stage);
            }
            foreach (var child in node.Children.Where(item => item.Keyword is "field" or "relationship")) addSymbol(child);
        }
        if (node.Keyword == "enumeration")
            foreach (var member in node.Children.Where(item => item.Keyword == "member")) addSymbol(member);
        if (node.Keyword == "rule") register(Child(node, "conclusion"));
        if (node.Keyword == "behaviour")
            foreach (var child in node.Children.Where(item => item.Keyword is "outcome" or "transition" or "event" or "effect")) register(child);
    }

    /// <summary>Assigns each entity/enumeration/fact/rule/behaviour to the nearest preceding
    /// 'context' declaration in source order.</summary>
    /// <summary>Assigns each entity/enumeration/fact/rule/behaviour to the nearest preceding
    /// 'context' declared in the SAME document — matching how a workspace already mixes multiple
    /// contexts in one file — or, for a document that declares no 'context' of its own (the
    /// conventional case: separate documents grouping entities/, facts/, behaviours/ ... under one
    /// shared context), to the first 'context' declared anywhere in the workspace. Ownership is
    /// never inferred from a *different* document's most recent context: a workspace's document
    /// names commonly don't sort with its context-declaring document first, and attributing an
    /// unrelated document's declarations to whichever context happens to sort last would silently
    /// misassign ownership rather than surface a clear diagnostic.</summary>
    private static Dictionary<Node, Node> ComputeContextOwnership(ImmutableArray<Node> roots)
    {
        var ownerOf = new Dictionary<Node, Node>(ReferenceEqualityComparer.Instance);
        var firstContext = roots.First(node => node.Keyword == "context");
        Node? currentDocumentContext = null;
        string? currentDocument = null;
        foreach (var node in roots)
        {
            if (node.Document != currentDocument) { currentDocument = node.Document; currentDocumentContext = null; }
            if (node.Keyword == "context") { currentDocumentContext = node; continue; }
            if (node.Keyword is not ("entity" or "enumeration" or "fact" or "rule" or "behaviour")) continue;
            ownerOf[node] = currentDocumentContext ?? firstContext;
        }
        return ownerOf;
    }

    private static ImmutableArray<ContextDependency> ResolveImports(
        IEnumerable<Node> contextNodes, Dictionary<string, Node> byName, Dictionary<Node, Node> ownerOf)
    {
        var dependencies = ImmutableArray.CreateBuilder<ContextDependency>();
        foreach (var context in contextNodes)
        {
            foreach (var import in context.Children.Where(item => item.Keyword == "import"))
            {
                var from = Child(import, "from");
                if (!byName.TryGetValue(from.Value, out var sourceContext) || sourceContext.Keyword != "context")
                    throw new RmlException("rml.import.context-unresolved", $"Bounded context '{from.Value}' could not be resolved.", from);
                if (!byName.TryGetValue(import.Value, out var factNode) || factNode.Keyword != "fact")
                    throw new RmlException("rml.import.fact-unresolved", $"Imported fact '{import.Value}' could not be resolved.", import);
                if (!ownerOf.TryGetValue(factNode, out var factOwner) || factOwner != sourceContext)
                    throw new RmlException("rml.import.context-unresolved", $"Fact '{import.Value}' is not declared by bounded context '{from.Value}'.", import);
                if (!factNode.Children.Any(item => item.Keyword == "export"))
                    throw new RmlException("rml.import.not-exported", $"Fact '{import.Value}' is not exported by bounded context '{from.Value}'.", import);
                dependencies.Add(new(
                    SemanticId.Parse(context.Id!), new(context.Value),
                    SemanticId.Parse(sourceContext.Id!), new(sourceContext.Value),
                    SemanticId.Parse(factNode.Id!), new(factNode.Value)));
            }
        }
        return dependencies.ToImmutable();
    }

    /// <summary>Emits SAF lines for one context's declarations — shared by the single-context and
    /// multi-context builders, which differ only in which declarations they pass in.</summary>
    private static List<string> EmitDeclarations(
        IEnumerable<Node> entities, IEnumerable<Node> enumerations, IEnumerable<Node> facts,
        IEnumerable<Node> rules, IEnumerable<Node> behaviours,
        Func<string, Node, string> id, Dictionary<string, Node> byName)
    {
        var lines = new List<string>();
        EmitEntities(lines, entities, id);
        EmitEnumerations(lines, enumerations);
        EmitFacts(lines, facts);
        EmitRules(lines, rules, id);
        EmitBehaviours(lines, behaviours, id, byName);
        return lines;
    }

    private static void EmitEntities(List<string> lines, IEnumerable<Node> entities, Func<string, Node, string> id)
    {
        foreach (var entity in entities)
        {
            var lifecycle = entity.Children.SingleOrDefault(item => item.Keyword == "lifecycle");
            var lifecycleText = lifecycle is null ? "" : $" lifecycle-id={lifecycle.Id} lifecycle-name=\"{lifecycle.Value}\" lifecycle-slug={Slug(lifecycle.Value)}";
            var owner = entity.Children.SingleOrDefault(item => item.Keyword == "owner");
            var ownerText = owner is null ? "" : $" aggregate-owner={id(owner.Value, owner)}";
            lines.Add($"entity id={entity.Id} name=\"{entity.Value}\" slug={Slug(entity.Value)}{lifecycleText}{ownerText}");
            if (lifecycle is not null) foreach (var stage in lifecycle.Children.Where(item => item.Keyword == "stage"))
                lines.Add($"stage owner={entity.Id} id={stage.Id} name=\"{stage.Value}\" slug={Slug(stage.Value)}");
            foreach (var field in entity.Children.Where(item => item.Keyword == "field"))
            {
                var type = Child(field, "type");
                var namedKind = new[] { "enumeration", "entity", "value" }.FirstOrDefault(kind => type.Value.StartsWith(kind + " ", StringComparison.Ordinal));
                var named = namedKind is not null ? $" named-type={id(Unquote(type.Value[(namedKind.Length + 1)..]), type)}" : "";
                var primitive = namedKind switch { "enumeration" => "Enumeration", "entity" => "EntityReference", "value" => "ValueTypeReference", _ => CanonicalType(type.Value.Split('(')[0]) };
                var precision = DecimalPrecision(type.Value);
                var stages = MemberStages(field, entity, lifecycle, id);
                lines.Add($"field owner={entity.Id} id={field.Id} name=\"{field.Value}\" slug={Slug(field.Value)} type={primitive}{named}{precision}{Flag(field, "optional")}{stages}");
            }
            foreach (var relationship in entity.Children.Where(item => item.Keyword == "relationship"))
            {
                var stages = MemberStages(relationship, entity, lifecycle, id);
                lines.Add($"relationship owner={entity.Id} id={relationship.Id} name=\"{relationship.Value}\" slug={Slug(relationship.Value)} target={ReferenceId(relationship, "target", id)} cardinality={Title(Child(relationship, "cardinality").Value)}{Flag(relationship, "optional")}{stages}");
            }
        }
    }

    private static void EmitEnumerations(List<string> lines, IEnumerable<Node> enumerations)
    {
        foreach (var enumeration in enumerations)
        {
            lines.Add($"enumeration id={enumeration.Id} name=\"{enumeration.Value}\" slug={Slug(enumeration.Value)}");
            foreach (var member in enumeration.Children.Where(item => item.Keyword == "member"))
                lines.Add($"enumeration-member owner={enumeration.Id} id={member.Id} name=\"{member.Value}\" slug={Slug(member.Value)} value={Child(member, "value").Value}");
        }
    }

    private static void EmitFacts(List<string> lines, IEnumerable<Node> facts)
    {
        foreach (var fact in facts)
            lines.Add($"fact id={fact.Id} name=\"{fact.Value}\" slug={Slug(fact.Value)} type={Title(Child(fact, "type").Value)}{Flag(fact, "export")}");
    }

    private static void EmitRules(List<string> lines, IEnumerable<Node> rules, Func<string, Node, string> id)
    {
        foreach (var rule in rules)
        {
            var inputs = rule.Children.Where(item => item.Keyword == "input").Select(item => id(item.Value, item)).ToArray();
            var when = Child(rule, "when");
            var operands = when.Children.Where(item => item.Keyword == "fact").Select(item => id(item.Value, item)).ToArray();
            var conclusion = Child(rule, "conclusion");
            var findings = rule.Children.Where(item => item.Keyword == "finding").Select(Finding).ToArray();
            string Findings(string disposition) => string.Join(',', findings.Where(item => item.Disposition == disposition).Select(item => $"{id(item.Fact, item.Node)}:{item.Code}"));
            var optional = new[] { ("true-findings", Findings("true")), ("false-findings", Findings("false")), ("missing-findings", Findings("missing")) }
                .Where(item => item.Item2.Length > 0).Select(item => $" {item.Item1}={item.Item2}");
            lines.Add($"rule id={rule.Id} name=\"{rule.Value}\" slug={Slug(rule.Value)} inputs={string.Join(',', inputs)} expression=and({string.Join(',', operands)}){string.Concat(optional)} conclusion-id={conclusion.Id} conclusion-name=\"{conclusion.Value}\" conclusion-slug={Slug(conclusion.Value)}{Flag(rule, "export")}");
        }
    }

    private static void EmitBehaviours(List<string> lines, IEnumerable<Node> behaviours, Func<string, Node, string> id, Dictionary<string, Node> byName)
    {
        foreach (var behaviour in behaviours)
        {
            lines.Add($"behaviour id={behaviour.Id} name=\"{behaviour.Value}\" slug={Slug(behaviour.Value)} entity={ReferenceId(behaviour, "for", id)}");
            EmitOwnedChildren(lines, behaviour, "outcome");
            EmitOwnedChildren(lines, behaviour, "event");
            EmitOwnedChildren(lines, behaviour, "effect");
            foreach (var requires in behaviour.Children.Where(item => item.Keyword == "requires"))
            {
                if (id(requires.Value, requires) == Unresolved) continue;
                var rule = byName[requires.Value];
                var facts = rule.Children.Where(item => item.Keyword == "input").Select(item => id(item.Value, item)).ToArray();
                lines.Add($"binding owner={behaviour.Id} rule={rule.Id} purpose=Requirement facts={string.Join(',', facts.Select(value => $"{value}:{value}"))}");
            }
            foreach (var transition in behaviour.Children.Where(item => item.Keyword == "transition"))
                lines.Add($"transition owner={behaviour.Id} id={transition.Id} name=\"{transition.Value}\" slug={Slug(transition.Value)} lifecycle={ReferenceId(transition, "lifecycle", id)} source={ReferenceId(transition, "from", id)} target={ReferenceId(transition, "to", id)} outcome={ReferenceId(transition, "outcome", id)}");
        }
    }

    /// <summary>Emits one SAF line per <paramref name="owner"/> child matching <paramref name="keyword"/>
    /// (outcome/event/effect all share this identity-only shape: id, name, slug, owner).</summary>
    private static void EmitOwnedChildren(List<string> lines, Node owner, string keyword)
    {
        foreach (var child in owner.Children.Where(item => item.Keyword == keyword))
            lines.Add($"{keyword} owner={owner.Id} id={child.Id} name=\"{child.Value}\" slug={Slug(child.Value)}");
    }

    private static (string Fact, string Disposition, string Code, Node Node) Finding(Node node)
    {
        var parts = QuotedTokens().Matches(node.Value).Select(match => match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value).ToArray();
        if (parts.Length != 3) throw new RmlException("rml.finding.invalid", "A finding requires a Fact, disposition, and stable code.", node);
        return (parts[0], parts[1].ToLowerInvariant(), parts[2], node);
    }
    private static string Flag(Node node, string keyword) => node.Children.Any(item => item.Keyword == keyword) ? $" {keyword}=true" : string.Empty;

    /// <summary>Resolves a field/relationship's 'stage' clauses (if any) to lifecycle stage ids, restricted to
    /// stages declared on this same entity's own 'lifecycle' block — a field cannot scope itself to another
    /// entity's stage. Returns the SAF ' stages=&lt;id&gt;,&lt;id&gt;' suffix, or empty when no 'stage' clause is present.</summary>
    private static string MemberStages(Node member, Node entity, Node? lifecycle, Func<string, Node, string> id)
    {
        var stageNodes = member.Children.Where(item => item.Keyword == "stage").ToArray();
        if (stageNodes.Length == 0) return string.Empty;
        if (lifecycle is null)
            throw new RmlException("rml.field.stage-without-lifecycle", $"'{member.Keyword} {member.Value}' declares a 'stage' but entity '{entity.Value}' has no 'lifecycle'.", stageNodes[0]);
        var lifecycleStageIds = lifecycle.Children.Where(item => item.Keyword == "stage").Select(item => item.Id).ToHashSet();
        var resolved = stageNodes.Select(stageNode =>
        {
            var stageId = id(stageNode.Value, stageNode);
            if (stageId != Unresolved && !lifecycleStageIds.Contains(stageId))
                throw new RmlException("rml.field.stage-unresolved", $"'{member.Keyword} {member.Value}' references stage '{stageNode.Value}', which is not a stage of entity '{entity.Value}''s own lifecycle.", stageNode);
            return stageId;
        });
        return $" stages={string.Join(',', resolved)}";
    }
    private static string DecimalPrecision(string value)
    {
        var match = DecimalType().Match(value);
        return match.Success ? $" precision={match.Groups["precision"].Value} scale={match.Groups["scale"].Value}" : "";
    }
    private static string CanonicalType(string value) => value.ToLowerInvariant() switch
    {
        "boolean" or "bool" => "Boolean",
        "text" or "string" => "String",
        "integer" or "int32" => "Int32",
        "byte" => "Byte", "int16" => "Int16", "int64" => "Int64",
        "date" => "Date", "time" => "Time", "datetime" => "DateTime",
        "datetimeoffset" => "DateTimeOffset", "identifier" or "uuid" => "UniqueIdentifier",
        "coordinate" => "GeographicCoordinate", "decimal" => "Decimal",
        _ => Title(value)
    };
    private static Node Single(IEnumerable<Node> nodes, string keyword) => nodes.SingleOrDefault(item => item.Keyword == keyword) ?? throw new RmlException("rml.statement.required", $"One '{keyword}' declaration is required.", nodes.First());
    private static Node Child(Node node, string keyword) => node.Children.SingleOrDefault(item => item.Keyword == keyword) ?? throw new RmlException("rml.statement.required", $"'{node.Keyword}' requires '{keyword}'.", node);
    private static string ReferenceId(Node node, string keyword, Func<string, Node, string> id)
    {
        var reference = Child(node, keyword);
        return id(reference.Value, reference);
    }
    private static string RequiredId(Node node)
    {
        if (node.Id is null) throw new RmlException("rml.identity.required", $"'{node.Keyword} {node.Value}' requires tooling-managed '# @id=<uuidv7>' metadata.", node);
        if (!Guid.TryParse(node.Id, out var identity) || identity.Version != 7)
            throw new RmlException("rml.identity.invalid", $"'{node.Keyword} {node.Value}' requires UUIDv7 identity metadata.", node);
        return node.Id;
    }
    private static string Slug(string value) => SlugCharacters().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
    private static string Title(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();
    private static string Unquote(string value) => value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;
    private static bool IsPackageRelative(string name)
    {
        var normalized = name.Replace('\\', '/');
        return !string.IsNullOrWhiteSpace(name) && !IsRooted(name) &&
            !normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("..", StringComparer.Ordinal);
    }
    private static bool IsRooted(string value) =>
        Path.IsPathRooted(value) || value.StartsWith('/') || value.StartsWith('\\') ||
        (value.Length >= 2 && value[1] == ':' && char.IsAsciiLetter(value[0]));
    private static SourceSpan Span(Node node) => new(node.Document, node.Line, node.Column, node.TextLength);
    private static readonly HashSet<string> IdentityDeclarations = ["context", "entity", "lifecycle", "stage", "field", "relationship", "enumeration", "member", "fact", "rule", "conclusion", "behaviour", "outcome", "transition", "event", "effect"];
    [GeneratedRegex("^#\\s*@id=(?<id>[0-9a-fA-F-]{36})\\s*$", RegexOptions.CultureInvariant)] private static partial Regex Identity();
    [GeneratedRegex("^decimal\\((?<precision>[0-9]+),(?<scale>[0-9]+)\\)$", RegexOptions.CultureInvariant)] private static partial Regex DecimalType();
    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)] private static partial Regex SlugCharacters();
    [GeneratedRegex("\"(?<quoted>[^\"]+)\"|(?<bare>\\S+)", RegexOptions.CultureInvariant)] private static partial Regex QuotedTokens();
    private sealed record Node(string Keyword, string Value, string? Id, string Document, int Line, int Column, int TextLength, List<Node> Children);
    private sealed record Symbol(string Id, string Document, int Line, int Column, int Length, string? SemanticPath);
    private sealed record Model(string Saf, ImmutableArray<Symbol> Symbols);
    private sealed record ContextModel(string Name, string Slug, string Saf);
    private sealed record WorkspaceModel(ImmutableArray<ContextModel> Contexts, ImmutableArray<ContextDependency> Dependencies, ImmutableArray<Symbol> Symbols);
    private sealed class RmlException(string code, string message, Node node) : Exception(message) { public string Code { get; } = code; public Node Node { get; } = node; }
}

public sealed record RmlSourceEdit(string Original, string Updated, bool Changed);

public sealed record WorkspaceParseResult(
    ImmutableArray<LoadedContextPackage> Contexts,
    ImmutableArray<ContextDependency> Dependencies,
    ImmutableArray<SourceProvenance> Provenance,
    ImmutableArray<ParseDiagnostic> Diagnostics,
    bool IsCancelled)
{
    public bool IsSuccess => !IsCancelled && Diagnostics.IsEmpty && !Contexts.IsDefaultOrEmpty;
}
