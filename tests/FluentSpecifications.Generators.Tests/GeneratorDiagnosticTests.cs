using FluentSpecifications.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace FluentSpecifications.Generators.Tests;

public sealed class GeneratorDiagnosticTests
{
    [Fact]
    public void Catalog_must_be_a_top_level_non_generic_static_partial_class()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", "Paid", _ => true);
            }
            """;

        var result = Run(source);

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "FSPEC001");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Exposed_property_must_not_hide_an_instance_member()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public bool CanShip => false;
            }

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                [Expose]
                public static Spec<Order> CanShip =>
                    Spec.For<Order>("order.can-ship", "Can ship", _ => true);
            }
            """;

        var result = Run(source);

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "FSPEC002");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Extension_properties_require_csharp_14()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", "Paid", _ => true);
            }
            """;

        var result = Run(source, LanguageVersion.CSharp13);

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "FSPEC003");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void Unsupported_rule_shapes_are_reported_instead_of_silently_disappearing()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Mutable =
                    Spec.For<Order>("order.mutable", "Mutable", _ => true);

                public static Spec<Order> Settable { get; set; } =
                    Spec.For<Order>("order.settable", "Settable", _ => true);

                public static Spec<Order> Generic<T>(T value) =>
                    Spec.For<Order>("order.generic", "Generic", _ => value != null);

                public static Spec<Order> WithOutput(out int value)
                {
                    value = 1;
                    return Spec.For<Order>("order.output", "Output", _ => true);
                }
            }
            """;

        var result = Run(source);

        var diagnostics = result.Diagnostics
            .Where(item => item.Id == "FSPEC004")
            .ToArray();
        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Existing_catalogs_do_not_generate_search_until_one_opts_in()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public static object Search => new();
            }

            [SpecificationSet<Order>]
            public static partial class FulfilmentRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }

            [SpecificationSet<Order>]
            public static partial class RiskRules
            {
                public static Spec<Order> Safe =>
                    Spec.For<Order>("order.safe", "Safe", _ => true);
            }
            """;

        var result = Run(source);

        Assert.DoesNotContain(
            result.Diagnostics,
            item => item.Id is "FSPEC005" or "FSPEC006");
        Assert.All(
            result.GeneratedTrees,
            tree => Assert.DoesNotContain("SearchRoot", tree.GetText().ToString()));
    }

    [Fact]
    public void One_entity_cannot_infer_search_language_from_multiple_primary_catalogs()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class FulfilmentRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class RiskRules
            {
                public static Spec<Order> Safe =>
                    Spec.For<Order>("order.safe", "Safe", _ => true);
            }
            """;

        var result = Run(source);

        Assert.Equal(2, result.Diagnostics.Count(item => item.Id == "FSPEC005"));
    }

    [Fact]
    public void Secondary_catalog_can_opt_out_of_inferred_search_language()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class FulfilmentRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }

            [SpecificationSet<Order>(GenerateSearch = false)]
            public static partial class RiskRules
            {
                public static Spec<Order> Safe =>
                    Spec.For<Order>("order.safe", "Safe", _ => true);
            }
            """;

        var result = Run(source);

        Assert.DoesNotContain(result.Diagnostics, item => item.Id == "FSPEC005");
    }

    [Fact]
    public void Entity_members_must_not_silently_hide_generated_search_entry_points()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public static object Search => new();
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }
            """;

        var result = Run(source);

        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "FSPEC006");
        Assert.Contains("Search", diagnostic.GetMessage());
    }

    [Fact]
    public void Search_support_types_do_not_replace_existing_catalog_members()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public sealed class SearchRoot;

                public sealed class RuleCatalog;

                public static object SearchRuleCatalog => new();

                public static void FieldCatalog()
                {
                }

                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }
            """;

        var result = Run(source, treatWarningsAsErrors: true);

        var diagnostics = result.Diagnostics
            .Where(item => item.Id == "FSPEC007")
            .ToArray();
        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
        Assert.All(
            result.GeneratedTrees,
            tree => Assert.DoesNotContain(
                "public readonly struct SearchRoot",
                tree.GetText().ToString()));
    }

    [Fact]
    public void Id_constants_are_generated_only_for_rules_with_a_constant_id_of_their_own()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                private const string PriorityId = "order.priority";
                private static readonly string ComputedId = "order." + "computed";

                public static Spec<Order> Paid =>
                    Spec.For<Order>(id: "order.paid", predicate: _ => true);

                public static Spec<Order> Priority =>
                    Spec.For<Order>(PriorityId, _ => true);

                public static Spec<Order> Computed =>
                    Spec.For<Order>(ComputedId, _ => true);

                public static Spec<Order> Ready => Paid.And(Priority);
            }
            """;

        var generated = Assert.Single(Run(source).GeneratedTrees).GetText().ToString();

        Assert.Contains("public const string Paid = \"order.paid\";", generated, StringComparison.Ordinal);
        Assert.Contains("public const string Priority = \"order.priority\";", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("public const string Computed", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("public const string Ready", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Id_constants_are_left_to_a_catalog_that_declares_its_own()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static class Ids
                {
                    public const string Paid = "order.paid";
                }

                public static Spec<Order> Paid =>
                    Spec.For<Order>(Ids.Paid, _ => true);
            }
            """;

        var result = Run(source);

        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == DiagnosticSeverity.Error);
        Assert.All(
            result.GeneratedTrees,
            tree => Assert.DoesNotContain("class Ids", tree.GetText().ToString()));
    }

    [Fact]
    public void A_rule_id_reused_by_another_catalog_is_reported_at_both_declarations()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            public sealed class Invoice;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("shared.paid", _ => true);

                public static Spec<Order> Shipped =>
                    Spec.For<Order>("order.shipped", _ => true);
            }

            [SpecificationSet<Invoice>]
            public static partial class InvoiceRules
            {
                public static Spec<Invoice> Settled =>
                    Spec.For<Invoice>("shared.paid", _ => true);
            }
            """;

        var reused = Run(source).Diagnostics.Where(IsReusedRuleId).ToArray();

        Assert.Equal(2, reused.Length);
        Assert.All(reused, diagnostic => Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity));
        Assert.Contains(reused, diagnostic =>
            diagnostic.GetMessage() ==
            "Rule ID 'shared.paid' of 'OrderRules.Paid' is also declared by 'InvoiceRules.Settled'; change the ID of one of them so that each rule has its own");
        Assert.Contains(reused, diagnostic =>
            diagnostic.GetMessage() ==
            "Rule ID 'shared.paid' of 'InvoiceRules.Settled' is also declared by 'OrderRules.Paid'; change the ID of one of them so that each rule has its own");
    }

    [Fact]
    public void A_reused_rule_id_is_reported_where_the_id_is_written()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", _ => true);
            }

            [SpecificationSet<Order>]
            public static partial class BillingRules
            {
                public static Spec<Order> CanInvoice =>
                    OrderRules.Paid.Named("order.paid", "Can invoice");
            }
            """;

        var reused = Run(source).Diagnostics.Where(IsReusedRuleId).ToArray();

        Assert.Equal(2, reused.Length);
        Assert.All(reused, diagnostic =>
            Assert.Equal(
                "\"order.paid\"",
                diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }

    [Fact]
    public void A_rule_id_reused_by_a_catalog_that_declares_its_own_id_constants_is_reported()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>(Ids.Paid, _ => true);

                public static class Ids
                {
                    public const string Paid = "order.paid";
                }
            }

            [SpecificationSet<Order>]
            public static partial class BillingRules
            {
                public static Spec<Order> Settled =>
                    Spec.For<Order>("order.paid", _ => true);
            }
            """;

        Assert.Equal(2, Run(source).Diagnostics.Count(IsReusedRuleId));
    }

    [Fact]
    public void Rule_ids_that_are_unique_across_catalogs_are_not_reported()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", _ => true);

                public static Spec<Order> WorthAtLeast(int cents) =>
                    Spec.For<Order>("order.worth-at-least", _ => cents > 0);

                public static Spec<Order> WorthAtLeast(decimal amount) =>
                    Spec.For<Order>("order.worth-at-least", _ => amount > 0);
            }

            [SpecificationSet<Order>]
            public static partial class BillingRules
            {
                public static Spec<Order> Settled =>
                    Spec.For<Order>("order.settled", _ => true);
            }
            """;

        Assert.DoesNotContain(Run(source).Diagnostics, IsReusedRuleId);
    }

    [Fact]
    public void Search_fields_use_the_effective_most_derived_member()
    {
        const string source = """
            using FluentSpecifications;

            public abstract class Entity
            {
                public virtual int Id => 0;

                public string Reference => "base";
            }

            public sealed class Order : Entity
            {
                public override int Id => 1;

                public new string Reference => "derived";
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void Search_fields_preserve_nested_nullable_annotations()
    {
        const string source = """
            using System.Collections.Generic;
            using FluentSpecifications;

            public sealed class Order
            {
                public IReadOnlyList<string?> Tags { get; } = [];
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }
            """;

        var result = Run(source, treatWarningsAsErrors: true);

        Assert.Contains(
            "global::System.Collections.Generic.IReadOnlyList<string?>",
            Assert.Single(result.GeneratedTrees).GetText().ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Rule_named_rule_coexists_with_the_dynamic_search_escape_hatch()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Rule =>
                    Spec.For<Order>("order.rule", "Rule", _ => true);
            }

            public static class Searches
            {
                public static UnsortedSearch<Order> Named =>
                    Order.Search.Matching.Rule;

                public static UnsortedSearch<Order> Dynamic(Spec<Order> specification) =>
                    Order.Search.For(specification);
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void Object_member_field_names_remain_available_through_dynamic_indexers()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public new int Equals => 1;

                public new int GetHashCode => 2;

                public new int GetType => 3;

                public new int MemberwiseClone => 4;

                public new int ReferenceEquals => 5;

                public new int ToString => 6;
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", "Ready", _ => true);
            }

            public static class Searches
            {
                public static OrderedSearch<Order> Dynamic => Order.Search.All
                    .Sorted.By[Order.Fields.Equals].Asc
                    .Then.By[Order.Fields.GetHashCode].Desc
                    .Then.By[Order.Fields.GetType].Asc
                    .Then.By[Order.Fields.MemberwiseClone].Desc
                    .Then.By[Order.Fields.ReferenceEquals].Asc
                    .Then.By[Order.Fields.ToString].Desc;
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void Object_member_rule_names_compile_in_generated_catalogs()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public new static Spec<Order> Equals => Rule("Equals");

                public static Spec<Order> Finalize => Rule("Finalize");

                public new static Spec<Order> GetHashCode => Rule("GetHashCode");

                public new static Spec<Order> GetType => Rule("GetType");

                public new static Spec<Order> MemberwiseClone => Rule("MemberwiseClone");

                public new static Spec<Order> ReferenceEquals => Rule("ReferenceEquals");

                public new static Spec<Order> ToString => Rule("ToString");

                private static Spec<Order> Rule(string name) =>
                    Spec.For<Order>($"order.{name}", name, _ => true);
            }

            public static class Searches
            {
                public static UnsortedSearch<Order> Named =>
                    Order.Search.Matching.ReferenceEquals;

                public static UnsortedSearch<Order> Explicit =>
                    Order.Search.For(Order.Rules.MemberwiseClone);
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void Only_matching_object_rule_method_signatures_use_explicit_hiding()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public new static Spec<Order> Equals(object value) => Rule("Equals-one");

                public new static Spec<Order> Equals(object left, object right) => Rule("Equals-two");

                public new static Spec<Order> GetHashCode() => Rule("GetHashCode");

                public new static Spec<Order> GetType() => Rule("GetType");

                public new static Spec<Order> MemberwiseClone() => Rule("MemberwiseClone");

                public new static Spec<Order> ReferenceEquals(object left, object right) =>
                    Rule("ReferenceEquals");

                public new static Spec<Order> ToString() => Rule("ToString");

                public static Spec<Order> ToString(string format) => Rule(format);

                private static Spec<Order> Rule(string name) =>
                    Spec.For<Order>($"order.{name}", name, _ => true);
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void Dynamic_rule_parameters_use_their_object_equivalent_signature()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public new static Spec<Order> Equals(dynamic value) => Rule("Equals");

                public new static Spec<Order> ReferenceEquals(dynamic left, dynamic right) =>
                    Rule("ReferenceEquals");

                private static Spec<Order> Rule(string name) =>
                    Spec.For<Order>($"order.{name}", name, _ => true);
            }
            """;

        _ = Run(source, treatWarningsAsErrors: true);
    }

    [Fact]
    public void An_invalid_catalog_is_told_which_modifiers_to_add()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", _ => true);
            }
            """;

        Assert.Equal(
            "Specification catalog 'OrderRules' must be a top-level, non-generic, static partial class: " +
            "add the 'static' modifier; add the 'partial' modifier",
            MessageOf(Run(source), "FSPEC001"));
    }

    [Fact]
    public void A_nested_generic_catalog_is_told_to_move_out_and_drop_its_type_parameters()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            public static partial class Outer
            {
                [SpecificationSet<Order>]
                public static partial class OrderRules<T>
                {
                    public static Spec<Order> Paid =>
                        Spec.For<Order>("order.paid", _ => true);
                }
            }
            """;

        Assert.Equal(
            "Specification catalog 'OrderRules' must be a top-level, non-generic, static partial class: " +
            "remove its type parameters; move it out of 'Outer' into a namespace",
            MessageOf(Run(source), "FSPEC001"));
    }

    [Fact]
    public void An_exposed_rule_that_hides_a_member_is_told_how_to_resolve_the_clash()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public bool CanShip => false;
            }

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                [Expose]
                public static Spec<Order> CanShip =>
                    Spec.For<Order>("order.can-ship", _ => true);
            }
            """;

        Assert.Equal(
            "Cannot expose rule 'CanShip' on 'Order' because 'Order' already declares an instance member " +
            "named 'CanShip'; rename the rule or the member, or remove [Expose] from 'OrderRules.CanShip'",
            MessageOf(Run(source), "FSPEC002"));
    }

    [Fact]
    public void An_old_language_version_is_told_which_setting_to_change()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", "Paid", _ => true);
            }
            """;

        Assert.Equal(
            "Specification catalog 'OrderRules' requires C# 14 or later for generated extension properties, " +
            "but this project compiles as C# 13.0; set <LangVersion> to 14 or later in the project file",
            MessageOf(Run(source, LanguageVersion.CSharp13), "FSPEC003"));
    }

    [Fact]
    public void Each_unsupported_rule_shape_is_told_what_to_change()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                public static Spec<Order> Mutable =
                    Spec.For<Order>("order.mutable", _ => true);

                public static Spec<Order> Settable { get; set; } =
                    Spec.For<Order>("order.settable", _ => true);

                public static Spec<Order> Generic<T>(T value) =>
                    Spec.For<Order>("order.generic", _ => value != null);

                public static Spec<Order> WithOutput(int limit, out int value, ref int other)
                {
                    value = 1;
                    return Spec.For<Order>("order.output", _ => true);
                }
            }
            """;

        var messages = Run(source).Diagnostics
            .Where(item => item.Id == "FSPEC004")
            .Select(item => item.GetMessage())
            .ToArray();

        Assert.Contains(
            "Rule 'Mutable' is not generated: a rule field must be readonly; " +
            "add the 'readonly' modifier, or declare it as a get-only property",
            messages);
        Assert.Contains(
            "Rule 'Settable' is not generated: a rule property must be get-only; remove its set accessor",
            messages);
        Assert.Contains(
            "Rule 'Generic' is not generated: a rule method cannot be generic; " +
            "remove its type parameters and give each parameter a concrete type",
            messages);
        Assert.Contains(
            "Rule 'WithOutput' is not generated: a rule parameter cannot be passed by 'ref' or 'out'; " +
            "remove that modifier from 'value', 'other'",
            messages);
    }

    [Fact]
    public void Competing_search_catalogs_are_named_and_told_which_setting_to_remove()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Paid =>
                    Spec.For<Order>("order.paid", _ => true);
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class ArchiveRules
            {
                public static Spec<Order> Archived =>
                    Spec.For<Order>("order.archived", _ => true);
            }
            """;

        var messages = Run(source).Diagnostics
            .Where(item => item.Id == "FSPEC005")
            .Select(item => item.GetMessage())
            .ToArray();

        Assert.Equal(2, messages.Length);
        Assert.All(messages, message => Assert.Equal(
            "'Order' has more than one catalog with GenerateSearch = true ('ArchiveRules', 'OrderRules'); " +
            "keep it on the one catalog that owns 'Order.Search' and remove it from the others",
            message));
    }

    [Fact]
    public void A_hidden_search_entry_point_is_told_how_to_resolve_the_clash()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public static object Search => new();
            }

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", _ => true);
            }
            """;

        Assert.Equal(
            "Cannot generate 'Order.Search' because 'Order' already declares a member named 'Search'; " +
            "rename that member, or remove GenerateSearch = true from 'OrderRules'",
            MessageOf(Run(source), "FSPEC006"));
    }

    [Fact]
    public void A_reserved_catalog_member_name_is_told_how_to_resolve_the_clash()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order;

            [SpecificationSet<Order>(GenerateSearch = true)]
            public static partial class OrderRules
            {
                public sealed class SearchRoot;

                public static Spec<Order> Ready =>
                    Spec.For<Order>("order.ready", _ => true);
            }
            """;

        Assert.Equal(
            "Cannot generate search language for specification catalog 'OrderRules' because it declares " +
            "a member named 'SearchRoot', a name reserved for generated search support; " +
            "rename 'OrderRules.SearchRoot', or remove GenerateSearch = true from 'OrderRules'",
            MessageOf(Run(source), "FSPEC007"));
    }

    [Fact]
    public void Every_diagnostic_links_to_the_documented_fixes()
    {
        const string source = """
            using FluentSpecifications;

            public sealed class Order
            {
                public bool CanShip => false;
            }

            public sealed class Invoice;

            [SpecificationSet<Order>]
            public static partial class OrderRules
            {
                [Expose]
                public static Spec<Order> CanShip =>
                    Spec.For<Order>("shared.id", _ => true);

                public static Spec<Order> Mutable =
                    Spec.For<Order>("order.mutable", _ => true);
            }

            [SpecificationSet<Invoice>]
            public static partial class InvoiceRules
            {
                public static Spec<Invoice> Settled =>
                    Spec.For<Invoice>("shared.id", _ => true);
            }
            """;

        var reported = Run(source).Diagnostics
            .Where(item => item.Id.StartsWith(DiagnosticIdPrefix, StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(
            ["FSPEC002", "FSPEC004", SpecificationSetGenerator.ReusedRuleIdDiagnosticId],
            reported.Select(item => item.Id).Distinct().Order());
        Assert.All(reported, diagnostic => Assert.Equal(
            SpecificationSetGenerator.DiagnosticHelpLink,
            diagnostic.Descriptor.HelpLinkUri));
    }

    private const string DiagnosticIdPrefix = "FSPEC";

    private static string MessageOf(GeneratorDriverRunResult result, string id) =>
        Assert.Single(result.Diagnostics, item => item.Id == id).GetMessage();

    private static bool IsReusedRuleId(Diagnostic diagnostic) =>
        diagnostic.Id == SpecificationSetGenerator.ReusedRuleIdDiagnosticId;

    private static GeneratorDriverRunResult Run(
        string source,
        LanguageVersion languageVersion = LanguageVersion.CSharp14,
        bool treatWarningsAsErrors = false)
    {
        var parseOptions = new CSharpParseOptions(languageVersion);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(Spec<>).Assembly.Location));

        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            generalDiagnosticOption: treatWarningsAsErrors
                ? ReportDiagnostic.Error
                : ReportDiagnostic.Default);
        var compilation = CSharpCompilation.Create(
            "GeneratorTests",
            [syntaxTree],
            references,
            compilationOptions);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SpecificationSetGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out _);
        var compilerErrors = outputCompilation.GetDiagnostics()
            .Where(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                diagnostic.Id.StartsWith("CS", StringComparison.Ordinal))
            .ToArray();
        Assert.True(
            compilerErrors.Length == 0,
            string.Join(Environment.NewLine, compilerErrors.Select(static item => item.ToString())));

        return driver.GetRunResult();
    }
}
