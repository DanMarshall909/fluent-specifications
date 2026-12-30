using FluentSpecifications;
using static FluentSpecifications.Generator.IntegrationTests.AmbientRules;
using Xunit;

namespace FluentSpecifications.Generator.IntegrationTests;

// Pins the consequence of reading ambient state while a rule property builds its
// expression, which the specification forbids.
public sealed class RuleCachingTests
{
    [Fact]
    public void A_rule_property_that_reads_ambient_state_is_frozen_at_first_connector_use()
    {
        AmbientTenant.Current = 1;
        var candidate = new Ticket(TenantId: 2);
        Assert.False(Open.And.InCurrentTenant.Matches(candidate));

        AmbientTenant.Current = 2;

        Assert.True(InCurrentTenant.Matches(candidate));
        Assert.False(Open.And.InCurrentTenant.Matches(candidate));
    }

    [Fact]
    public void A_value_passed_as_an_argument_is_read_every_time()
    {
        var candidate = new Ticket(TenantId: 2);

        Assert.False(Open.And.InTenant(1).Matches(candidate));
        Assert.True(Open.And.InTenant(2).Matches(candidate));
    }
}

public sealed record Ticket(int TenantId, bool Closed = false);

public static class AmbientTenant
{
    public static int Current { get; set; }
}

[SpecificationSet<Ticket>]
public static partial class AmbientRules
{
    public static Spec<Ticket> Open =>
        Spec.Define<Ticket>("ticket.open", "Open", ticket => !ticket.Closed);

    public static Spec<Ticket> InCurrentTenant
    {
        get
        {
            var tenant = AmbientTenant.Current;
            return InTenant(tenant);
        }
    }

    public static Spec<Ticket> InTenant(int tenant) =>
        Spec.Define<Ticket>("ticket.in-tenant", "In tenant", ticket => ticket.TenantId == tenant);
}
