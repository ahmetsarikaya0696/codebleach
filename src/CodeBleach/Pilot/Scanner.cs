using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodeBleach.Pilot;

public record Finding(int File, int Line, string Rule, string Severity)
{
    internal string? SyntaxContext {get;init;}
    internal string? Shape { get; init; }
    internal string? Category { get; init; }
}

public static class Scanner
{
    public static string Fold(string text) => new string(text.Replace('ı','i').Replace('İ','I')
        .Normalize(NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToUpperInvariant();

    public static bool Boundary(string text, int i, int length) =>
        length > 3 || ((i == 0 || !char.IsLetterOrDigit(text[i-1]) ||
            char.IsLower(text[i-1]) && char.IsUpper(text[i])) &&
            (i+length == text.Length || !char.IsLetterOrDigit(text[i+length]) ||
             char.IsUpper(text[i+length]) && i+length+1 < text.Length && char.IsLower(text[i+length+1])));

    static bool ContainsName(string text, string name)
    {
        string folded = Fold(text), needle = Fold(name);
        if (needle.Length == 0) throw new InvalidDataException();
        for (int i = folded.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = folded.IndexOf(needle, i + 1, StringComparison.Ordinal))
            if (Boundary(text, i, needle.Length)) return true;
        return false;
    }

    static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));
    internal static readonly Regex MaskedNamespace = new(
        @"\bCbAlias[0-9]{6}(?:\.[A-Za-z_]\w*)*\.(?:App|Internal|Test|Net|IO|Com|Org|Tr|Dev|Local|Gov|Edu|Corp|Lan|Cloud|Co|Biz|Info)\b",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));

    const string SensitiveName = @"ad\s*soyad|full.?name|(?:db|smtp|user)?password|pwd|(?:client.?|app.?)?secret|api.?key|(?:access.?|refresh.?)?token|private.?key|connectionstrings?|data source|server";
    internal static readonly Regex Sensitive = Pattern($$"""
        \b(?:\d{11}|TR(?:\s*\d){24})\b|(?:\+?90[\s-]?)?0?5\d\d(?:[ -]?\d){7}\b|[\w.+-]+@[\w.-]+\.\w+|(?<assignment>{{SensitiveName}})\b["']?\s*[:=]|bearer\s+\S+|-----BEGIN .*PRIVATE KEY|eyJ[\w-]+\.[\w-]+\.
        """);
    // Raw markup and script text do not have a standalone C# syntax tree.
    // Catch keys split from their operator, dictionary writes and Razor auto-properties.
    static readonly Regex IndirectAssignment = Pattern($$$"""
        (?:{{{SensitiveName}}})\b["']?(?:[ \t]*[\r\n]\s*[:=]|\s*\]\s*=|\s*\{(?:\s*(?:(?:private|protected|internal)\s+)?(?:get|set|init)\s*;){1,2}\s*\}\s*=)
        """);
    // Match the entire namespace declaration value, never a URL prefix.
    static readonly Regex PublicNamespace=new("""
        (\sxmlns(?::[A-Za-z_][\w.-]*)?\s*=\s*(["']))http://www\.w3\.org/(?:2000/svg|1999/xlink|1999/xhtml|2001/XMLSchema(?:-instance)?)\2
        """,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    static readonly Regex Address = Pattern("""
        (?:https?|ftp|wss?)://|\\\\[^\\]|\b[a-z]:[\\/]|(?:\d{1,3}\.){3}\d{1,3}|:\d{2,5}\b|(?:[\w-]+\.)+(?:com|net|org|tr|io|dev|local|internal|test|gov|edu|corp|lan|cloud|app|co|biz|info)\b|(?:^|[\s"=])/(?:home|users|var|opt)/
        """);
    // Exact, bound source properties only. No exception for literals,
    // comments, unresolved members, or the rest of the containing line.
    internal static IEnumerable<(int Start,int Length)> BoundMembers(SemanticModel model,string text,int offset)
    {
        foreach (Match hit in Address.Matches(text))
        {
            if (!hit.Value.Contains('.') || !char.IsLetter(hit.Value[0])) continue;
            var token=model.SyntaxTree.GetRoot().FindToken(offset+hit.Index);
            if (token.SpanStart!=offset+hit.Index || token.Parent is not IdentifierNameSyntax id) continue;
            var exact=id.Ancestors().FirstOrDefault(n=>n.SpanStart==id.SpanStart && n.Span.Length==hit.Length &&
                n is QualifiedNameSyntax or MemberAccessExpressionSyntax);
            if (exact==null || exact.ContainsDiagnostics || exact.ContainsDirectives) continue;
            if (exact is QualifiedNameSyntax name)
            {
                if (name.Ancestors().OfType<UsingDirectiveSyntax>().FirstOrDefault() is not {Alias:null,Name:{ } imported} ||
                    model.GetSymbolInfo(name).Symbol is not INamespaceSymbol ||
                    model.GetSymbolInfo(imported).Symbol is not INamespaceSymbol) continue;
            }
            else
            {
                if (model.GetSymbolInfo(id).Symbol is not (IParameterSymbol or ILocalSymbol or
                    IFieldSymbol { IsStatic:false } or IPropertySymbol { IsStatic:false })) continue;
                ExpressionSyntax current=(ExpressionSyntax)exact;
                while (current is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
                    model.GetSymbolInfo(access).Symbol is IPropertySymbol {IsStatic:false,Type.TypeKind:not (TypeKind.Error or TypeKind.Dynamic)} property &&
                    property.Locations.Any(l=>l.IsInSource)) current=access.Expression;
                if (current!=id) continue;
            }
            yield return (hit.Index,hit.Length);
        }
    }

    static string HideMembers(string text,IEnumerable<(int Start,int Length)> spans)
    {
        char[]? buffer=null;
        foreach (var (start,length) in spans)
        {
            buffer??=text.ToCharArray();
            for (int i=start;i<start+length;i++) if (buffer[i]=='.') buffer[i]='_';
        }
        return buffer==null ? text : new string(buffer);
    }

    static readonly Regex Review = Pattern("""
        \b(?:fetch|HttpClient|BaseAddress|Refit|Route|HttpGet|HttpPost|GetAsync|PostAsync|href|src|ActionLink|MapGet|MapPost|FROM|JOIN)\b|@page\b|//|<!--|/\*|\$"
        """);

    // Limit exceptions to declarations. Literal values still go through the normal address check.
    static readonly Regex UsingNamespace = new(
        @"^(\s*(?:global\s+)?@?using\s+(?:static\s+)?(?:\w+\s*=\s*)?(?:global::)?)(?:System\.(?:Net|IO)|Microsoft\.AspNetCore\.App|CbAlias\d+\.App)(?=\.|;|\s|$)",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    static readonly Regex FrameworkIdentity = new(
        """(<(?:FrameworkReference|PackageReference|PackageVersion|Reference)\b[^<>]*?\b(?:Include|Update)\s*=\s*["'])(?:Microsoft\.AspNetCore\.App|System\.(?:Net|IO))(?=["'.])""",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    static readonly Regex BuildVersion = new(
        """(<(?<tag>Version|AssemblyVersion|FileVersion|VersionOverride)>\s*)\d+\.\d+\.\d+\.\d+(?=\s*</\k<tag>>)|(<(?:PackageReference|PackageVersion)\b[^<>]*?\sVersion(?:Override)?\s*=\s*["'])\d+\.\d+\.\d+\.\d+(?=["'])""",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    // Decode JSON escapes before checking both property names and string values.
    // Count source lines using UTF-8 offsets without exposing the decoded text.
    static List<(string Text,int Line)> EscapedJson(string text)
    {
        var bytes=Encoding.UTF8.GetBytes(text);
        var reader=new Utf8JsonReader(bytes,new JsonReaderOptions
        {
            AllowTrailingCommas=true, CommentHandling=JsonCommentHandling.Skip
        });
        var tokens=new List<(string,int)>();
        int offset=0, line=1;
        while (reader.Read())
        {
            if (reader.TokenType is not (JsonTokenType.PropertyName or JsonTokenType.String) ||
                !reader.ValueIsEscaped) continue;
            while (offset<reader.TokenStartIndex)
                if (bytes[offset++]=='\n') line++;
            var value=reader.GetString()!;
            tokens.Add((reader.TokenType==JsonTokenType.PropertyName ? value+":" : value,line));
        }
        return tokens;
    }

    // Use decoded Roslyn identifiers and keys. Looking immediately before the
    // literal misses auto-properties, multiline declarations and indexer writes.
    internal static bool HasSensitiveTarget(ExpressionSyntax expression)
    {
        static string? Key(BracketedArgumentListSyntax list) =>
            list.Arguments.Count==1 && list.Arguments[0].Expression is LiteralExpressionSyntax key
                ? key.Token.ValueText : null;
        while (expression.Parent is ParenthesizedExpressionSyntax wrapper) expression=wrapper;
        string? name=expression.Parent switch
        {
            EqualsValueClauseSyntax {Parent:VariableDeclaratorSyntax v} => v.Identifier.ValueText,
            EqualsValueClauseSyntax {Parent:PropertyDeclarationSyntax p} => p.Identifier.ValueText,
            EqualsValueClauseSyntax {Parent:ParameterSyntax p} => p.Identifier.ValueText,
            ArrowExpressionClauseSyntax {Parent:PropertyDeclarationSyntax p} => p.Identifier.ValueText,
            ArgumentSyntax {NameColon: { } label} => label.Name.Identifier.ValueText,
            AssignmentExpressionSyntax a when a.Right==expression => a.Left switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                ElementAccessExpressionSyntax index => Key(index.ArgumentList),
                ImplicitElementAccessSyntax index => Key(index.ArgumentList),
                _ => null
            },
            _ => null
        };
        return name!=null && SensitiveKey(name);
    }

    static bool SensitiveKey(string name) =>
        Sensitive.Matches(name+"=").Any(m=>m.Groups["assignment"].Success);

    // A configuration read can be safe while an earlier write through a
    // constant alias is not. Prove the key independently of the receiver.
    internal static bool SensitiveIndexerWrite(AssignmentExpressionSyntax write,SemanticModel model)
    {
        var arguments=write.Left switch
        {
            ElementAccessExpressionSyntax access => access.ArgumentList,
            ImplicitElementAccessSyntax access => access.ArgumentList,
            _ => null
        };
        return arguments is {Arguments:[var argument]} &&
            model.GetConstantValue(argument.Expression).Value is string key && SensitiveKey(key);
    }

    // Check only the operator that triggered the match. Never exempt an entire line,
    // decoded string, comment, path or configuration entry.
    internal static bool RuntimeAssignment(SemanticModel model,int position,bool strict=false)
    {
        var op=model.SyntaxTree.GetRoot().FindToken(position);
        if (op.SpanStart!=position) return false;
        ExpressionSyntax? value=op.Parent switch
        {
            EqualsValueClauseSyntax initializer => initializer.Value,
            AssignmentExpressionSyntax assignment => assignment.Right,
            BinaryExpressionSyntax comparison when comparison.IsKind(SyntaxKind.EqualsExpression) => comparison.Right,
            NameColonSyntax { Parent: ArgumentSyntax argument } => argument.Expression,
            ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax, Expression: LiteralExpressionSyntax literalValue }
                when literalValue.Token.Text=="\"\"" => literalValue,
            _ => null
        };
        if (value==null || value.ContainsDiagnostics || value.IsMissing) return false;
        if (value is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression)
            && literal.Token.Text=="\"\"") return true;
        if (value.IsKind(SyntaxKind.DefaultLiteralExpression) || value.IsKind(SyntaxKind.NullLiteralExpression)
            || value is DefaultExpressionSyntax) return true;
        if (model.GetConstantValue(value).Value is string constant)
            return constant.Length==0 && value is IdentifierNameSyntax or MemberAccessExpressionSyntax;
        if (CSharpSemantics.RuntimeRead(model,value)) return true;
        if (strict) return false;
        if (value is ObjectCreationExpressionSyntax creation &&
            creation.Type.ToString() is "CancellationTokenSource" or "CancellationToken" &&
            creation.ArgumentList?.Arguments.Count==0 && creation.Initializer==null &&
            model.GetTypeInfo(creation).Type is IErrorTypeSymbol) return true;
        if (value is IdentifierNameSyntax identifier && identifier.Identifier.ValueText is "ct" or "fullName" or "adSoyad") return true;
        if (value is AwaitExpressionSyntax awaited) value=awaited.Expression;
        if (value is ElementAccessExpressionSyntax access &&
            access.Expression is MemberAccessExpressionSyntax member &&
            member.Name.Identifier.ValueText is "Headers" or "Cookies" or "Form" &&
            access.ArgumentList.Arguments.Count==1 &&
            access.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax key &&
            key.Token.ValueText is "Authorization" or "RequestVerificationToken" or "__RequestVerificationToken"
                or "access_token" or "refresh_token" or "Password") return true;
        if (value is not (InvocationExpressionSyntax or MemberAccessExpressionSyntax or IdentifierNameSyntax
            or ConditionalAccessExpressionSyntax)) return false;
        if (value.DescendantNodesAndSelf().Any(n=>n is LiteralExpressionSyntax or InterpolatedStringExpressionSyntax))
            return false;
        return value is not IdentifierNameSyntax id ||
            id.Identifier.ValueText.EndsWith("Token",StringComparison.OrdinalIgnoreCase) ||
            id.Identifier.ValueText.Equals("password",StringComparison.OrdinalIgnoreCase);
    }

    static readonly Regex RazorDefault=Pattern(
        @"\bCancellationToken\s+\w*token\s*=\s*default(?:\s*\(\s*CancellationToken\s*\))?\s*(?=[,);])");

    public static IEnumerable<Finding> Scan(Item file,int number,string[] names) => Scan(file,number,names,null);

    internal static IEnumerable<Finding> Scan(Item file, int number, string[] names,SolutionSymbols? symbols)
    {
        if (file.Decision != "text")
        {
            yield return new(number, 0, file.Decision, file.Decision == "excluded" ? "info" : "block");
            yield break;
        }
        var extension=Path.GetExtension(file.Path).ToLowerInvariant();
        var packageLines=extension is ".csproj" or ".props" or ".targets"
            ? PackageIdentityView.AddressLines(file.Text) : null;
        var shared=new Lazy<SemanticModel?>(()=>symbols?.Bind(file));
        var syntax=new Lazy<SyntaxTree>(()=>shared.Value?.SyntaxTree ?? CSharpSyntaxTree.ParseText(file.Text));
        var razor=new Lazy<RazorRedaction.ScanView>(()=>RazorRedaction.Inspect(file,symbols));
        var semantics=new Lazy<SemanticModel>(()=>shared.Value ?? CSharpSemantics.Bind(syntax.Value));
        int offset=0;
        IEnumerable<Finding> Inspect(string raw, int line, bool sourceLine=false)
        {
            string Decode(string input)
            {
                var text=input;
                for (int pass=0;pass<3;pass++)
                {
                    var decoded = WebUtility.HtmlDecode(Uri.UnescapeDataString(text));
                    if (decoded == text) break;
                    text = decoded;
                }
                return text;
            }
            var text=Decode(raw);
            string? Context(Match match)
            {
                if (!sourceLine || raw!=text) return null;
                if (extension is ".razor" or ".cshtml") return razor.Value.ContextAt(offset+match.Index);
                if (extension!=".cs") return null;
                var token=syntax.Value.GetRoot().FindToken(offset+match.Index);
                if (!token.Span.Contains(offset+match.Index)) return "trivia";
                return string.Join("/",token.Parent?.AncestorsAndSelf().Take(4).Select(n=>n.Kind().ToString()) ?? []);
            }
            if (names.Any(n => ContainsName(text,n))) yield return new(number,line,"dictionary","block");
            foreach (Match hit in Sensitive.Matches(text))
            {
                if (sourceLine && text==raw && hit.Groups["assignment"].Success)
                {
                    int op=hit.Index+hit.Length-1;
                    if ((extension is ".js" or ".ts" or ".razor" or ".cshtml" or ".json") &&
                        SourceRedaction.IsPlaceholder(text,op+1,extension)) continue;
                    if (SourcePatterns.Runtime(text,op,hit.Groups["assignment"].Value,extension)) continue;
                    if (extension==".cs" && RuntimeAssignment(semantics.Value,offset+op)) continue;
                    if (extension is ".razor" or ".cshtml" && razor.Value.RuntimeOperators.Contains(offset+op)) continue;
                    if ((extension is ".razor" or ".cshtml") && text[op]=='=' &&
                        RazorDefault.Matches(text).Any(m=>m.Index<=op && op<m.Index+m.Length)) continue;
                }
                yield return new(number,line,"personal-or-secret","block")
                {
                    SyntaxContext=Context(hit),
                    Shape=line==0 ? "path" : MatchShape.Describe(hit,text,sourceLine && text==raw,offset,
                        extension==".cs" ? syntax : null),
                    Category=hit.Groups["assignment"].Value.ToLowerInvariant() switch
                    {
                        "" when hit.Value.StartsWith("Bearer",StringComparison.OrdinalIgnoreCase) => "bearer",
                        "" when hit.Value.StartsWith("eyJ",StringComparison.OrdinalIgnoreCase) => "jwt",
                        "" when hit.Value.StartsWith("-----",StringComparison.Ordinal) => "key-material",
                        "" when hit.Value.Contains('@') => "email",
                        "" => "personal-number",
                        "server" or "data source" or "connectionstrings" or "connectionstring" => "connection",
                        var key when key.EndsWith("token",StringComparison.Ordinal) => "token-assignment",
                        var key when key.EndsWith("name",StringComparison.Ordinal) || key.EndsWith("soyad",StringComparison.Ordinal) => "name-assignment",
                        _ => "credential-assignment"
                    }
                };
            }
            // A project suffix such as Product.App.csproj is not a network destination.
            var addressInput=sourceLine && packageLines!=null && packageLines[line-1]!=raw
                ? Decode(packageLines[line-1]) : text;
            var addressText = Regex.Replace(addressInput, @"(?<=\w)\.App(?=\.csproj\b)", "_App");
            if (sourceLine)
            {
                // Roslyn distinguishes a framework type/member qualifier from a
                // hostname in a string, comment, or interpolated text. Keep all other
                // literal and decoded-value checks unchanged.
                if (extension==".cs" && text==raw && addressInput==raw && addressText==raw)
                {
                    if (Address.IsMatch(addressText))
                        addressText=HideMembers(addressText,BoundMembers(semantics.Value,raw,offset));
                    addressText=MaskedNamespace.Replace(addressText,m=>
                        CSharpSemantics.MaskedQualifier(semantics.Value,offset+m.Index,m.Length)
                            ? m.Value.Replace('.','_') : m.Value);
                    addressText=Regex.Replace(addressText,@"\bSystem\.(?:Net|IO)\b",m=>
                    {
                        var token=syntax.Value.GetRoot().FindToken(offset+m.Index);
                        if (token.SpanStart!=offset+m.Index || token.ValueText!="System")
                            return m.Value;
                        return token.Parent?.AncestorsAndSelf().Any(n=>
                            n is QualifiedNameSyntax or MemberAccessExpressionSyntax &&
                            n.SpanStart==offset+m.Index && n.Span.End>=offset+m.Index+m.Length)==true
                            ? "Framework" : m.Value;
                    });
                }
                if (extension is ".razor" or ".cshtml" && text==raw && addressInput==raw && addressText==raw)
                {
                    if (Address.IsMatch(addressText))
                        addressText=HideMembers(addressText,razor.Value.Members
                            .Where(m=>m.Start>=offset && m.Start+m.Length<=offset+raw.Length)
                            .Select(m=>(m.Start-offset,m.Length)));
                    addressText=MaskedNamespace.Replace(addressText,m=>
                        razor.Value.Qualifiers.Contains((offset+m.Index,m.Length)) ? m.Value.Replace('.','_') : m.Value);
                    addressText=Regex.Replace(addressText,@"\bSystem\.(?:Net|IO)\b",m=>
                        razor.Value.Qualifiers.Contains((offset+m.Index,m.Length)) ? "Framework" : m.Value);
                }
                if (extension is ".xml" or ".config" or ".csproj" or ".props" or ".targets" or ".razor" or ".cshtml" or ".html")
                    addressText=PublicNamespace.Replace(addressText,"$1Schema$2");
                switch (Path.GetExtension(file.Path).ToLowerInvariant())
                {
                    case ".cs": case ".razor": case ".cshtml":
                        addressText=UsingNamespace.Replace(addressText,"$1Framework");
                        break;
                    case ".csproj": case ".props": case ".targets":
                        addressText=Regex.Replace(addressText,
                            """(\sxmlns\s*=\s*["'])http://schemas.microsoft.com/developer/msbuild/2003(?=["'])""","$1MsBuild");
                        addressText=FrameworkIdentity.Replace(addressText,"$1Framework");
                        addressText=BuildVersion.Replace(addressText,"$1$2Version");
                        break;
                }
            }
            var addressView=Regex.Replace(addressText, @"https?:\/\/[a-z0-9-]+\.invalid(?=[\/\s""']|$)", "local")
                .Replace("Microsoft.NET.Test.Sdk","TestSdk").Replace("Microsoft.NET.Sdk","DotNetSdk");
            foreach (Match address in Address.Matches(addressView))
            {
                var context=line==0 ? "path" : !sourceLine || text!=raw ? "decoded" :
                    text.Contains("<PackageReference",StringComparison.Ordinal) ? "package-line" :
                    text.Contains("<ProjectReference",StringComparison.Ordinal) ? "project-line" :
                    text.Contains("xmlns",StringComparison.Ordinal) ? "namespace-line" : "content";
                var kind=address.Value.Contains("://") ? "url" :
                    address.Value.StartsWith(':') ? "port" :
                    address.Value.Contains('/') || address.Value.Contains('\\') ? "filesystem" :
                    address.Value.All(c=>char.IsDigit(c) || c=='.') ? "ipv4-like" : "hostname";
                if (extension==".cs" && sourceLine && raw==addressView)
                    context=MatchShape.Describe(address,raw,true,offset,syntax);
                yield return new(number,line,"endpoint","block") { Shape=context+"-"+kind, SyntaxContext=raw==addressView ? Context(address) : null };
            }
            if (Review.IsMatch(text)) yield return new(number,line,"context","review");
        }
        foreach (var f in Inspect(file.Path,0)) yield return f;
        int index = 0;
        foreach (var line in file.Text.Split('\n'))
        {
            index++;
            foreach (var f in Inspect(line,index,true)) yield return f;
            offset+=line.Length+1;
        }
        if (extension is ".razor" or ".cshtml" or ".js" or ".ts" or ".json")
        {
            foreach (Match extra in IndirectAssignment.Matches(file.Text))
            {
                // Only a proven operator mapped from valid embedded C# can
                // exempt the indirect match. Raw markup/script remains blocked.
                if (extension is ".razor" or ".cshtml" &&
                    razor.Value.RuntimeOperators.Contains(extra.Index+extra.Length-1)) continue;
                yield return new(number,file.Text.AsSpan(0,extra.Index).Count('\n')+1,"personal-or-secret","block")
                    { Shape="indirect-assignment", Category="credential-assignment" };
            }
        }
        if (file.Path.EndsWith(".json",StringComparison.OrdinalIgnoreCase) && file.Text.Contains('\\'))
        {
            List<(string Text,int Line)>? decoded=null;
            try { decoded=EscapedJson(file.Text); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            if (decoded==null) yield return new(number,0,"invalid-json","block");
            else foreach (var token in decoded)
                foreach (var f in Inspect(token.Text,token.Line)) yield return f;
        }
        if (extension is ".razor" or ".cshtml")
        {
            var lines=Microsoft.CodeAnalysis.Text.SourceText.From(file.Text).Lines;
            foreach (var position in razor.Value.SecretTargets)
                yield return new(number,lines.GetLineFromPosition(position).LineNumber+1,"personal-or-secret","block")
                    { Shape="razor-sensitive-target", Category="credential-assignment" };
            foreach (var (start,value) in razor.Value.Values)
                foreach (var f in Inspect(value,lines.GetLineFromPosition(start).LineNumber+1)) yield return f;
        }
        if (!file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) yield break;
        var tree = syntax.Value;
        var model=semantics.Value;
        foreach (var node in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (node is AssignmentExpressionSyntax write && SensitiveIndexerWrite(write,model) &&
                !RuntimeAssignment(model,write.OperatorToken.SpanStart,true))
                yield return new(number,write.GetLocation().GetLineSpan().StartLinePosition.Line+1,
                    "personal-or-secret","block") { Shape="sensitive-indexer-write", Category="credential-assignment" };
            if (node is IdentifierNameSyntax or MemberAccessExpressionSyntax &&
                HasSensitiveTarget(node) && model.GetConstantValue(node).Value is string { Length:>0 })
                yield return new(number,node.GetLocation().GetLineSpan().StartLinePosition.Line+1,
                    "personal-or-secret","block") { Shape="constant-reference", Category="credential-assignment" };
            if (node is not (LiteralExpressionSyntax or BinaryExpressionSyntax or InterpolatedStringExpressionSyntax)) continue;
            int line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (symbols?.SensitiveConstant(tree,node.Span)==true)
                yield return new(number,line,"personal-or-secret","block") { Shape="sensitive-constant-declaration", Category="credential-assignment" };
            if (HasSensitiveTarget(node) && (node is InterpolatedStringExpressionSyntax ||
                node is LiteralExpressionSyntax literal && !literal.IsKind(SyntaxKind.DefaultLiteralExpression) &&
                    !literal.IsKind(SyntaxKind.NullLiteralExpression) && literal.Token.Text!="\"\"" ||
                node.IsKind(SyntaxKind.AddExpression)))
                yield return new(number,line,"personal-or-secret","block")
                    { Shape="sensitive-target", Category="credential-assignment" };
            if (model.GetConstantValue(node).Value is string value)
            {
                foreach (var f in Inspect(value,line)) yield return f;
            }
            else if (node is InterpolatedStringExpressionSyntax || node.IsKind(SyntaxKind.AddExpression))
                yield return new(number,line,"dynamic","review");
        }
    }
}
