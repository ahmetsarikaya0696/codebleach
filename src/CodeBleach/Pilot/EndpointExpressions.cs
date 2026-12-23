using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeBleach.Pilot;

// Replace complete values. Never remove only the host of a composite expression,
// which could leave its path, query or user information in the returned copy.
internal static class EndpointExpressions
{
    internal const string Placeholder="\"https://redacted.invalid/\"";

    internal static string StandIn(string value)
    {
        if (value.StartsWith('/') || value.StartsWith(@"\\") ||
            value.Length>2 && char.IsLetter(value[0]) && value[1]==':') return "\"./REDACTED_PATH\"";
        if (value.StartsWith(':') && value[1..].All(char.IsAsciiDigit)) return "\":0\"";
        if (value.Count(c=>c=='.')==3 && value.All(c=>char.IsAsciiDigit(c) || c=='.'))
            return "\"[::]\"";
        if (value.Contains('.') && value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
            return "\"redacted.invalid\"";
        return Placeholder;
    }

    internal static bool IsAddress(string text) =>
        Scanner.Scan(new("literal.txt","text",text),0,[]).Any(f=>f.Rule=="endpoint");

    // Repeated literals share one tree and one decision for the whole collection.
    // Weak keys avoid retaining source or compiler state after the review.
    sealed record CollectionProof(bool Allowed);
    static readonly ConditionalWeakTable<ExpressionSyntax,CollectionProof> Collections=new();
    static readonly ConditionalWeakTable<SemanticModel,ConditionalWeakTable<ExpressionSyntax,CollectionProof>> ProjectCollections=new();
    static readonly ConditionalWeakTable<SyntaxTree,SemanticModel> Models=new();
    static SemanticModel Bound(SyntaxTree tree,SemanticModel? projectModel) =>
        projectModel ?? Models.GetValue(tree,CSharpSemantics.Bind);

    // A host passed to a composer may be just the first part of a URL.
    // Do not hide evidence of that endpoint from the final scanner.
    static bool CompleteUriArgument(ArgumentSyntax argument,BaseArgumentListSyntax args,SemanticModel? projectModel)
    {
        if (args.Parent is not BaseObjectCreationExpressionSyntax creation ||
            args.Arguments.Count!=2 || args.Arguments[0]!=argument ||
            args.Arguments.Any(a=>a.NameColon!=null)) return false;
        var model=Bound(creation.SyntaxTree,projectModel);
        return model.GetSymbolInfo(creation).Symbol is IMethodSymbol {MethodKind:MethodKind.Constructor} ctor &&
            CSharpSemantics.PlatformType<Uri>(ctor.ContainingType) &&
            model.GetSymbolInfo(args.Arguments[1].Expression).Symbol is IFieldSymbol kind &&
            CSharpSemantics.PlatformType<UriKind>(kind.ContainingType) &&
            kind.Name is "Absolute" or "RelativeOrAbsolute";
    }

    static bool TrustedStrings(ITypeSymbol? type,Type definition) =>
        type is INamedTypeSymbol { TypeKind:not TypeKind.Error, TypeArguments:[{SpecialType:SpecialType.System_String}] } named &&
        named.Locations.Any(l=>l.IsInMetadata) &&
        named.ContainingAssembly.Identity.Name==definition.Assembly.GetName().Name &&
        named.MetadataName==definition.Name && named.ContainingNamespace.ToDisplayString()==definition.Namespace;

    // Collection expressions can invoke a user-defined builder or a hidden Add.
    // Require the target itself to be a known string collection, never just a base class.
    static bool TrustedCollectionTarget(ITypeSymbol? type) =>
        type is IArrayTypeSymbol { IsSZArray:true, ElementType.SpecialType:SpecialType.System_String } ||
        TrustedStrings(type,typeof(List<>)) || TrustedStrings(type,typeof(HashSet<>)) ||
        TrustedStrings(type,typeof(IEnumerable<>)) || TrustedStrings(type,typeof(ICollection<>)) ||
        TrustedStrings(type,typeof(IList<>)) || TrustedStrings(type,typeof(IReadOnlyCollection<>)) ||
        TrustedStrings(type,typeof(IReadOnlyList<>));

    static bool IndependentMethodArgument(ArgumentSyntax argument,BaseArgumentListSyntax args,SemanticModel? projectModel)
    {
        if (args.Parent is not InvocationExpressionSyntax call || call.ContainsDiagnostics ||
            argument.Expression is not LiteralExpressionSyntax literal ||
            !literal.IsKind(SyntaxKind.StringLiteralExpression) || !IsAddress(literal.Token.ValueText)) return false;
        var model=Bound(call.SyntaxTree,projectModel);
        if (model.GetOperation(argument) is not IArgumentOperation
            { Parameter: { Type.SpecialType:SpecialType.System_String } parameter, Parent:IInvocationOperation invocation })
            return false;
        var method=invocation.TargetMethod;
        if (method.ContainingType.SpecialType==SpecialType.System_String)
            return method.Name is "Equals" or "Compare" or "CompareOrdinal" or "StartsWith" or "EndsWith"
                or "Contains" or "IndexOf" or "LastIndexOf";
        if (TrustedStrings(method.ContainingType,typeof(List<>)))
            return method.Name is "Insert" or "IndexOf" or "LastIndexOf";
        if (CSharpSemantics.PlatformType<System.Net.IPAddress>(method.ContainingType))
            return parameter.Ordinal==0 && method.Name=="TryParse";
        // A relative URI plus a base URI is a composition, even in TryCreate.
        return CSharpSemantics.PlatformType<Uri>(method.ContainingType) &&
            method.Name=="TryCreate" && parameter.Ordinal==0 && method.Parameters.Length==3 &&
            CSharpSemantics.PlatformType<UriKind>(method.Parameters[1].Type) &&
            invocation.Arguments.Any(a=>a.Parameter?.Ordinal==1 &&
                a.Value is IFieldReferenceOperation { Field.Name:"Absolute" or "RelativeOrAbsolute" } kind &&
                CSharpSemantics.PlatformType<UriKind>(kind.Field.ContainingType));
    }

    internal static bool IndependentComparison(LiteralExpressionSyntax literal) =>
        literal.Parent is BinaryExpressionSyntax comparison &&
        comparison.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression &&
        IsAddress(literal.Token.ValueText) &&
        !comparison.Ancestors().Any(n=>n is InterpolationSyntax || n.IsKind(SyntaxKind.AddExpression));

    static bool CollectionSink(ExpressionSyntax collection,SemanticModel? projectModel)
    {
        if (collection.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax or PropertyDeclarationSyntax })
            return true;
        if (collection.Parent is AssignmentExpressionSyntax assignment && assignment.Right==collection &&
            assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
            assignment.Left is IdentifierNameSyntax or MemberAccessExpressionSyntax)
            return assignment.Parent is ExpressionStatementSyntax ||
                assignment.Parent is LambdaExpressionSyntax lambda &&
                    Bound(lambda.SyntaxTree,projectModel).GetOperation(lambda) is IAnonymousFunctionOperation {Symbol.ReturnsVoid:true} ||
                assignment.Parent is InitializerExpressionSyntax init && init.IsKind(SyntaxKind.ObjectInitializerExpression) &&
                init.Parent is BaseObjectCreationExpressionSyntax {Parent:EqualsValueClauseSyntax};
        if (collection.Parent is not ArgumentSyntax arg || arg.Parent?.Parent is not InvocationExpressionSyntax call ||
            call.ContainsDiagnostics || Bound(call.SyntaxTree,projectModel).GetOperation(arg) is not IArgumentOperation
                { Parameter:{ } parameter,Parent:IInvocationOperation invocation }) return false;
        var method=invocation.TargetMethod;
        if (TrustedStrings(method.ContainingType,typeof(List<>)))
            return method.Name=="AddRange" && parameter.Ordinal==0 || method.Name=="InsertRange" && parameter.Ordinal==1;
        return TrustedStrings(method.ContainingType,typeof(HashSet<>)) && parameter.Ordinal==0 &&
            method.Name is "UnionWith" or "IntersectWith" or "ExceptWith" or "SetEquals";
    }

