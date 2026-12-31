using FluentSpecifications;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed class InferredRuleNameTests
{
    private const string PaidId = "order.paid";
    private const string PaidFailure = "Payment has not been received.";

    private static Spec<Order> Paid =>
        Spec.For<Order>(PaidId, order => order.Paid, PaidFailure);

    private static Spec<Order> HasDeliveryAddress =>
        Spec.For<Order>("order.has-delivery-address", order => order.Paid);

    private static Spec<Order> IsVIPCustomer =>
        Spec.For<Order>("order.is-vip-customer", order => order.Paid);

    private static Spec<Order> PaidWithin30Days =>
        Spec.For<Order>("order.paid-within-30-days", order => order.Paid);

    private static Spec<Order> WorthAtLeast(decimal amount) =>
        Spec.For<Order>("order.worth-at-least", order => amount >= 0 && order.Paid);

    private const string CanShipId = "order.can-ship";
    private const string CanShipFailure = "The order is not ready to ship.";
    private const string CanShipCode = "not-shippable";
    private const string ExplicitName = "Ready for dispatch";

    private static Spec<Order> CanShip =>
        Paid.And(HasDeliveryAddress).Named(CanShipId, failure: CanShipFailure, code: CanShipCode);

    private static Spec<Order> CanShipToday(decimal amount) =>
        WorthAtLeast(amount).Named("order.can-ship-today");

    private static Spec<Order> Dispatchable =>
        Paid.Named("order.dispatchable", ExplicitName);

    [Fact]
    public void A_composite_named_without_a_name_is_named_after_its_property()
    {
        Assert.Equal("Can ship", NameOf(CanShip));
    }

    [Fact]
    public void A_parameterized_composite_named_without_a_name_is_named_after_its_method()
    {
        Assert.Equal("Can ship today", NameOf(CanShipToday(100m)));
    }

    [Fact]
    public void A_composite_named_without_a_name_keeps_its_id_and_failure_metadata()
    {
        var failure = Assert.Single(CanShip.Check(new Order()).Failures);

        Assert.Equal(CanShipId, failure.RuleId);
        Assert.Equal(CanShipFailure, failure.Message);
        Assert.Equal(CanShipCode, failure.Code);
    }

    [Fact]
    public void A_composite_given_a_name_keeps_it()
    {
        Assert.Equal(ExplicitName, NameOf(Dispatchable));
    }

    [Fact]
    public void A_composite_cannot_be_given_a_blank_name()
    {
        Assert.Throws<ArgumentException>(() => Paid.Named("order.blank", " "));
    }

    [Fact]
    public void A_rule_defined_without_a_name_is_named_after_its_property()
    {
        Assert.Equal("Paid", NameOf(Paid));
    }

    [Fact]
    public void A_multi_word_property_name_becomes_a_sentence_case_name()
    {
        Assert.Equal("Has delivery address", NameOf(HasDeliveryAddress));
    }

    [Fact]
    public void An_acronym_in_a_property_name_keeps_its_capitals()
    {
        Assert.Equal("Is VIP customer", NameOf(IsVIPCustomer));
    }

    [Fact]
    public void A_number_in_a_property_name_becomes_its_own_word()
    {
        Assert.Equal("Paid within 30 days", NameOf(PaidWithin30Days));
    }

    [Fact]
    public void A_parameterized_rule_is_named_after_its_method()
    {
        Assert.Equal("Worth at least", NameOf(WorthAtLeast(100m)));
    }

    [Fact]
    public void A_rule_defined_without_a_name_keeps_its_id_and_failure_message()
    {
        var failure = Assert.Single(Paid.Check(new Order()).Failures);

        Assert.Equal(PaidId, failure.RuleId);
        Assert.Equal(PaidFailure, failure.Message);
    }

    private static string NameOf(Spec<Order> rule) =>
        Assert.Single(rule.Check(new Order()).Failures).Name;

    private sealed record Order(bool Paid = false);
}
