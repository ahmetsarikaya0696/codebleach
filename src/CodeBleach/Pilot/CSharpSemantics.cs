using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;

namespace CodeBleach.Pilot;

// Bind only to assemblies from the tool, never to build targets, generators,
// analyzers or binaries supplied by the project under review.
internal static class CSharpSemantics
{
    static readonly Lazy<CSharpCompilation> Platform = new(() =>
    {
        var assemblies=new[]
        {
            typeof(object).Assembly, System.Reflection.Assembly.Load("System.Runtime"),
            typeof(IServiceProvider).Assembly, typeof(IServiceCollection).Assembly,
            typeof(System.Net.IPAddress).Assembly,typeof(System.Net.Http.HttpClient).Assembly,
            typeof(ConfigurationManager).Assembly,typeof(ConfigurationBinder).Assembly,
            typeof(Microsoft.Extensions.Options.IOptions<>).Assembly,typeof(Enumerable).Assembly,
            typeof(IConfiguration).Assembly,typeof(Uri).Assembly,typeof(JwtSecurityToken).Assembly,typeof(SecurityToken).Assembly,typeof(System.Security.Claims.Claim).Assembly,
            System.Reflection.Assembly.Load("System.Collections")
        };
        return CSharpCompilation.Create("Local",references:assemblies.Distinct()
            .Select(assembly=>MetadataReference.CreateFromFile(assembly.Location)));
    });

    internal static CSharpCompilation CreateCompilation(IEnumerable<SyntaxTree> trees) =>
        Platform.Value.AddSyntaxTrees(trees);

    internal static SemanticModel Bind(SyntaxTree tree) =>
        Platform.Value.AddSyntaxTrees(tree).GetSemanticModel(tree);

    internal static bool PlatformType<T>(ITypeSymbol? symbol) => PlatformType(symbol,typeof(T));
    static bool PlatformType(ITypeSymbol? symbol,Type expected) =>
        symbol is { TypeKind: not TypeKind.Error } && symbol.Locations.Any(l=>l.IsInMetadata) &&
        symbol.ContainingAssembly?.Identity.Name==expected.Assembly.GetName().Name &&
        symbol.ToDisplayString()==expected.FullName;

    static bool Key(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax key &&
        key.Token.ValueText is "AccessToken" or "RefreshToken" or "ApiKey" or "ClientSecret"
            or "Jwt:Secret" or "Jwt:Key" or "Jwt:AccessToken" or "Password"
            or "Jwt:SigningKey";

    static bool ConfigurationSource(SemanticModel model,ExpressionSyntax receiver)
    {
        if (receiver is InvocationExpressionSyntax call)
        {
            if (call.Expression is not MemberAccessExpressionSyntax access ||
                call.ArgumentList.Arguments.Count!=0 ||
                model.GetSymbolInfo(call).Symbol is not IMethodSymbol { Name:"GetRequiredService" } method ||
                !PlatformType(method.ContainingType,typeof(ServiceProviderServiceExtensions))) return false;
            receiver=access.Expression;
        }
        while (receiver is MemberAccessExpressionSyntax member) receiver=member.Expression;
        return receiver is IdentifierNameSyntax or ThisExpressionSyntax;
    }

    // Only the exact RHS is classified here. Literal values, comments, paths and
    // names remain visible to the independent scans and the final Gitleaks audit.
    internal static bool RuntimeRead(SemanticModel model,ExpressionSyntax expression)
    {
        // Preserve null-forgiving and parenthesized reads without accepting
        // arbitrary fallback values, e.g. configuration["Password"] ?? "secret".
        while (true)
        {
            if (expression is ParenthesizedExpressionSyntax p) expression=p.Expression;
            else if (expression is PostfixUnaryExpressionSyntax postfix &&
                postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)) expression=postfix.Operand;
            else break;
        }
        if (expression is IdentifierNameSyntax or ElementAccessExpressionSyntax or BinaryExpressionSyntax &&
            RuntimeFlow.Configuration(model,expression)) return true;

        if (expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText:"Value", Expression:InvocationExpressionSyntax section } &&
            section.Expression is MemberAccessExpressionSyntax receiver &&
            section.ArgumentList.Arguments.Count==1 && Key(section.ArgumentList.Arguments[0].Expression) &&
            model.GetSymbolInfo(section).Symbol is IMethodSymbol { Name:"GetSection" } getSection &&
            PlatformType<IConfiguration>(getSection.ContainingType) &&
            ConfigurationSource(model,receiver.Expression) &&
            model.GetSymbolInfo(expression).Symbol is IPropertySymbol property &&
            PlatformType<IConfigurationSection>(property.ContainingType)) return true;

        if (expression is ElementAccessExpressionSyntax access &&
            access.ArgumentList.Arguments.Count==1 &&
            Key(access.ArgumentList.Arguments[0].Expression) &&
            model.GetSymbolInfo(access).Symbol is IPropertySymbol { IsIndexer:true } indexer &&
            PlatformType<IConfiguration>(indexer.ContainingType) && ConfigurationSource(model,access.Expression))
            return true;

