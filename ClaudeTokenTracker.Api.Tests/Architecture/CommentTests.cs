using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ClaudeTokenTracker.Api.Tests.Architecture;

/// <summary>Covers the Comments section of CLAUDE.md across every C# source file in the solution.</summary>
public class CommentTests
{
    private static readonly string[] MethodVerbs =
        ["Returns", "Builds", "Loads", "Saves", "Updates", "Deletes", "Sends", "Checks", "Starts", "Stops"];

    private static readonly HashSet<string> Filler = new(
        ["the", "a", "an", "of", "for", "to", "in", "on", "at", "by", "with", "and", "or", "all", "one", "row", "per",
            "is", "are", "whether", "that", "this", "its", "contract", "settings", "get", "gets", "set", "sets",
            .. MethodVerbs],
        StringComparer.OrdinalIgnoreCase);

    private static readonly Regex Summary = new(@"^/// <summary>(.+)</summary>$");
    private static readonly Regex Inheritdoc = new(@"^/// <inheritdoc( cref=""[^""]+"")? ?/>$");
    private static readonly Regex Banner = new(@"^// ── \S.* ──$");
    private static readonly Regex SecondSentence = new(@"[.!?]\s+\S");
    private static readonly Regex BannedWords = new(
        @"\b(we|our|us|previously|now|no longer|legacy|todo|fixme|because|so that|otherwise|throws|null when)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex FirstPersonI = new(@"\bI\b");

    private static readonly Lazy<IReadOnlyList<SyntaxTree>> Trees = new(ParseSolution);

    [Fact]
    public void Doc_comments_are_a_one_line_summary_or_inheritdoc()
    {
        var offenders = DocComments()
            .Where(d => d.Lines.Length != 1 || !(Summary.IsMatch(d.Lines[0]) || Inheritdoc.IsMatch(d.Lines[0])))
            .Select(d => d.Location);

        AssertNone(offenders);
    }

    [Fact]
    public void Summaries_are_one_clause_ending_with_a_period()
    {
        var offenders = Summaries()
            .Where(s => !s.Text.EndsWith('.') || s.Text.Contains(';')
                || SecondSentence.IsMatch(s.Text.Replace("e.g.", "eg").Replace("i.e.", "ie")))
            .Select(s => $"{s.Location}: {s.Text}");

        AssertNone(offenders);
    }

    [Fact]
    public void Summaries_use_no_banned_words()
    {
        var offenders = Summaries()
            .Where(s => BannedWords.IsMatch(s.Text) || FirstPersonI.IsMatch(s.Text))
            .Select(s => $"{s.Location}: {s.Text}");

        AssertNone(offenders);
    }

    [Fact]
    public void Summaries_open_with_the_pattern_of_their_declaration()
    {
        var offenders = Summaries()
            .Select(s => (s, Openings: ExpectedOpenings(s.Member, s.Path)))
            .Where(x => x.Openings is not null && !x.Openings.Any(o => x.s.Text.StartsWith(o, StringComparison.Ordinal)))
            .Select(x => $"{x.s.Location}: expected '{string.Join("' or '", x.Openings!)}': {x.s.Text}");

        AssertNone(offenders);
    }

    [Fact]
    public void Summaries_say_more_than_the_member_name()
    {
        var offenders = Summaries()
            .Where(s => !IsTestClass(s.Member, s.Path) && NameOf(s.Member) is { } name && RepeatsName(s.Text, name))
            .Select(s => $"{s.Location}: {s.Text}");

        AssertNone(offenders);
    }

    [Fact]
    public void Types_methods_and_options_properties_have_a_doc_comment()
    {
        var offenders = Trees.Value
            .SelectMany(t => t.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>().Select(m => (t, m)))
            .Where(x => !HasDocComment(x.m) && RequiresDocComment(x.m, x.t.FilePath))
            .Select(x => $"{Location(x.t, x.m.SpanStart)}: {NameOf(x.m)}");

        AssertNone(offenders);
    }

    [Fact]
    public void Test_methods_have_no_doc_comment()
    {
        var offenders = Trees.Value
            .SelectMany(t => t.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Select(m => (t, m)))
            .Where(x => IsTestMethod(x.m) && HasDocComment(x.m))
            .Select(x => $"{Location(x.t, x.m.SpanStart)}: {x.m.Identifier.Text}");

        AssertNone(offenders);
    }

    [Fact]
    public void Plain_comments_are_section_banners_or_notes_in_an_empty_block()
    {
        var offenders = Trees.Value
            .SelectMany(t => t.GetRoot().DescendantTrivia().Select(trivia => (t, trivia)))
            .Where(x => x.trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                || x.trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            .Where(x => !IsInEmptyBlock(x.trivia) && !IsBanner(x.trivia))
            .Select(x => $"{Location(x.t, x.trivia.SpanStart)}: {x.trivia}");

        AssertNone(offenders);
    }

    /// <summary>One doc comment with its raw lines and the declaration it sits on.</summary>
    private sealed record DocComment(string Location, string Path, string[] Lines, MemberDeclarationSyntax? Member);

    /// <summary>One single-line summary as plain text.</summary>
    private sealed record SummaryText(string Location, string Path, string Text, MemberDeclarationSyntax? Member);

    /// <summary>Builds a syntax tree for every solution C# file outside bin, obj and Migrations.</summary>
    private static IReadOnlyList<SyntaxTree> ParseSolution()
    {
        var root = SolutionDirectory();
        var options = CSharpParseOptions.Default.WithDocumentationMode(DocumentationMode.Parse);

        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !Regex.IsMatch(f, "(^|/)(bin|obj|Migrations)/"))
            .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, f)), options, f))
            .ToList();
    }

    /// <summary>Loads the folder that holds <c>ClaudeTokenTracker.slnx</c>, searching up from the test binaries.</summary>
    private static string SolutionDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "ClaudeTokenTracker.slnx"))) dir = dir.Parent!;
        return dir.FullName;
    }

    /// <summary>Returns every doc comment in the solution with its location, lines and member.</summary>
    private static IEnumerable<DocComment> DocComments() =>
        Trees.Value.SelectMany(tree => tree.GetRoot().DescendantTrivia()
            .Where(t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
                || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            .Select(t => new DocComment(
                Location(tree, t.SpanStart),
                tree.FilePath,
                t.ToFullString().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray(),
                t.Token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault())));

    /// <summary>Returns the plain text of every single-line summary doc comment.</summary>
    private static IEnumerable<SummaryText> Summaries() =>
        DocComments()
            .Where(d => d.Lines.Length == 1 && Summary.IsMatch(d.Lines[0]))
            .Select(d => new SummaryText(d.Location, d.Path, PlainText(Summary.Match(d.Lines[0]).Groups[1].Value), d.Member));

    /// <summary>Returns summary XML with cref and paramref names kept and every other tag removed.</summary>
    private static string PlainText(string xml)
    {
        var text = Regex.Replace(xml, @"<see cref=""(?:[\w.]*\.)?([^"".]+)""\s*/>", "$1");
        text = Regex.Replace(text, @"<(?:paramref|typeparamref) name=""([^""]+)""\s*/>", "$1");
        return Regex.Replace(text, "<[^>]+>", "").Trim();
    }

    /// <summary>Returns the summary openings allowed for a member kind and file path.</summary>
    private static string[]? ExpectedOpenings(MemberDeclarationSyntax? member, string path) => member switch
    {
        MethodDeclarationSyntax => MethodVerbs.Select(v => v + " ").ToArray(),
        PropertyDeclarationSyntax p when IsBool(p.Type) => ["Whether "],
        BaseFieldDeclarationSyntax f when IsBool(f.Declaration.Type) => ["Whether "],
        InterfaceDeclarationSyntax => ["Contract for "],
        EnumDeclarationSyntax => ["The "],
        TypeDeclarationSyntax t when IsTestClass(t, path) => ["Covers "],
        TypeDeclarationSyntax when path.EndsWith("/Models/Entities.cs") => ["One row per "],
        RecordDeclarationSyntax => ["One "],
        TypeDeclarationSyntax t when path.Contains("/Options/") && t.Identifier.Text.EndsWith("Options") =>
            ["Settings for "],
        TypeDeclarationSyntax when path.Contains("/Models/") => ["One "],
        TypeDeclarationSyntax => ["The "],
        _ => null
    };

    /// <summary>Checks whether a member is a type, delegate, non-test method or Options property.</summary>
    private static bool RequiresDocComment(MemberDeclarationSyntax member, string path) => member switch
    {
        BaseTypeDeclarationSyntax or DelegateDeclarationSyntax => true,
        MethodDeclarationSyntax m => !IsTestMethod(m),
        PropertyDeclarationSyntax => path.Contains("/Options/"),
        _ => false
    };

    /// <summary>Checks whether every non-filler word of a summary appears in the member name.</summary>
    private static bool RepeatsName(string text, string name)
    {
        var nameWords = Regex.Matches(name, "[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\\d+").Select(m => Stem(m.Value)).ToHashSet();
        return Regex.Matches(text, @"\p{L}+").Select(m => m.Value).Where(w => !Filler.Contains(w)).Select(Stem)
            .All(nameWords.Contains);
    }

    /// <summary>Returns a word lower-cased with trailing s characters trimmed.</summary>
    private static string Stem(string word) => word.ToLowerInvariant().TrimEnd('s');

    /// <summary>Returns the identifier a supported member declaration names.</summary>
    private static string? NameOf(MemberDeclarationSyntax? member) => member switch
    {
        BaseTypeDeclarationSyntax t => t.Identifier.Text,
        MethodDeclarationSyntax m => m.Identifier.Text,
        PropertyDeclarationSyntax p => p.Identifier.Text,
        BaseFieldDeclarationSyntax f => f.Declaration.Variables[0].Identifier.Text,
        EnumMemberDeclarationSyntax e => e.Identifier.Text,
        ConstructorDeclarationSyntax c => c.Identifier.Text,
        DelegateDeclarationSyntax d => d.Identifier.Text,
        _ => null
    };

    /// <summary>Checks whether a type syntax spells bool or nullable bool.</summary>
    private static bool IsBool(TypeSyntax type) => type.ToString() is "bool" or "bool?";

    /// <summary>Checks whether a member is a type in the Tests project whose name ends with Tests.</summary>
    private static bool IsTestClass(MemberDeclarationSyntax? member, string path) =>
        member is TypeDeclarationSyntax t && path.StartsWith("ClaudeTokenTracker.Api.Tests/")
        && t.Identifier.Text.EndsWith("Tests");

    /// <summary>Checks whether a method carries a Fact or Theory attribute.</summary>
    private static bool IsTestMethod(MethodDeclarationSyntax method) =>
        method.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is "Fact" or "Theory");

    /// <summary>Checks whether the leading trivia of a member holds a doc comment.</summary>
    private static bool HasDocComment(MemberDeclarationSyntax member) =>
        member.GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
            || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia));

    /// <summary>Checks whether a comment sits in a block with no statements.</summary>
    private static bool IsInEmptyBlock(SyntaxTrivia trivia) =>
        trivia.Token.Parent is BlockSyntax { Statements.Count: 0 };

    /// <summary>Checks whether a comment matches the banner form and sits outside any block.</summary>
    private static bool IsBanner(SyntaxTrivia trivia) =>
        Banner.IsMatch(trivia.ToString())
        && trivia.Token.LeadingTrivia.Contains(trivia)
        && !trivia.Token.Parent!.AncestorsAndSelf().OfType<BlockSyntax>().Any();

    /// <summary>Returns the file path and one-based line number of a position in a tree.</summary>
    private static string Location(SyntaxTree tree, int position) =>
        $"{tree.FilePath}:{tree.GetLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(position, 0)).StartLinePosition.Line + 1}";

    /// <summary>Checks that no offenders remain, listing each one in the failure message.</summary>
    private static void AssertNone(IEnumerable<string> offenders)
    {
        var list = offenders.ToList();
        Assert.True(list.Count == 0, $"{list.Count} comment(s) break the rule:\n{string.Join("\n", list)}");
    }
}
