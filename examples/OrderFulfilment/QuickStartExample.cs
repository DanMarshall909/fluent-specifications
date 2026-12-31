using FluentSpecifications;

namespace FluentSpecifications.Examples.OrderFulfilment;

public sealed record QuickStartOrder(bool Paid, bool Priority);

[SpecificationSet<QuickStartOrder>]
public static partial class QuickStartRules
{
    public static Spec<QuickStartOrder> Paid =>
        Spec.For<QuickStartOrder>(
            "quick-start-order.paid",
            order => order.Paid);

    public static Spec<QuickStartOrder> Priority =>
        Spec.For<QuickStartOrder>(
            "quick-start-order.priority",
            order => order.Priority);
}

public static class QuickStartExample
{
    public static Spec<QuickStartOrder> Ready =>
        QuickStartRules.Paid.And.Priority;

    public static bool ShouldShip(QuickStartOrder order) =>
        Ready.Matches(order);
}
