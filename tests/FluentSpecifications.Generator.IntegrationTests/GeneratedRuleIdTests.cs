using FluentSpecifications;
using Xunit;

namespace FluentSpecifications.Generator.IntegrationTests;

public sealed class GeneratedRuleIdTests
{
    [Fact]
    public void A_rule_property_has_a_constant_holding_its_id()
    {
        Assert.Equal(OrderRules.Ids.Paid, IdReportedBy(OrderRules.Paid));
    }

    [Fact]
    public void A_rule_field_has_a_constant_holding_its_id()
    {
        Assert.Equal(OrderRules.Ids.Domestic, IdReportedBy(OrderRules.Domestic));
    }

    [Fact]
    public void A_parameterized_rule_has_a_constant_holding_its_id()
    {
        Assert.Equal(OrderRules.Ids.InRegion, IdReportedBy(OrderRules.InRegion("NZ")));
    }

    [Fact]
    public void A_named_composite_has_a_constant_holding_the_id_it_was_named_with()
    {
        Assert.Equal(OrderRules.Ids.CanShip, IdReportedBy(OrderRules.CanShip));
    }

    [Fact]
    public void A_rule_returned_from_a_getter_body_has_a_constant_holding_its_id()
    {
        Assert.Equal("order.counted", OrderRules.Ids.Counted);
    }

    [Fact]
    public void An_id_constant_can_be_used_where_the_compiler_needs_a_constant()
    {
        const string id = OrderRules.Ids.Paid;

        Assert.Equal("order.paid", id);
    }

    [Fact]
    public void Overloads_with_different_ids_have_no_constant()
    {
        Assert.Null(typeof(OrderRules.Ids).GetField(nameof(OrderRules.WorthAtLeast)));
    }

    private static string IdReportedBy(Spec<Order> rule) =>
        Assert.Single(rule.Check(new Order(Region: "nowhere")).Failures).RuleId;
}
