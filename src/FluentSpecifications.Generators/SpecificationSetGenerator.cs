using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FluentSpecifications.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class SpecificationSetGenerator : IIncrementalGenerator
{
    /// <summary>The ID of the diagnostic that reports a rule ID declared by more than one catalog.</summary>
    public const string ReusedRuleIdDiagnosticId = "FSPEC008";

    /// <summary>The page that explains every generator diagnostic and how to fix it.</summary>
    public const string DiagnosticHelpLink =
        "https://fluent-specifications.danmarshall.dev/docs/reference/#generator-diagnostics";

    private const string GenerateSearchSetting = "GenerateSearch = true";

    private const string SpecificationSetAttribute =
        "FluentSpecifications.SpecificationSetAttribute`1";

    private const string ExposeAttribute = "FluentSpecifications.ExposeAttribute";

    private const string RuleIdsClassName = "Ids";

    private const string SpecFactoryType = "FluentSpecifications.Spec";

    private const string SpecType = "FluentSpecifications.Spec<T>";

    private const string DefineRuleMethod = "For";

    private const string NameRuleMethod = "Named";

    private const string RuleIdParameter = "id";

    private static readonly SymbolDisplayFormat FullyQualifiedNullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly DiagnosticDescriptor InvalidCatalog = new(
        id: "FSPEC001",
        title: "Invalid specification catalog",
        messageFormat: "Specification catalog '{0}' must be a top-level, non-generic, static partial class: {1}",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor ExposedMemberConflict = new(
        id: "FSPEC002",
        title: "Exposed specification conflicts with an instance member",
        messageFormat: "Cannot expose rule '{0}' on '{1}' because '{1}' already declares an instance member named '{0}'; rename the rule or the member, or remove [Expose] from '{2}.{0}'",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor UnsupportedLanguageVersion = new(
        id: "FSPEC003",
        title: "C# 14 is required",
        messageFormat: "Specification catalog '{0}' requires C# 14 or later for generated extension properties, but this project compiles as C# {1}; set <LangVersion> to 14 or later in the project file",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor UnsupportedRuleDeclaration = new(
        id: "FSPEC004",
        title: "Unsupported specification rule declaration",
        messageFormat: "Rule '{0}' is not generated: {1}",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor MultipleSearchCatalogs = new(
        id: "FSPEC005",
        title: "Multiple inferred search catalogs",
        messageFormat: "'{0}' has more than one catalog with " + GenerateSearchSetting + " ({1}); keep it on the one catalog that owns '{0}.Search' and remove it from the others",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor SearchEntryPointConflict = new(
        id: "FSPEC006",
        title: "Generated search entry point conflicts with an entity member",
        messageFormat: "Cannot generate '{0}.{1}' because '{0}' already declares a member named '{1}'; rename that member, or remove " + GenerateSearchSetting + " from '{2}'",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor SearchSupportMemberConflict = new(
        id: "FSPEC007",
        title: "Generated search support conflicts with a catalog member",
        messageFormat: "Cannot generate search language for specification catalog '{0}' because it declares a member named '{1}', a name reserved for generated search support; rename '{0}.{1}', or remove " + GenerateSearchSetting + " from '{0}'",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    private static readonly DiagnosticDescriptor ReusedRuleId = new(
        id: ReusedRuleIdDiagnosticId,
        title: "Rule ID is declared by more than one catalog",
        messageFormat: "Rule ID '{0}' of '{1}' is also declared by {2}; change the ID of one of them so that each rule has its own",
        category: "FluentSpecifications.Usage",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticHelpLink);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var catalogs = context.SyntaxProvider.ForAttributeWithMetadataName(
            SpecificationSetAttribute,
            static (node, _) => node is ClassDeclarationSyntax,
            static (attributeContext, _) => CreateCatalog(attributeContext))
            .Where(static catalog => catalog is not null)
            .Select(static (catalog, _) => catalog!);

        var languageVersions = context.ParseOptionsProvider.Select(static (options, _) =>
            options is CSharpParseOptions csharp
                ? csharp.LanguageVersion
                : LanguageVersion.CSharp14);

        context.RegisterSourceOutput(catalogs.Collect().Combine(languageVersions), static (sourceContext, input) =>
        {
            var duplicateCandidates = input.Left
                .Where(static catalog => catalog.GenerateSearch)
                .GroupBy(static catalog => catalog.CandidateType, StringComparer.Ordinal)
                .Where(static group => group.Count() > 1)
                .ToImmutableDictionary(
                    static group => group.Key,
                    static group => string.Join(
                        ", ",
                        group
                            .Select(static catalog => $"'{catalog.Name}'")
                            .OrderBy(static name => name, StringComparer.Ordinal)),
                    StringComparer.Ordinal);

            ReportReusedRuleIds(sourceContext, input.Left);

            foreach (var catalog in input.Left)
            {
                var duplicate = duplicateCandidates.TryGetValue(catalog.CandidateType, out var competing);
                if (duplicate && catalog.GenerateSearch)
                {
                    sourceContext.ReportDiagnostic(Diagnostic.Create(
                        MultipleSearchCatalogs,
                        catalog.Location,
                        catalog.CandidateName,
                        competing));
                }

                Emit(
                    sourceContext,
                    catalog,
                    input.Right,
                    emitSearch: catalog.GenerateSearch &&
                        !duplicate &&
                        catalog.SearchConflicts.Length == 0 &&
                        catalog.SearchSupportConflicts.Length == 0);
            }
        });
    }

    // A rule ID is what a log, a client mapping or a test uses to tell rules apart, so one
    // ID on rules in two catalogs is ambiguous. Overloads in one catalog may share an ID.
    private static void ReportReusedRuleIds(
        SourceProductionContext context,
        ImmutableArray<CatalogModel> catalogs)
    {
        var declarationsById = catalogs
            .SelectMany(static catalog => catalog.DeclaredRuleIds)
            .GroupBy(static declaration => declaration.Id, StringComparer.Ordinal);

        foreach (var declarations in declarationsById)
        {
            foreach (var declaration in declarations)
            {
                var others = declarations
                    .Where(other => !string.Equals(other.Catalog, declaration.Catalog, StringComparison.Ordinal))
                    .Select(static other => $"'{other.Member}'")
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static member => member, StringComparer.Ordinal)
                    .ToArray();

                if (others.Length > 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        ReusedRuleId,
                        declaration.Location,
                        declaration.Id,
                        declaration.Member,
                        string.Join(", ", others)));
                }
            }
        }
    }

    private static CatalogModel? CreateCatalog(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not INamedTypeSymbol catalog ||
            context.Attributes.Length == 0 ||
            context.Attributes[0].AttributeClass is not { TypeArguments.Length: 1 } attribute)
        {
            return null;
        }

        var candidate = attribute.TypeArguments[0];
        var generateSearch = context.Attributes[0].NamedArguments.Any(static argument =>
            argument.Key == "GenerateSearch" && argument.Value.Value is true);
        var shapeFixes = ShapeFixes(catalog);
        var properties = ImmutableArray.CreateBuilder<RuleProperty>();
        var methods = ImmutableArray.CreateBuilder<RuleMethod>();
        var unsupported = ImmutableArray.CreateBuilder<UnsupportedRule>();
        var fields = ImmutableArray.CreateBuilder<FieldModel>();
        var ruleIds = new RuleIdCollector(
            context.SemanticModel.Compilation,
            catalog.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            catalog.Name);

        foreach (var member in catalog.GetMembers())
        {
            if (member is IPropertySymbol property &&
                property.IsStatic &&
                property.DeclaredAccessibility == Accessibility.Public &&
                IsSpecOf(property.Type, candidate))
            {
                if (property.IsIndexer || property.SetMethod is not null)
                {
                    unsupported.Add(new UnsupportedRule(
                        property.Name,
                        "a rule property must be get-only; remove its set accessor",
                        property.Locations.FirstOrDefault()));
                    continue;
                }

                var exposed = HasAttribute(property, ExposeAttribute);
                properties.Add(new RuleProperty(
                    property.Name,
                    exposed,
                    exposed && candidate.GetMembers(property.Name).Any(static member => !member.IsStatic),
                    property.Locations.FirstOrDefault()));
                ruleIds.Record(property);
            }
            else if (member is IFieldSymbol field &&
                     field.IsStatic &&
                     field.DeclaredAccessibility == Accessibility.Public &&
                     IsSpecOf(field.Type, candidate))
            {
                if (!field.IsReadOnly)
                {
                    unsupported.Add(new UnsupportedRule(
                        field.Name,
                        "a rule field must be readonly; add the 'readonly' modifier, or declare it as a get-only property",
                        field.Locations.FirstOrDefault()));
                    continue;
                }

                var exposed = HasAttribute(field, ExposeAttribute);
                properties.Add(new RuleProperty(
                    field.Name,
                    exposed,
                    exposed && candidate.GetMembers(field.Name).Any(static member => !member.IsStatic),
                    field.Locations.FirstOrDefault()));
                ruleIds.Record(field);
            }
            else if (member is IMethodSymbol method &&
                     method.MethodKind == MethodKind.Ordinary &&
                     method.IsStatic &&
                     method.DeclaredAccessibility == Accessibility.Public &&
                     IsSpecOf(method.ReturnType, candidate))
            {
                if (method.IsGenericMethod)
                {
                    unsupported.Add(new UnsupportedRule(
                        method.Name,
                        "a rule method cannot be generic; remove its type parameters and give each parameter a concrete type",
                        method.Locations.FirstOrDefault()));
                    continue;
                }

                if (method.Parameters.Any(static parameter =>
                        parameter.RefKind is RefKind.Ref or RefKind.Out))
                {
                    unsupported.Add(new UnsupportedRule(
                        method.Name,
                        "a rule parameter cannot be passed by 'ref' or 'out'; remove that modifier from " +
                        string.Join(
                            ", ",
                            method.Parameters
                                .Where(static parameter => parameter.RefKind is RefKind.Ref or RefKind.Out)
                                .Select(static parameter => $"'{parameter.Name}'")),
                        method.Locations.FirstOrDefault()));
                    continue;
                }

                methods.Add(new RuleMethod(
                    method.Name,
                    method.Parameters.Select(CreateParameter).ToImmutableArray()));
                ruleIds.Record(method);
            }
        }

        foreach (var member in CandidateMembers(candidate))
        {
            if (member is IPropertySymbol property &&
                !property.IsStatic &&
                !property.IsIndexer &&
                property.GetMethod?.DeclaredAccessibility == Accessibility.Public)
            {
                fields.Add(new FieldModel(
                    property.Name,
                    DisplayFieldType(property.Type)));
            }
            else if (member is IFieldSymbol field &&
                     !field.IsStatic &&
                     field.DeclaredAccessibility == Accessibility.Public)
            {
                fields.Add(new FieldModel(
                    field.Name,
                    DisplayFieldType(field.Type)));
            }
        }


        var searchConflicts = generateSearch
            ? CandidateMembers(candidate)
                .Where(static member => member.Name is "Search" or "Rules" or "Fields")
                .Select(static member => member.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToImmutableArray()
            : ImmutableArray<string>.Empty;

        var searchSupportConflicts = generateSearch
            ? catalog.GetMembers()
                .Where(static member => member.Name is
                    "SearchRoot" or
                    "RuleCatalog" or
                    "SearchRuleCatalog" or
                    "FieldCatalog")
                .Select(static member => member.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToImmutableArray()
            : ImmutableArray<string>.Empty;

        return new CatalogModel(
            catalog.Name,
            catalog.DeclaredAccessibility == Accessibility.Public ? "public" : "internal",
            catalog.ContainingNamespace.IsGlobalNamespace
                ? null
                : catalog.ContainingNamespace.ToDisplayString(),
            catalog.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            candidate.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            properties.ToImmutable(),
            methods.ToImmutable(),
            fields.ToImmutable(),
            catalog.GetMembers(RuleIdsClassName).IsEmpty
                ? ruleIds.ToImmutable()
                : ImmutableArray<RuleId>.Empty,
            ruleIds.Declarations,
            unsupported.ToImmutable(),
            generateSearch,
            searchConflicts,
            searchSupportConflicts,
            shapeFixes,
            candidate.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            catalog.Locations.FirstOrDefault());
    }

    // What to change, in the order the declaration is written, for a catalog the
    // generator cannot extend. Empty when the catalog is a top-level, non-generic,
    // static partial class.
    private static ImmutableArray<string> ShapeFixes(INamedTypeSymbol catalog)
    {
        var fixes = ImmutableArray.CreateBuilder<string>();
        if (!catalog.IsStatic)
        {
            fixes.Add("add the 'static' modifier");
        }

        if (!IsPartial(catalog))
        {
            fixes.Add("add the 'partial' modifier");
        }

        if (catalog.IsGenericType)
        {
            fixes.Add("remove its type parameters");
        }

        if (catalog.ContainingType is { } container)
        {
            fixes.Add($"move it out of '{container.Name}' into a namespace");
        }

        return fixes.ToImmutable();
    }

    private static bool IsPartial(INamedTypeSymbol catalog) =>
        catalog.DeclaringSyntaxReferences
            .Select(static reference => reference.GetSyntax())
            .OfType<ClassDeclarationSyntax>()
            .Any(static declaration => declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    private static IEnumerable<ISymbol> CandidateMembers(ITypeSymbol candidate)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        for (var current = candidate as INamedTypeSymbol;
             current is not null;
             current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (seenNames.Add(member.Name))
                {
                    yield return member;
                }
            }
        }
    }

    private static bool IsSpecOf(ITypeSymbol type, ITypeSymbol candidate) =>
        type is INamedTypeSymbol named &&
        named.TypeArguments.Length == 1 &&
        named.OriginalDefinition.ToDisplayString() == "FluentSpecifications.Spec<T>" &&
        SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], candidate);

    private static bool HasAttribute(ISymbol symbol, string metadataName) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == metadataName);

    private static ParameterModel CreateParameter(IParameterSymbol parameter) => new(
        parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
        parameter.Type.SpecialType == SpecialType.System_Object ||
            parameter.Type.TypeKind == TypeKind.Dynamic,
        Escape(parameter.Name),
        parameter.RefKind switch
        {
            RefKind.Ref => "ref ",
            RefKind.Out => "out ",
            RefKind.In => "in ",
            _ => string.Empty
        },
        parameter.IsParams,
        parameter.DeclaringSyntaxReferences
            .Select(static reference => reference.GetSyntax())
            .OfType<ParameterSyntax>()
            .Select(static syntax => syntax.Default?.Value.ToString())
            .FirstOrDefault(static value => value is not null));

    private static string Escape(string identifier) =>
        SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None ? $"@{identifier}" : identifier;

    private static string DisplayFieldType(ITypeSymbol type)
        => type.ToDisplayString(FullyQualifiedNullableFormat);

    private static void Emit(
        SourceProductionContext context,
        CatalogModel catalog,
        LanguageVersion languageVersion,
        bool emitSearch)
    {
        if (!catalog.IsValid)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                InvalidCatalog,
                catalog.Location,
                catalog.Name,
                string.Join("; ", catalog.ShapeFixes)));
            return;
        }

        if (languageVersion < LanguageVersion.CSharp14)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                UnsupportedLanguageVersion,
                catalog.Location,
                catalog.Name,
                languageVersion.ToDisplayString()));
            return;
        }

        foreach (var property in catalog.Properties.Where(static property => property.Conflicts))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                ExposedMemberConflict,
                property.Location,
                property.Name,
                catalog.CandidateName,
                catalog.Name));
        }

        foreach (var rule in catalog.UnsupportedRules)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                UnsupportedRuleDeclaration,
                rule.Location,
                rule.Name,
                rule.Reason));
        }


        foreach (var conflict in catalog.SearchConflicts)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                SearchEntryPointConflict,
                catalog.Location,
                catalog.CandidateName,
                conflict,
                catalog.Name));
        }

        foreach (var conflict in catalog.SearchSupportConflicts)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                SearchSupportMemberConflict,
                catalog.Location,
                catalog.Name,
                conflict));
        }

        var source = new StringBuilder();
        source.AppendLine("// <auto-generated />");
        source.AppendLine("#nullable enable");

        if (catalog.Namespace is not null)
        {
            source.Append("namespace ").Append(catalog.Namespace).AppendLine(";");
            source.AppendLine();
        }

        source.Append(catalog.Accessibility)
            .Append(" static partial class ")
            .Append(catalog.Name)
            .AppendLine();
        source.AppendLine("{");

        foreach (var property in catalog.Properties)
        {
            source.Append("    private static readonly global::System.Lazy<global::FluentSpecifications.Spec<")
                .Append(catalog.CandidateType)
                .Append(">> ")
                .Append(CacheFieldName(property))
                .Append(" = new(() => ")
                .Append(catalog.QualifiedName)
                .Append('.')
                .Append(Escape(property.Name))
                .AppendLine(");");
        }

        if (emitSearch)
        {
            foreach (var field in catalog.Fields)
            {
                source.Append("    private static readonly global::FluentSpecifications.SearchField<")
                    .Append(catalog.CandidateType)
                    .Append("> ")
                    .Append(CacheFieldName(field))
                    .Append(" = global::FluentSpecifications.SearchField.For<")
                    .Append(catalog.CandidateType)
                    .Append(", ")
                    .Append(field.Type)
                    .Append(">(")
                    .Append(SymbolDisplay.FormatLiteral(field.Name, quote: true))
                    .Append(", candidate => candidate.")
                    .Append(Escape(field.Name))
                    .AppendLine(");");
            }
        }

        if (catalog.Properties.Length > 0 || (emitSearch && catalog.Fields.Length > 0))
        {
            source.AppendLine();
        }

        if (emitSearch)
        {
            EmitCatalogTypes(source, catalog);
        }

        if (catalog.Properties.Length > 0 || catalog.Methods.Length > 0)
        {
            source.Append("    extension(global::FluentSpecifications.SpecConnector<")
                .Append(catalog.CandidateType)
                .AppendLine("> connector)");
            source.AppendLine("    {");

            foreach (var property in catalog.Properties)
            {
                source.Append("        public global::FluentSpecifications.Spec<")
                    .Append(catalog.CandidateType)
                    .Append("> ")
                    .Append(Escape(property.Name))
                    .Append(" => connector(")
                    .Append(CacheFieldName(property))
                    .Append(".Value")
                    .AppendLine(");");
            }

            foreach (var method in catalog.Methods)
            {
                source.Append("        public global::FluentSpecifications.Spec<")
                    .Append(catalog.CandidateType)
                    .Append("> ")
                    .Append(Escape(method.Name))
                    .Append('(')
                    .Append(string.Join(", ", method.Parameters.Select(ParameterDeclaration)))
                    .Append(") => connector(")
                    .Append(catalog.QualifiedName)
                    .Append('.')
                    .Append(Escape(method.Name))
                    .Append('(')
                    .Append(string.Join(", ", method.Parameters.Select(ParameterArgument)))
                    .AppendLine("));");
            }

            source.AppendLine("    }");

            if (emitSearch)
            {
                source.AppendLine();
                source.Append("    extension(global::FluentSpecifications.SearchRuleConnector<")
                    .Append(catalog.CandidateType)
                    .AppendLine("> connector)");
                source.AppendLine("    {");

                foreach (var property in catalog.Properties)
                {
                    source.Append("        public global::FluentSpecifications.UnsortedSearch<")
                        .Append(catalog.CandidateType)
                        .Append("> ")
                        .Append(Escape(property.Name))
                        .Append(" => connector(")
                        .Append(CacheFieldName(property))
                        .AppendLine(".Value);");
                }

                foreach (var method in catalog.Methods)
                {
                    source.Append("        public global::FluentSpecifications.UnsortedSearch<")
                        .Append(catalog.CandidateType)
                        .Append("> ")
                        .Append(Escape(method.Name))
                        .Append('(')
                        .Append(string.Join(", ", method.Parameters.Select(ParameterDeclaration)))
                        .Append(") => connector(")
                        .Append(catalog.QualifiedName)
                        .Append('.')
                        .Append(Escape(method.Name))
                        .Append('(')
                        .Append(string.Join(", ", method.Parameters.Select(ParameterArgument)))
                        .AppendLine("));");
                }

                source.AppendLine("    }");
            }
        }

        if (emitSearch)
        {
            EmitFieldSelectorExtensions(source, catalog);
        }

        var exposed = catalog.Properties
            .Where(static property => property.Exposed && !property.Conflicts)
            .ToArray();

        if (emitSearch || exposed.Length > 0)
        {
            source.AppendLine();
            source.Append("    extension(")
                .Append(catalog.CandidateType)
                .AppendLine(" candidate)");
            source.AppendLine("    {");
            if (emitSearch)
            {
                source.AppendLine("        public static SearchRoot Search => default;");
                source.AppendLine("        public static RuleCatalog Rules => default;");
                source.AppendLine("        public static FieldCatalog Fields => default;");
            }

            foreach (var property in exposed)
            {
                source.Append("        public bool ")
                    .Append(Escape(property.Name))
                    .Append(" => ")
                    .Append(CacheFieldName(property))
                    .Append(".Value")
                    .AppendLine(".Matches(candidate);");
            }

            source.AppendLine("    }");
        }

        EmitRuleIds(source, catalog);

        source.AppendLine("}");

        context.AddSource(
            $"{Sanitize(catalog.QualifiedName)}.Specifications.g.cs",
            SourceText.From(source.ToString(), Encoding.UTF8));
    }

    private static void EmitRuleIds(StringBuilder source, CatalogModel catalog)
    {
        if (catalog.RuleIds.IsEmpty)
        {
            return;
        }

        source.AppendLine();
        source.AppendLine("    /// <summary>The stable ID of each rule in this catalog that declares a constant ID.</summary>");
        source.Append("    public static class ").AppendLine(RuleIdsClassName);
        source.AppendLine("    {");

        foreach (var ruleId in catalog.RuleIds)
        {
            source.Append("        /// <summary>The stable ID of the ")
                .Append(ruleId.Name)
                .AppendLine(" rule.</summary>");
            source.Append("        public const string ")
                .Append(Escape(ruleId.Name))
                .Append(" = ")
                .Append(SymbolDisplay.FormatLiteral(ruleId.Id, quote: true))
                .AppendLine(";");
        }

        source.AppendLine("    }");
    }

    private static string ParameterDeclaration(ParameterModel parameter) =>
        $"{(parameter.IsParams ? "params " : parameter.RefPrefix)}{parameter.Type} {parameter.Name}" +
        (parameter.DefaultValue is null ? string.Empty : $" = {parameter.DefaultValue}");

    private static string ParameterArgument(ParameterModel parameter) =>
        $"{parameter.RefPrefix}{parameter.Name}";

    private static string CacheFieldName(RuleProperty property) =>
        $"__FluentSpecifications_Cached_{property.Name}";

    private static string CacheFieldName(FieldModel field) =>
        $"__FluentSpecifications_Field_{Sanitize(field.Name)}";

    private static void EmitCatalogTypes(StringBuilder source, CatalogModel catalog)
    {
        source.AppendLine("    public readonly struct SearchRoot");
        source.AppendLine("    {");
        source.AppendLine("        public SearchRuleCatalog Matching => default;");
        source.Append("        public global::FluentSpecifications.UnsortedSearch<")
            .Append(catalog.CandidateType)
            .Append("> For(global::FluentSpecifications.Spec<")
            .Append(catalog.CandidateType)
            .Append("> specification) => global::FluentSpecifications.Search.Matching(specification);")
            .AppendLine();
        source.Append("        public global::FluentSpecifications.UnsortedSearch<")
            .Append(catalog.CandidateType)
            .Append("> All => global::FluentSpecifications.Search.All<")
            .Append(catalog.CandidateType)
            .AppendLine(">();");
        source.AppendLine("    }");
        source.AppendLine();

        source.AppendLine("    public readonly struct RuleCatalog");
        source.AppendLine("    {");
        EmitRuleCatalogMembers(source, catalog, "global::FluentSpecifications.Spec", false);
        source.AppendLine("    }");
        source.AppendLine();

        source.AppendLine("    public readonly struct SearchRuleCatalog");
        source.AppendLine("    {");
        EmitRuleCatalogMembers(
            source,
            catalog,
            "global::FluentSpecifications.UnsortedSearch",
            true);
        source.AppendLine("    }");
        source.AppendLine();

        source.AppendLine("    public readonly struct FieldCatalog");
        source.AppendLine("    {");
        foreach (var field in catalog.Fields)
        {
            source.Append(HidesObjectProperty(field.Name)
                    ? "        public new global::FluentSpecifications.SearchField<"
                    : "        public global::FluentSpecifications.SearchField<")
                .Append(catalog.CandidateType)
                .Append("> ")
                .Append(Escape(field.Name))
                .Append(" => ")
                .Append(CacheFieldName(field))
                .AppendLine(";");
        }

        source.AppendLine("    }");
        source.AppendLine();
    }

    private static bool HidesObjectProperty(string name) =>
        name is "Equals" or
            "GetHashCode" or
            "GetType" or
            "MemberwiseClone" or
            "ReferenceEquals" or
            "ToString";

    private static bool HidesObjectMethod(RuleMethod method)
    {
        if (method.Parameters.Any(static parameter => parameter.RefPrefix.Length > 0))
        {
            return false;
        }

        return method.Name switch
        {
            "Equals" => HasObjectParameters(method, 1) || HasObjectParameters(method, 2),
            "ReferenceEquals" => HasObjectParameters(method, 2),
            "GetHashCode" or "GetType" or "MemberwiseClone" or "ToString" =>
                method.Parameters.Length == 0,
            _ => false
        };
    }

    private static bool HasObjectParameters(RuleMethod method, int count) =>
        method.Parameters.Length == count &&
        method.Parameters.All(static parameter => parameter.IsObjectSignatureType);

    private static void EmitRuleCatalogMembers(
        StringBuilder source,
        CatalogModel catalog,
        string resultType,
        bool createsSearch)
    {
        foreach (var property in catalog.Properties)
        {
            source.Append(HidesObjectProperty(property.Name)
                    ? "        public new "
                    : "        public ")
                .Append(resultType)
                .Append('<')
                .Append(catalog.CandidateType)
                .Append("> ")
                .Append(Escape(property.Name))
                .Append(" => ");
            if (createsSearch)
            {
                source.Append("global::FluentSpecifications.Search.Matching(");
            }

            source.Append(CacheFieldName(property)).Append(".Value");
            if (createsSearch)
            {
                source.Append(')');
            }

            source.AppendLine(";");
        }

        foreach (var method in catalog.Methods)
        {
            source.Append(HidesObjectMethod(method)
                    ? "        public new "
                    : "        public ")
                .Append(resultType)
                .Append('<')
                .Append(catalog.CandidateType)
                .Append("> ")
                .Append(Escape(method.Name))
                .Append('(')
                .Append(string.Join(", ", method.Parameters.Select(ParameterDeclaration)))
                .Append(") => ");
            if (createsSearch)
            {
                source.Append("global::FluentSpecifications.Search.Matching(");
            }

            source.Append(catalog.QualifiedName)
                .Append('.')
                .Append(Escape(method.Name))
                .Append('(')
                .Append(string.Join(", ", method.Parameters.Select(ParameterArgument)))
                .Append(')');
            if (createsSearch)
            {
                source.Append(')');
            }

            source.AppendLine(";");
        }
    }

    private static void EmitFieldSelectorExtensions(StringBuilder source, CatalogModel catalog)
    {
        if (catalog.Fields.Length == 0)
        {
            return;
        }

        source.AppendLine();
        source.Append("    extension(global::FluentSpecifications.PrimaryFieldSelector<")
            .Append(catalog.CandidateType)
            .AppendLine("> selector)");
        source.AppendLine("    {");
        foreach (var field in catalog.Fields)
        {
            source.Append("        public global::FluentSpecifications.PrimaryDirectionSelector<")
                .Append(catalog.CandidateType)
                .Append("> ")
                .Append(Escape(field.Name))
                .Append(" => selector[")
                .Append(CacheFieldName(field))
                .AppendLine("];");
        }

        source.AppendLine("    }");
        source.AppendLine();
        source.Append("    extension(global::FluentSpecifications.SecondaryFieldSelector<")
            .Append(catalog.CandidateType)
            .AppendLine("> selector)");
        source.AppendLine("    {");
        foreach (var field in catalog.Fields)
        {
            source.Append("        public global::FluentSpecifications.SecondaryDirectionSelector<")
                .Append(catalog.CandidateType)
                .Append("> ")
                .Append(Escape(field.Name))
                .Append(" => selector[")
                .Append(CacheFieldName(field))
                .AppendLine("];");
        }

        source.AppendLine("    }");
    }

    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsLetterOrDigit(character) ? character : '_');
        }

        return builder.ToString();
    }

    private sealed class CatalogModel
    {
        public CatalogModel(
            string name,
            string accessibility,
            string? @namespace,
            string qualifiedName,
            string candidateType,
            ImmutableArray<RuleProperty> properties,
            ImmutableArray<RuleMethod> methods,
            ImmutableArray<FieldModel> fields,
            ImmutableArray<RuleId> ruleIds,
            ImmutableArray<DeclaredRuleId> declaredRuleIds,
            ImmutableArray<UnsupportedRule> unsupportedRules,
            bool generateSearch,
            ImmutableArray<string> searchConflicts,
            ImmutableArray<string> searchSupportConflicts,
            ImmutableArray<string> shapeFixes,
            string candidateName,
            Location? location)
        {
            Name = name;
            Accessibility = accessibility;
            Namespace = @namespace;
            QualifiedName = qualifiedName;
            CandidateType = candidateType;
            Properties = properties;
            Methods = methods;
            Fields = fields;
            RuleIds = ruleIds;
            DeclaredRuleIds = declaredRuleIds;
            UnsupportedRules = unsupportedRules;
            GenerateSearch = generateSearch;
            SearchConflicts = searchConflicts;
            SearchSupportConflicts = searchSupportConflicts;
            ShapeFixes = shapeFixes;
            CandidateName = candidateName;
            Location = location;
        }

        public string Name { get; }

        public string Accessibility { get; }

        public string? Namespace { get; }

        public string QualifiedName { get; }

        public string CandidateType { get; }

        public ImmutableArray<RuleProperty> Properties { get; }

        public ImmutableArray<RuleMethod> Methods { get; }

        public ImmutableArray<FieldModel> Fields { get; }

        public ImmutableArray<RuleId> RuleIds { get; }

        public ImmutableArray<DeclaredRuleId> DeclaredRuleIds { get; }

        public ImmutableArray<UnsupportedRule> UnsupportedRules { get; }

        public bool GenerateSearch { get; }

        public ImmutableArray<string> SearchConflicts { get; }

        public ImmutableArray<string> SearchSupportConflicts { get; }

        public ImmutableArray<string> ShapeFixes { get; }

        public bool IsValid => ShapeFixes.IsEmpty;

        // The candidate type as a person would write it, for messages.
        public string CandidateName { get; }

        public Location? Location { get; }
    }

    private sealed class RuleId
    {
        public RuleId(string name, string id)
        {
            Name = name;
            Id = id;
        }

        public string Name { get; }

        public string Id { get; }
    }

    /// <summary>A rule ID as one member of one catalog declares it.</summary>
    private sealed class DeclaredRuleId
    {
        public DeclaredRuleId(string id, string catalog, string member, Location location)
        {
            Id = id;
            Catalog = catalog;
            Member = member;
            Location = location;
        }

        public string Id { get; }

        public string Catalog { get; }

        public string Member { get; }

        public Location Location { get; }
    }

    /// <summary>
    /// Reads the ID each rule declares for itself, so that it can be offered as a constant.
    /// A rule has a constant only when its member returns a <c>Spec.For</c> or <c>Named</c>
    /// call whose ID the compiler can evaluate, and overloads agree on it.
    /// </summary>
    private sealed class RuleIdCollector
    {
        private readonly Compilation _compilation;
        private readonly string _catalog;
        private readonly string _catalogName;
        private readonly List<string> _names = new();
        private readonly Dictionary<string, string?> _ids = new(StringComparer.Ordinal);
        private readonly ImmutableArray<DeclaredRuleId>.Builder _declarations =
            ImmutableArray.CreateBuilder<DeclaredRuleId>();

        public RuleIdCollector(Compilation compilation, string catalog, string catalogName)
        {
            _compilation = compilation;
            _catalog = catalog;
            _catalogName = catalogName;
        }

        /// <summary>Every ID a rule declared, including those of overloads that disagree.</summary>
        public ImmutableArray<DeclaredRuleId> Declarations => _declarations.ToImmutable();

        public void Record(ISymbol rule)
        {
            var id = DeclaredId(rule, out var location);

            if (id is not null && location is not null)
            {
                _declarations.Add(new DeclaredRuleId(id, _catalog, $"{_catalogName}.{rule.Name}", location));
            }

            if (!_ids.TryGetValue(rule.Name, out var known))
            {
                _names.Add(rule.Name);
                _ids.Add(rule.Name, id);
                return;
            }

            if (!string.Equals(known, id, StringComparison.Ordinal))
            {
                _ids[rule.Name] = null;
            }
        }

        public ImmutableArray<RuleId> ToImmutable() =>
            _names
                .Where(name => _ids[name] is not null)
                .Select(name => new RuleId(name, _ids[name]!))
                .ToImmutableArray();

        private string? DeclaredId(ISymbol rule, out Location? location)
        {
            location = null;

            foreach (var reference in rule.DeclaringSyntaxReferences)
            {
                if (Unwrap(ReturnedExpression(reference.GetSyntax())) is not InvocationExpressionSyntax invocation)
                {
                    continue;
                }

                var model = _compilation.GetSemanticModel(invocation.SyntaxTree);
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method ||
                    !DeclaresRuleId(method))
                {
                    continue;
                }

                var arguments = invocation.ArgumentList.Arguments;
                for (var index = 0; index < arguments.Count; index++)
                {
                    var name = arguments[index].NameColon?.Name.Identifier.ValueText ??
                        (index < method.Parameters.Length ? method.Parameters[index].Name : null);

                    if (name == RuleIdParameter &&
                        model.GetConstantValue(arguments[index].Expression) is { HasValue: true, Value: string id } &&
                        !string.IsNullOrWhiteSpace(id))
                    {
                        location = arguments[index].Expression.GetLocation();
                        return id;
                    }
                }
            }

            return null;
        }

        private static bool DeclaresRuleId(IMethodSymbol method) =>
            (method.Name == DefineRuleMethod &&
             method.ContainingType.ToDisplayString() == SpecFactoryType) ||
            (method.Name == NameRuleMethod &&
             method.ContainingType.OriginalDefinition.ToDisplayString() == SpecType);

        private static ExpressionSyntax? ReturnedExpression(SyntaxNode declaration) => declaration switch
        {
            PropertyDeclarationSyntax property => property.ExpressionBody?.Expression ??
                ReturnedExpression(property.AccessorList?.Accessors
                    .FirstOrDefault(static accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration))),
            MethodDeclarationSyntax method => method.ExpressionBody?.Expression ?? OnlyReturn(method.Body),
            VariableDeclaratorSyntax field => field.Initializer?.Value,
            _ => null
        };

        private static ExpressionSyntax? ReturnedExpression(AccessorDeclarationSyntax? getter) =>
            getter?.ExpressionBody?.Expression ?? OnlyReturn(getter?.Body);

        private static ExpressionSyntax? OnlyReturn(BlockSyntax? body)
        {
            var returns = body?.Statements.OfType<ReturnStatementSyntax>().ToArray();

            return returns is { Length: 1 } ? returns[0].Expression : null;
        }

        private static ExpressionSyntax? Unwrap(ExpressionSyntax? expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            return expression;
        }
    }

    private sealed class FieldModel
    {
        public FieldModel(string name, string type)
        {
            Name = name;
            Type = type;
        }

        public string Name { get; }

        public string Type { get; }
    }

    private sealed class RuleProperty
    {
        public RuleProperty(string name, bool exposed, bool conflicts, Location? location)
        {
            Name = name;
            Exposed = exposed;
            Conflicts = conflicts;
            Location = location;
        }

        public string Name { get; }

        public bool Exposed { get; }

        public bool Conflicts { get; }

        public Location? Location { get; }
    }

    private sealed class RuleMethod
    {
        public RuleMethod(string name, ImmutableArray<ParameterModel> parameters)
        {
            Name = name;
            Parameters = parameters;
        }

        public string Name { get; }

        public ImmutableArray<ParameterModel> Parameters { get; }
    }

    private sealed class ParameterModel
    {
        public ParameterModel(
            string type,
            bool isObjectSignatureType,
            string name,
            string refPrefix,
            bool isParams,
            string? defaultValue)
        {
            Type = type;
            IsObjectSignatureType = isObjectSignatureType;
            Name = name;
            RefPrefix = refPrefix;
            IsParams = isParams;
            DefaultValue = defaultValue;
        }

        public string Type { get; }

        public bool IsObjectSignatureType { get; }

        public string Name { get; }

        public string RefPrefix { get; }

        public bool IsParams { get; }

        public string? DefaultValue { get; }
    }

    private sealed class UnsupportedRule
    {
        public UnsupportedRule(string name, string reason, Location? location)
        {
            Name = name;
            Reason = reason;
            Location = location;
        }

        public string Name { get; }

        public string Reason { get; }

        public Location? Location { get; }
    }
}
