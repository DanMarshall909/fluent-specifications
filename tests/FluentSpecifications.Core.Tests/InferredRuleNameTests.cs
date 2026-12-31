using FluentSpecifications;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed class InferredRuleNameTests
{
    private const string PaidId = "order.paid";
    private const string PaidFailure = "Payment has not been received.";

    private static Spec<Order> Paid =>
        Spec.Define<Order>(PaidId, order => order.Paid, PaidFailure);

    private static Spec<Order> HasDeliveryAddress =>
        Spec.Define<Order>("order.has-delivery-address", order => order.Paid);

    private static Spec<Order> IsVIPCustomer =>
        Spec.Define<Order>("order.is-vip-customer", order => order.Paid);

    private static Spec<Order> PaidWithin30Days =>
        Spec.Define<Order>("order.paid-within-30-days", order => order.Paid);

    private static Spec<Order> WorthAtLeast(decimal amount) =>
        Spec.Define<Order>("order.worth-at-least", order => amount >= 0 && order.Paid);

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
