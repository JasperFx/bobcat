using System.Collections.Immutable;
using JasperFx.Events.EventModeling;
using Shouldly;
using static Bobcat.Generators.Tests.ProjectedEventModelRoleTests;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#575: a projected specification claims an Example Mapping rule with <c>Rule = "…"</c> on its
/// <c>[BobcatSpec]</c> / <c>[BobcatTheory]</c> / <c>[BobcatSlice]</c>, or takes its class's <c>[BobcatSlice(Rule = "…")]</c>
/// as a default. The generator puts the claim on the generated <c>SpecificationDescriptor.Rule</c>, the manifest's
/// <c>SpecificationBindingDescriptor.Rule</c> (JasperFx 3.19, jasperfx#1307), the body's <c>Rule</c> when a body is
/// emitted, and the <c>DeclaredSteps.Bind</c> call the spec manifest and the <c>Rule</c> trait read.
/// </summary>
public class SpecificationRuleTests
{
    private const string Withdrawals = "Cannot withdraw more than the balance";
    private const string Frozen = "A frozen account refuses every deposit";

    // Bobcat.Xunit's attribute, as far as these compilations need: the generator matches it by name
    private const string SpecAttribute =
        """
        namespace Vocab
        {
            public class BobcatSpecAttribute : FactAttribute
            {
                public BobcatSpecAttribute() { }
                public BobcatSpecAttribute(Type slice) { }
                public string? SliceName { get; set; }
                public string? Rule { get; set; }
                public bool Pending { get; set; }
            }

            public class BobcatScenarioAttribute : Attribute { }
        }

        """;

    private const string Specs =
        """
        [BobcatFeature("Accounts")]
        public class accounts : ScenarioBase
        {
            [BobcatSpec(typeof(Deposit), Rule = "Cannot withdraw more than the balance")]
            public async Task a_deposit_is_credited()
            {
                await GivenEvents<Account>(Guid.Empty, new AccountOpened(Guid.Empty, "Ann"));
                await WhenReceived(new Deposit(Guid.Empty, 10m));
                ThenEvents(typeof(FundsDeposited));
            }

            [BobcatSpec(typeof(Deposit))]
            public async Task a_second_deposit_is_credited()
            {
                await WhenReceived(new Deposit(Guid.Empty, 20m));
                ThenEvents(typeof(FundsDeposited));
            }
        }
        """;

    [Fact]
    public void a_method_rule_reaches_the_binding_the_descriptor_and_the_body_alike()
    {
        var assembly = compile(Specs);

        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity);
        var claimed = bindings["Accounts/a deposit is credited"];
        claimed.Rule.ShouldBe(Withdrawals);
        claimed.Body.ShouldNotBeNull().Rule.ShouldBe(Withdrawals);
        bindings["Accounts/a second deposit is credited"].Rule.ShouldBeNull();

