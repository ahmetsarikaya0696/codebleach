using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Text;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.Extensions.Configuration;

namespace CodeBleach.Pilot;

// Offsets refer to private original UTF-16 source, without its optional BOM.
// The public ordinal is meaningful only inside a verified snapshot.
public sealed record ExpressionSlot(int Start,int Length,string Marker);

internal static class ExpressionIsolation
{
    const string Tag="/*CB26_";
    static readonly UTF8Encoding Utf8=new(false,true);

    // Roslyn stores optional #region captions as skipped tokens. They are
    // accepted only inside a sealed region directive, never in active code.
    internal static bool InvalidSyntax(SyntaxNode root) =>
        root.ContainsDiagnostics || root.ContainsSkippedText &&
            root.DescendantTrivia(descendIntoTrivia:true).Any(t=>t.IsKind(SyntaxKind.SkippedTokensTrivia) &&
                t.Token.Parent is not (RegionDirectiveTriviaSyntax or EndRegionDirectiveTriviaSyntax));

    internal static bool SafeDirectives(SyntaxNode root) =>
        !root.ContainsDirectives || root.DescendantTrivia().Where(t=>t.IsDirective).All(t=>
            t.Kind() is SyntaxKind.NullableDirectiveTrivia or SyntaxKind.RegionDirectiveTrivia or SyntaxKind.EndRegionDirectiveTrivia);

    static bool ConfigurationRead(SemanticModel model,ExpressionSyntax expression)
    {
        if (expression is ElementAccessExpressionSyntax &&
            model.GetSymbolInfo(expression).Symbol is IPropertySymbol {IsIndexer:true} index)
            return CSharpSemantics.PlatformType<IConfiguration>(index.ContainingType) ||
                CSharpSemantics.PlatformType<ConfigurationManager>(index.ContainingType);
        if (expression is InvocationExpressionSyntax &&
            model.GetSymbolInfo(expression).Symbol is IMethodSymbol {Name:"GetValue", ReturnType.SpecialType:SpecialType.System_String} method)
            return method.ContainingType.Locations.Any(l=>l.IsInMetadata) &&
                method.ContainingAssembly.Identity.Name==typeof(ConfigurationBinder).Assembly.GetName().Name &&
                method.ContainingType.ToDisplayString()==typeof(ConfigurationBinder).FullName;
        return expression is MemberAccessExpressionSyntax &&
            model.GetSymbolInfo(expression).Symbol is IPropertySymbol {Name:"Value"} property &&
            CSharpSemantics.PlatformType<IConfigurationSection>(property.ContainingType);
    }

