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

    internal static ExpressionSlot[] Collect(SemanticModel model,SyntaxNode root,CancellationToken ct)
    {
        if (root.ContainsDiagnostics || root.ContainsDirectives || root.ContainsSkippedText ||
            root.ToFullString().Contains(Tag,StringComparison.Ordinal)) return [];
        var slots=new List<ExpressionSlot>();
        foreach (var node in root.DescendantNodes().OfType<ExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (node is not (InvocationExpressionSyntax or ElementAccessExpressionSyntax or
                BaseObjectCreationExpressionSyntax or ConditionalExpressionSyntax or BinaryExpressionSyntax) ||
                !Scanner.HasSensitiveTarget(node) || node.Ancestors().Any(a=>a is InterpolationSyntax or ArgumentSyntax) ||
                slots.Count>0 && node.SpanStart<slots[^1].Start+slots[^1].Length ||
                node.DescendantTrivia().Any(t=>!t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia)) ||
                CSharpSemantics.RuntimeRead(model,node)) continue;
            var type=model.GetTypeInfo(node,ct).Type;
            string? name=null;
            if (node is BaseObjectCreationExpressionSyntax {Initializer:null} &&
                CSharpSemantics.PlatformType<JwtSecurityToken>(type) &&
                model.GetSymbolInfo(node,ct).Symbol is IMethodSymbol {MethodKind:MethodKind.Constructor})
                name="global::System.IdentityModel.Tokens.Jwt.JwtSecurityToken";
            if (type?.SpecialType==SpecialType.System_String && node switch
                {
                    ElementAccessExpressionSyntax index=>model.GetSymbolInfo(index,ct).Symbol is IPropertySymbol p &&
                        CSharpSemantics.PlatformType<IConfiguration>(p.ContainingType),
                    InvocationExpressionSyntax call=>model.GetSymbolInfo(call,ct).Symbol is IMethodSymbol {IsVirtual:false,IsAbstract:false} m &&
                        m.DeclaringSyntaxReferences.Length==1,
                    ConditionalExpressionSyntax or BinaryExpressionSyntax=>node.DescendantNodesAndSelf()
                        .OfType<ElementAccessExpressionSyntax>().Any(i=>model.GetSymbolInfo(i,ct).Symbol is IPropertySymbol prop &&
                            CSharpSemantics.PlatformType<IConfiguration>(prop.ContainingType)),
                    _=>false
                }) name="string";
            if (name==null || slots.Count>=512) continue;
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

    internal static byte[] Restore(byte[] original,byte[] masked,byte[] incoming,ExpressionSlot[] slots,string path)
    {
        var plain=Utf8.GetString(original);
        var baseline=Utf8.GetString(masked);
        var returned=Utf8.GetString(incoming);
        int bom=plain.StartsWith('\uFEFF') ? 1 : 0;
        if (slots.Length is 0 or >512 || baseline.Split(Tag).Length!=slots.Length+1 ||
            returned.Split(Tag).Length!=slots.Length+1) throw Inventory.Failure("EXPRESSION_MARKER_COUNT",path);
        var left=CSharpSyntaxTree.ParseText(baseline).GetRoot();
        var right=CSharpSyntaxTree.ParseText(returned).GetRoot();
        if (right.ContainsDiagnostics || right.ContainsDirectives || right.ContainsSkippedText)
            throw Inventory.Failure("EXPRESSION_INVALID_SYNTAX",path);
        int last=-1;
        var changes=new List<TextChange>();
        foreach (var slot in slots)
        {
            int at=returned.IndexOf(slot.Marker,StringComparison.Ordinal);
            if (at<=last || !baseline.Contains(slot.Marker,StringComparison.Ordinal) ||
                returned.LastIndexOf(slot.Marker,StringComparison.Ordinal)!=at)
                throw Inventory.Failure("EXPRESSION_MARKER_CONFLICT",path);
            if (!Context(left,baseline.IndexOf(slot.Marker,StringComparison.Ordinal),path)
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