        var described = GeneratedEventModel.For(assembly)!.Slices.ShouldHaveSingleItem().Specifications.ToDictionary(x => x.Identity);
        described["Accounts/a deposit is credited"].Rule.ShouldBe(Withdrawals);
        described["Accounts/a deposit is credited"].Body.ShouldNotBeNull().Rule.ShouldBe(Withdrawals);
        described["Accounts/a second deposit is credited"].Rule.ShouldBeNull();
    }

    [Fact]
    public void the_class_default_is_claimed_by_every_spec_on_its_slice_and_a_method_rule_wins()
    {
        var assembly = compile(
            """
            [BobcatFeature("Accounts")]
            [BobcatSlice(SliceType = typeof(Deposit), Rule = "  Cannot withdraw more than the balance  ")]
            public class accounts : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task restating_the_slice_keeps_the_default() => await WhenReceived(new Deposit(Guid.Empty, 1m));

                [Fact, BobcatScenario]
                public async Task stating_nothing_keeps_the_default() => await WhenReceived(new Deposit(Guid.Empty, 2m));

                [BobcatSpec(typeof(Deposit), Rule = "A frozen account refuses every deposit")]
                public async Task its_own_rule_wins() => await WhenReceived(new Deposit(Guid.Empty, 3m));

                [BobcatSpec(typeof(OpenAccount))]
                public async Task another_slice_takes_no_default() => await WhenReceived(new OpenAccount(Guid.Empty, "Ann"));
            }
            """);

        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity, x => x.Rule);
        bindings["Accounts/restating the slice keeps the default"].ShouldBe(Withdrawals);
        bindings["Accounts/stating nothing keeps the default"].ShouldBe(Withdrawals);
        bindings["Accounts/its own rule wins"].ShouldBe(Frozen);
        bindings["Accounts/another slice takes no default"].ShouldBeNull();

        // The Event Model fold reads the same claims
        var described = GeneratedEventModel.For(assembly)!.Slices.SelectMany(x => x.Specifications).ToDictionary(x => x.Identity, x => x.Rule);
        described.ShouldBe(bindings!, ignoreOrder: true);
    }

    [Fact]
    public void a_class_stating_only_a_rule_binds_no_slice_and_defaults_every_spec()
    {
        var assembly = compile(
            """
            [BobcatFeature("Accounts")]
            [BobcatSlice(Rule = "Cannot withdraw more than the balance")]
            public class accounts : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit))]
                public async Task a_deposit() => await WhenReceived(new Deposit(Guid.Empty, 1m));

                [BobcatSpec(typeof(OpenAccount))]
                public async Task an_opening() => await WhenReceived(new OpenAccount(Guid.Empty, "Ann"));
            }
            """);

        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity);
        bindings.Values.ShouldAllBe(x => x.Rule == Withdrawals);
        bindings["Accounts/a deposit"].SliceName.ShouldBe("Deposit");
        bindings["Accounts/an opening"].SliceName.ShouldBe("OpenAccount");
    }

    [Fact]
    public void a_method_attribute_stating_only_a_rule_keeps_the_class_binding()
    {
        var assembly = compile(
            """
            [BobcatFeature("Accounts")]
            [BobcatSlice(SliceType = typeof(Deposit))]
            public class accounts : ScenarioBase
            {
                [Fact, BobcatScenario, BobcatSlice(Rule = "Cannot withdraw more than the balance")]
                public async Task a_deposit() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }
            """);

        var binding = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ShouldHaveSingleItem();
        binding.SliceName.ShouldBe("Deposit");
        binding.Rule.ShouldBe(Withdrawals);
        GeneratedEventModel.For(assembly)!.Slices.ShouldHaveSingleItem().Name.ShouldBe("Deposit");
    }

    [Fact]
    public void a_constant_names_the_rule()
    {
        var assembly = compile(
            """
            public static class Rules { public const string Balance = "Cannot withdraw more than the balance"; }

            [BobcatFeature("Accounts")]
            public class accounts : ScenarioBase
            {
                [BobcatSpec(typeof(Deposit), Rule = Rules.Balance)]
                public async Task a_deposit() => await WhenReceived(new Deposit(Guid.Empty, 1m));
            }
            """);

        JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ShouldHaveSingleItem().Rule.ShouldBe(Withdrawals);
        GeneratedEventModel.For(assembly)!.Slices.Single().Specifications.Single().Rule.ShouldBe(Withdrawals);
    }

    [Fact]
    public void the_claim_meets_the_rules_a_model_declares()
    {
        var assembly = compile(Specs);
        var specified = GeneratedEventModel.For(assembly)!;

        // The model as a definition declares two rules; the specs claim one of them
        var declared = new EventModelDescriptor(specified.Name, new[]
        {
            new EventModelSliceDescriptor("Deposit", null, null, null, null,
                Array.Empty<JasperFx.Descriptors.TypeDescriptor>(), Array.Empty<JasperFx.Descriptors.TypeDescriptor>(),
                Array.Empty<JasperFx.Descriptors.TypeDescriptor>())
            {
                Rules = [new RuleDescriptor(Withdrawals), new RuleDescriptor(Frozen)]
            }
        });

        var merged = EventModelDescriptor.Merge(specified.Name, [declared, specified]);
        var slice = merged.Slices.Single(x => x.Name == "Deposit");
        var map = slice.ExampleMap;
        map.Rules.Single(x => x.Text == Withdrawals).Specifications.ShouldBe(["Accounts/a deposit is credited"]);
        map.SpecificationsWithoutRule.ShouldBe(["Accounts/a second deposit is credited"]);
        slice.RuleHotspots.ShouldHaveSingleItem().Rule.ShouldBe(Frozen);
    }

    [Fact]
    public void the_claim_rides_the_binding_into_the_spec_manifest_and_the_rule_trait()
    {
        var outcome = GeneratorHarness.Run(SpecificationBodyTests.Usings + SpecificationBodyTests.Domain
                                           + SpecificationBodyTests.Vocabulary + SpecAttribute + Specs);
        outcome.CompilationErrors.ShouldBeEmpty();

        var registration = outcome.GeneratedSource("DeclaredSteps");
        registration.ShouldContain(
            """DeclaredSteps.Bind("Accounts/a deposit is credited", "accounts", "a_deposit_is_credited", null, "Deposit", null, null, "Command", "Cannot withdraw more than the balance")""");
        // A spec claiming no rule binds exactly as it did before
        registration.ShouldContain(
            """DeclaredSteps.Bind("Accounts/a second deposit is credited", "accounts", "a_second_deposit_is_credited", null, "Deposit", null, null, "Command");""");
    }

    [Fact]
    public void a_jasperfx_without_the_rule_member_carries_the_claim_on_the_body_only()
    {
        // JasperFx 3.18 has SpecificationBody.Rule but neither descriptor's Rule (BobcatGenerator probes for them)
        var slice = new EventModelEmitter.SliceModel { Name = "Deposit", ClassName = "Deposit" };
        slice.Commands.Add("global::Bank.Deposit");
        var body = new SpecificationBodies.Body { Act = new SpecificationBodies.Act("MessageReceived") { Subject = "Deposit" } };
        slice.Specifications.Add(("Accounts/a deposit is credited", new List<string>(), body, Withdrawals));
        slice.Specifications.Add(("Accounts/a bare claim", new List<string>(), null, Withdrawals));

        var older = EventModelEmitter.EmitSource("Specs", null, [slice], new EventModelEmitter.Contract { Body = true });
        older.ShouldNotContain($"}} {{ Rule = \"{Withdrawals}\"");
        older.ShouldContain($"SpecificationBody {{ Rule = \"{Withdrawals}\"");

        var latest = EventModelEmitter.EmitSource("Specs", null, [slice]);
        latest.ShouldContain($"{{ Rule = \"{Withdrawals}\", Body = new global::JasperFx.Events.EventModeling.SpecificationBody {{ Rule = \"{Withdrawals}\"");
        latest.ShouldContain($"SpecificationDescriptor(\"Accounts/a bare claim\", global::System.Array.Empty<global::JasperFx.Descriptors.TypeDescriptor>()) {{ Rule = \"{Withdrawals}\" }}");

        var feature = new SpecificationManifest.Feature("Accounts",
            [new SpecificationManifest.Binding("Accounts/a deposit is credited", null, "Deposit", null, null, ImmutableArray<string>.Empty, body, Withdrawals)]);
        var olderManifest = SpecificationManifest.Emit([feature], carriesResolvedTypes: true, carriesBody: true);
        olderManifest.ShouldNotContain($"SliceName = \"Deposit\", Rule =");
        olderManifest.ShouldContain($"SpecificationBody {{ Rule = \"{Withdrawals}\"");
        SpecificationManifest.Emit([feature], true, true, carriesRule: true)
            .ShouldContain($"SliceName = \"Deposit\", Rule = \"{Withdrawals}\"");
    }

    private static System.Reflection.Assembly compile(string specs)
    {
        var outcome = GeneratorHarness.Run(SpecificationBodyTests.Usings + SpecificationBodyTests.Domain
                                           + SpecificationBodyTests.Vocabulary + SpecAttribute + specs);
        outcome.CompilationErrors.ShouldBeEmpty();
        return load(outcome);
    }
}