    static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (true)
        {
            if (expression is ParenthesizedExpressionSyntax p) expression=p.Expression;
            else if (expression is PostfixUnaryExpressionSyntax postfix &&
                postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)) expression=postfix.Operand;
            else return expression;
        }
    }

    internal static ExpressionSlot[] Collect(SemanticModel model,SyntaxNode root,CancellationToken ct,
        Dictionary<string,int>? decisions=null)
    {
        void Count(string reason)
        {
            if (decisions!=null) decisions[reason]=decisions.GetValueOrDefault(reason)+1;
        }
        string? stop=InvalidSyntax(root) ? "syntax-errors" :
            !SafeDirectives(root) ? "unsupported-directive" :
            root.ToFullString().Contains(Tag,StringComparison.Ordinal) ? "reserved-marker" : null;
        if (stop!=null) { Count(stop); return []; }
        var slots=new List<ExpressionSlot>();
        foreach (var node in root.DescendantNodes().OfType<ExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (node.Parent is ParenthesizedExpressionSyntax || !Scanner.HasSensitiveTarget(node) ||
                slots.Count>0 && node.SpanStart<slots[^1].Start+slots[^1].Length) continue;
            if (node is LiteralExpressionSyntax or InterpolatedStringExpressionSyntax) { Count("literal"); continue; }
            if (node.Ancestors().Any(a=>a is InterpolationSyntax or ArgumentSyntax) ||
                node.ContainsDirectives || node.DescendantTrivia().Any(t=>t.Kind() is not
                    (SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia or
                     SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia)))
            { Count("unsupported-context"); continue; }
            if (CSharpSemantics.RuntimeRead(model,node)) { Count("runtime-read"); continue; }
            var value=Unwrap(node);
            var type=model.GetTypeInfo(value,ct).Type;
            string? name=null;
            if (value is BaseObjectCreationExpressionSyntax {Initializer:null} &&
                CSharpSemantics.PlatformType<JwtSecurityToken>(type) &&
                model.GetSymbolInfo(value,ct).Symbol is IMethodSymbol {MethodKind:MethodKind.Constructor} ctor &&
                CSharpSemantics.PlatformType<JwtSecurityToken>(ctor.ContainingType))
                name="global::System.IdentityModel.Tokens.Jwt.JwtSecurityToken";
            if (type?.SpecialType==SpecialType.System_String &&
                (ConfigurationRead(model,value) ||
                 value is InvocationExpressionSyntax call &&
                    model.GetSymbolInfo(call,ct).Symbol is IMethodSymbol {IsVirtual:false,IsAbstract:false} m &&
                    m.DeclaringSyntaxReferences.Length==1 ||
                 value is ConditionalExpressionSyntax or BinaryExpressionSyntax &&
                    value.DescendantNodes().OfType<ExpressionSyntax>().Any(e=>ConfigurationRead(model,e))))
                name="string";
            if (name==null)
            {
                Count(value switch
                {
                    BaseObjectCreationExpressionSyntax => "unverified-constructor",
                    ElementAccessExpressionSyntax => "unverified-indexer",
                    _ when type==null || type.TypeKind is TypeKind.Error or TypeKind.Dynamic => "unresolved-type",
                    _ => "unsupported-expression"
                });
                continue;
            }
            if (slots.Count>=512) { Count("slot-limit"); continue; }
            Count("isolated");
            slots.Add(new(node.SpanStart,node.Span.Length,$"default({name}){Tag}{slots.Count:D4}*/"));
        }
        return slots.ToArray();
    }

    // An unchanged line alone cannot prove the enclosing method still owns
    // the slot. Reject disabled code, copied comments and moved declarations.
    static string[] Context(SyntaxNode root,int at,string path)
    {
        var token=root.FindToken(at);
        if (token.SpanStart!=at || token.Parent is not DefaultExpressionSyntax expression ||
            !Scanner.HasSensitiveTarget(expression))
            throw Inventory.Failure("EXPRESSION_CONTEXT_CHANGED",path);
        return expression.Ancestors().Select(a=>a switch
        {
            BaseNamespaceDeclarationSyntax ns=>ns.Name.ToString(),
            TypeDeclarationSyntax type=>type.Identifier.Text,
            MethodDeclarationSyntax method=>method.Identifier.Text+method.ParameterList,
            LocalFunctionStatementSyntax function=>function.Identifier.Text+function.ParameterList,
            ConstructorDeclarationSyntax ctor=>ctor.Identifier.Text+ctor.ParameterList,
            VariableDeclaratorSyntax variable=>variable.Identifier.Text,
            AssignmentExpressionSyntax assignment=>assignment.Left.ToString(),
            PropertyDeclarationSyntax property=>property.Identifier.Text,
            _=>a.Kind().ToString()
        }).ToArray();
    }

    internal static byte[] Restore(byte[] original,byte[] masked,byte[] incoming,ExpressionSlot[] slots,string path,bool allowRegions=true)
    {
        var plain=Utf8.GetString(original);
        var baseline=Utf8.GetString(masked);
        var returned=Utf8.GetString(incoming);
        int bom=plain.StartsWith('\uFEFF') ? 1 : 0;
        if (slots.Length is 0 or >512 || baseline.Split(Tag).Length!=slots.Length+1 ||
            returned.Split(Tag).Length!=slots.Length+1) throw Inventory.Failure("EXPRESSION_MARKER_COUNT",path);
        var left=CSharpSyntaxTree.ParseText(baseline).GetRoot();
        var right=CSharpSyntaxTree.ParseText(returned).GetRoot();
        var leftDirectives=left.DescendantTrivia().Where(t=>t.IsDirective).ToArray();
        var rightDirectives=right.DescendantTrivia().Where(t=>t.IsDirective).ToArray();
        if (InvalidSyntax(left) || InvalidSyntax(right) ||
            !allowRegions && (left.ContainsDirectives || right.ContainsDirectives) ||
            !SafeDirectives(left) || !SafeDirectives(right) ||
            !leftDirectives.Select(t=>t.ToFullString()).SequenceEqual(rightDirectives.Select(t=>t.ToFullString())))
            throw Inventory.Failure("EXPRESSION_INVALID_SYNTAX",path);
        int last=-1;
        var changes=new List<TextChange>();
        foreach (var slot in slots)
        {
            int at=returned.IndexOf(slot.Marker,StringComparison.Ordinal);
            if (at<=last || !baseline.Contains(slot.Marker,StringComparison.Ordinal) ||
                returned.LastIndexOf(slot.Marker,StringComparison.Ordinal)!=at)
                throw Inventory.Failure("EXPRESSION_MARKER_CONFLICT",path);
            int before=baseline.IndexOf(slot.Marker,StringComparison.Ordinal);
            if (leftDirectives.Count(t=>t.SpanStart<before)!=rightDirectives.Count(t=>t.SpanStart<at) ||
                !Context(left,before,path)
                .SequenceEqual(Context(right,at,path))) throw Inventory.Failure("EXPRESSION_CONTEXT_CHANGED",path);
            last=at;
            changes.Add(new(new(slot.Start+bom,slot.Length),slot.Marker));
        }
        var normalized=Utf8.GetBytes(SourceText.From(plain).WithChanges(changes).ToString());
        if (!ProtectedValues.TryMerge(normalized,masked,incoming,out var merged,true,true))
            return SnapshotMerge.Merge(original,masked,incoming,path,true,false);
        var text=Utf8.GetString(merged);
        var restore=slots.Select(s=>new TextChange(new(text.IndexOf(s.Marker,StringComparison.Ordinal),s.Marker.Length),
            plain.Substring(s.Start+bom,s.Length)));
        return Utf8.GetBytes(SourceText.From(text).WithChanges(restore).ToString());
    }
}