    static bool AddressLiteral(ExpressionSyntax value) =>
        value is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) &&
        IsAddress(literal.Token.ValueText);

    // Require every item to be a complete address. In particular, reject spreads,
    // mixed strings, constructor arguments and collections fed into composers.
    static bool IndependentCollection(ExpressionSyntax group,SemanticModel? projectModel)
    {
        if (group.ContainsDiagnostics || group.ContainsDirectives || group.ContainsSkippedText) return false;
        if (group is CollectionExpressionSyntax modern)
            return modern.Elements.Count<=4096 && CollectionSink(modern,projectModel) &&
                TrustedCollectionTarget(Bound(modern.SyntaxTree,projectModel).GetTypeInfo(modern).ConvertedType) &&
                modern.Elements.All(e=>e is ExpressionElementSyntax item && AddressLiteral(item.Expression));
        if (group is not InitializerExpressionSyntax init || init.Expressions.Count>4096) return false;
        if (init.IsKind(SyntaxKind.ArrayInitializerExpression))
        {
            var array=init.Parent is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax
                ? (ExpressionSyntax)init.Parent : init;
            return CollectionSink(array,projectModel) && init.Expressions.All(AddressLiteral);
        }
        if (!init.IsKind(SyntaxKind.CollectionInitializerExpression) ||
            init.Parent is not BaseObjectCreationExpressionSyntax creation ||
            creation.ArgumentList is {Arguments.Count:>0} || !CollectionSink(creation,projectModel) ||
            !init.Expressions.All(AddressLiteral)) return false;
        var type=Bound(creation.SyntaxTree,projectModel).GetTypeInfo(creation).Type;
        return TrustedStrings(type,typeof(List<>)) || TrustedStrings(type,typeof(HashSet<>));
    }

    internal static bool CanReplace(ExpressionSyntax value,SemanticModel? projectModel=null)
    {
        if (projectModel!=null && projectModel.SyntaxTree!=value.SyntaxTree) return false;
        if (value is LiteralExpressionSyntax)
        {
            var group=value.Parent switch
            {
                ExpressionElementSyntax {Parent:CollectionExpressionSyntax modern} => (ExpressionSyntax)modern,
                InitializerExpressionSyntax init when !init.IsKind(SyntaxKind.ObjectInitializerExpression) => init,
                _ => null
            };
            if (group!=null)
            {
                // One tree can be bound under different imports in different projects.
                var cache=projectModel==null ? Collections :
                    ProjectCollections.GetValue(projectModel,static _=>new());
                return cache.GetValue(group,g=>new(IndependentCollection(g,projectModel))).Allowed;
            }
        }
        foreach (var parent in value.Ancestors())
        {
            if (parent is StatementSyntax or AnonymousFunctionExpressionSyntax) break;
            if (parent is ArgumentSyntax { Parent:BaseArgumentListSyntax args } argument && args.Arguments.Count!=1 &&
                !CompleteUriArgument(argument,args,projectModel) && !IndependentMethodArgument(argument,args,projectModel) ||
                parent is InitializerExpressionSyntax init && !init.IsKind(SyntaxKind.ObjectInitializerExpression) ||
                parent is CollectionExpressionSyntax) return false;
        }
        return true;
    }

    internal static bool HasEndpoint(InterpolatedStringExpressionSyntax value) =>
        value.Contents.OfType<InterpolatedStringTextSyntax>().Any(x=>IsAddress(x.TextToken.ValueText));

    internal static void AddConstantUrls(SyntaxNode root,List<TextChange> edits,CancellationToken ct,SemanticModel? projectModel=null)
    {
        SemanticModel? model=null;
        foreach (var sum in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            ct.ThrowIfCancellationRequested();
            if (!sum.IsKind(SyntaxKind.AddExpression) || sum.ContainsDiagnostics || !CanReplace(sum,projectModel) ||
                sum.Ancestors().Any(a=>a is BinaryExpressionSyntax or InterpolatedStringExpressionSyntax) ||
                sum.ContainsDirectives || sum.DescendantTokens().Any(t=>t.Kind() is not
                    (SyntaxKind.StringLiteralToken or SyntaxKind.PlusToken or SyntaxKind.OpenParenToken or SyntaxKind.CloseParenToken)))
                continue;
            model??=Bound(root.SyntaxTree,projectModel);
            if (model.GetConstantValue(sum,ct).Value is string value && IsAddress(value))
                edits.Add(new(sum.Span,Scanner.HasSensitiveTarget(sum) ? "\"\"" : Placeholder));
        }
    }
}