        if (expression is InvocationExpressionSyntax call &&
            call.ArgumentList.Arguments.Count==1 &&
            call.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax variable &&
            variable.Token.ValueText is "ACCESS_TOKEN" or "REFRESH_TOKEN" or "API_KEY"
                or "CLIENT_SECRET" or "JWT_SECRET" or "DB_PASSWORD" &&
            model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name:"GetEnvironmentVariable" } method &&
            PlatformType(method.ContainingType,typeof(Environment)))
            return true;

        // The tool ships trusted JWT metadata. A value derived through a bound
        // token constructor is allowed only with runtime arguments. Never accept
        // a hard-coded compact token, issuer, secret or user-defined lookalike.
        bool RuntimeArgument(ExpressionSyntax arg) =>
            arg is IdentifierNameSyntax or MemberAccessExpressionSyntax &&
            model.GetSymbolInfo(arg).Symbol is ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol &&
            !model.GetConstantValue(arg).HasValue;
        if (expression is BaseObjectCreationExpressionSyntax {Initializer:null,ArgumentList:{ } jwtArgs} &&
            model.GetSymbolInfo(expression).Symbol is IMethodSymbol {MethodKind:MethodKind.Constructor} jwtConstructor &&
            PlatformType<JwtSecurityToken>(jwtConstructor.ContainingType) &&
            jwtArgs.Arguments.All(arg=>RuntimeArgument(arg.Expression) ||
                arg.Expression is LiteralExpressionSyntax literal && literal.Token.Text=="\"\"" &&
                    RuntimeFlow.JwtLiteral(model,literal) ||
                RuntimeFlow.Timestamp(model,arg.Expression))) return true;
        if (expression is InvocationExpressionSyntax jwtCall &&
            model.GetSymbolInfo(jwtCall).Symbol is IMethodSymbol jwtMethod &&
            PlatformType<JwtSecurityTokenHandler>(jwtMethod.ContainingType) &&
            jwtMethod.Name is "CreateToken" or "CreateJwtSecurityToken" or "WriteToken" &&
            jwtCall.ArgumentList.Arguments.Count>0 &&
            jwtCall.ArgumentList.Arguments.All(arg=>RuntimeArgument(arg.Expression))) return true;

        if (expression is not (IdentifierNameSyntax or BaseObjectCreationExpressionSyntax)) return false;
        var type=model.GetTypeInfo(expression).Type;
        if (!PlatformType<CancellationToken>(type) && !PlatformType<CancellationTokenSource>(type))
            return false;
        if (expression is IdentifierNameSyntax)
            return model.GetSymbolInfo(expression).Symbol is IParameterSymbol or ILocalSymbol or IFieldSymbol;
        return expression is BaseObjectCreationExpressionSyntax { Initializer:null,ArgumentList:{ } args } &&
            (args.Arguments.Count==0 || PlatformType<CancellationToken>(type) && args.Arguments.Count==1 &&
                args.Arguments[0].Expression.Kind() is SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression) &&
            model.GetSymbolInfo(expression).Symbol is IMethodSymbol { MethodKind:MethodKind.Constructor };
    }

    // CbAlias000001.App is a generated name which may look like a host.
    // Verify its exact syntax span and binding. An unresolved type can occur
    // in a different project: only trust a bound DI registration in that case.
    internal static bool MaskedQualifier(SemanticModel model,int start,int length)
    {
        var token=model.SyntaxTree.GetRoot().FindToken(start);
        if (token.SpanStart!=start || !token.IsKind(SyntaxKind.IdentifierToken)) return false;
        var qualifier=token.Parent?.AncestorsAndSelf().FirstOrDefault(q=>
            q is QualifiedNameSyntax or MemberAccessExpressionSyntax &&
            q.SpanStart==start && q.Span.Length==length);
        if (qualifier==null || qualifier.ContainsDiagnostics) return false;
        if (model.GetSymbolInfo(qualifier).Symbol is INamespaceSymbol or INamedTypeSymbol { TypeKind:not TypeKind.Error })
            return true;
        // A namespace declaration is code even when it has no references yet.
        // The caller restricts this exception to the generated alias prefix.
        if (qualifier.AncestorsAndSelf().Any(n=>n.Parent is BaseNamespaceDeclarationSyntax ns && ns.Name==n))
            return true;
        var argumentList=qualifier.Ancestors().OfType<TypeArgumentListSyntax>().FirstOrDefault();
        if (argumentList?.Parent is not GenericNameSyntax { Parent: MemberAccessExpressionSyntax
            { Parent: InvocationExpressionSyntax call } }) return false;
        if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return false;
        return method.Name is "AddScoped" or "AddSingleton" or "AddTransient" &&
            PlatformType(method.ContainingType,typeof(ServiceCollectionServiceExtensions));
    }
}
