using JasperFx.Events.EventModeling;
using Shouldly;
using static Bobcat.Generators.Tests.ProjectedEventModelRoleTests;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#955: Bobcat.Xunit's <c>[BobcatSpec]</c> and <c>[BobcatTheory]</c> take the compiler-filled
/// <c>[CallerFilePath]</c> / <c>[CallerLineNumber]</c> pair (#403), so even a bare <c>[BobcatSpec]</c> has two
/// constructor arguments in its <c>AttributeData</c>. The manifest read any constructor argument as a slice binding,
/// so a bare one, or one stating only a <c>Rule</c>, replaced its class's <c>[BobcatSlice]</c> with no slice at all,
/// and a spec with no command act dropped out of the manifest. Only a <c>typeof(…)</c> names a slice, which is how the
/// Event Model fold has always read it.
/// </summary>
public class SpecificationManifestSliceBindingTests
{
    // Bobcat.Xunit's two attributes with their real constructors. The stand-ins elsewhere in these tests declare a
    // parameterless constructor, which is why none of them could show this: the compiler fills the caller pair in
    private const string Attributes =
        """
        namespace Vocab
        {
            using System.Runtime.CompilerServices;

            public class BobcatSpecAttribute : FactAttribute
            {
                public BobcatSpecAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) { }
                public BobcatSpecAttribute(Type sliceType, [CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) { }
                public string? SliceName { get; set; }
                public Type? SliceType { get; set; }
                public string? Domain { get; set; }
                public string? TriggeredBy { get; set; }
                public string? Rule { get; set; }
                public bool Pending { get; set; }
            }

            public class BobcatTheoryAttribute : global::Xunit.TheoryAttribute
            {
                public BobcatTheoryAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) { }
                public BobcatTheoryAttribute(Type sliceType, [CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) { }
                public string? SliceName { get; set; }
                public Type? SliceType { get; set; }
                public string? Rule { get; set; }
            }
        }

        """;

    private const string Balance = "The balance is the sum of the deposits";
    private const string Tier = "A statement shows the account's tier";

    private const string ViewSpecs =
        """
        [BobcatFeature("Account summary")]
        [BobcatSlice(SliceType = typeof(AccountSummary))]
        public class account_summary : ScenarioBase
        {
            [BobcatSpec]
            public async Task a_deposit_raises_the_balance()
            {
                await GivenEvents<Account>(Guid.Empty, new FundsDeposited(Guid.Empty, 10m));
                await ThenReadModel<AccountSummary>(Guid.Empty);
            }

            [BobcatSpec(Rule = "The balance is the sum of the deposits")]
            public async Task two_deposits_add_up()
            {
                await GivenEvents<Account>(Guid.Empty, new FundsDeposited(Guid.Empty, 10m), new FundsDeposited(Guid.Empty, 5m));
                await ThenReadModel<AccountSummary>(Guid.Empty);
            }

            [BobcatSpec(TriggeredBy = "a deposit")]
            public async Task a_trigger_label_names_no_slice() => await ThenReadModel<AccountSummary>(Guid.Empty);

            // What scaffold --pending-specs writes under the class's [BobcatSlice]
            [BobcatSpec(Pending = true)]
            public void a_withdrawal_lowers_the_balance() { }
        }

        """;

    private const string QuerySpecs =
        """
        [BobcatFeature("Statements")]
        [BobcatSlice(SliceName = "Statement lookup")]
        public class statements : ScenarioBase
        {
            [BobcatSpec]
            public async Task a_statement_is_read_back() => await WhenReading<Statement>("/statements/1");

            [BobcatSpec(Rule = "A statement shows the account's tier")]
            public async Task a_new_account_reads_as_standard()
            {
                await GivenEvents<Account>(Guid.Empty, new AccountOpened(Guid.Empty, "Ann"));
                await WhenReading<Statement>("/statements/1");
            }
        }

        """;

    private const string TranslationSpecs =
        """
        [BobcatFeature("Payments")]
        [BobcatSlice(SliceName = "Payment translation", Pattern = "Translation")]
        public class payments : ScenarioBase
        {
            [BobcatSpec]
            public async Task a_settled_payment_is_deposited()
            {
                await WhenReceived(new Deposit(Guid.Empty, 10m));
                ThenEvents(typeof(FundsDeposited));
            }
        }

        """;

    private const string TheorySpecs =
        """
        [BobcatFeature("Statements by tier")]
        [BobcatSlice(SliceType = typeof(Statement))]
        public class statements_by_tier : ScenarioBase
        {
            [BobcatTheory]
            [InlineData(Tier.Gold)]
            public async Task a_statement_shows_the_tier(Tier tier) => await ThenReadModel<Statement>(Guid.Empty);

            [BobcatTheory(Rule = "A statement shows the account's tier")]
            [InlineData(Tier.Standard)]
            public async Task a_standard_account_reads_as_standard(Tier tier) => await ThenReadModel<Statement>(Guid.Empty);
        }

        """;

    private const string RebindingSpecs =
        """
        [BobcatFeature("Rebinding")]
        [BobcatSlice(SliceType = typeof(AccountSummary))]
        public class rebinding : ScenarioBase
        {
            [BobcatSpec(typeof(Deposit))]
            public async Task a_type_rebinds() => await WhenReceived(new Deposit(Guid.Empty, 1m));

            [BobcatSpec(SliceName = "Opening")]
            public async Task a_name_rebinds() => await WhenReceived(new OpenAccount(Guid.Empty, "Ann"));

            [BobcatSpec(SliceType = typeof(Statement))]
            public async Task a_named_type_rebinds() => await ThenReadModel<Statement>(Guid.Empty);

            [BobcatTheory(typeof(Deposit))]
            [InlineData(1)]
            public async Task a_theory_rebinds(int amount) => await WhenReceived(new Deposit(Guid.Empty, amount));
        }

        """;

    // The fold reads Domain (and Chapter and Pattern) on a method as a whole rebinding, so the manifest must as well
    private const string DomainSpecs =
        """
        [BobcatFeature("Billing")]
        [BobcatSlice(SliceType = typeof(AccountSummary))]
        public class billing : ScenarioBase
        {
            [BobcatSpec(Domain = "Billing")]
            public async Task a_deposit_is_billed() => await WhenReceived(new Deposit(Guid.Empty, 1m));
        }

        """;

    [Fact]
    public void a_bare_spec_and_one_stating_only_prose_keep_the_class_slice_of_a_view()
    {
        var (bindings, fold) = read(ViewSpecs);

        bindings.Keys.ShouldBe(
        [
            "Account summary/a deposit raises the balance",
            "Account summary/two deposits add up",
            "Account summary/a trigger label names no slice",
            "Account summary/a withdrawal lowers the balance"
        ], ignoreOrder: true);
        bindings.Values.ShouldAllBe(x => x.SliceName == "AccountSummary" && x.CommandType == null);
        bindings["Account summary/two deposits add up"].Rule.ShouldBe(Balance);

        // The Event Model fold always read them this way
        fold.Values.ShouldAllBe(x => x == "AccountSummary");
    }

    [Fact]
    public void a_query_spec_keeps_the_slice_its_class_names_by_name()
    {
        var (bindings, fold) = read(QuerySpecs);

        bindings.Count.ShouldBe(2);
        bindings.Values.ShouldAllBe(x => x.SliceName == "Statement lookup" && x.CommandType == null);
        bindings["Statements/a new account reads as standard"].Rule.ShouldBe(Tier);
        fold.Values.ShouldAllBe(x => x == "Statement lookup");
    }

    [Fact]
    public void a_spec_with_a_command_act_keeps_the_slice_name_and_not_only_the_inferred_command()
    {
        var (bindings, fold) = read(TranslationSpecs);

        var binding = bindings.Values.ShouldHaveSingleItem();
        binding.SliceName.ShouldBe("Payment translation");
        binding.CommandType.ShouldNotBeNull().Name.ShouldBe("Deposit");
        fold.Values.ShouldHaveSingleItem().ShouldBe("Payment translation");
    }

    [Fact]
    public void a_bare_theory_and_one_stating_only_a_rule_keep_the_class_slice()
    {
        var (bindings, fold) = read(TheorySpecs);

        bindings.Count.ShouldBe(2);
        bindings.Values.ShouldAllBe(x => x.SliceName == "Statement");
        bindings["Statements by tier/a standard account reads as standard"].Rule.ShouldBe(Tier);
        fold.Values.ShouldAllBe(x => x == "Statement");
    }

    [Fact]
    public void a_method_naming_a_slice_still_replaces_the_class_binding()
    {
        var (bindings, fold) = read(RebindingSpecs);

        bindings.ToDictionary(x => x.Key, x => x.Value.SliceName).ShouldBe(new Dictionary<string, string?>
        {
            ["Rebinding/a type rebinds"] = "Deposit",
            ["Rebinding/a name rebinds"] = "Opening",
            ["Rebinding/a named type rebinds"] = "Statement",
            ["Rebinding/a theory rebinds"] = "Deposit"
        }, ignoreOrder: true);
        fold.ShouldBe(bindings.ToDictionary(x => x.Key, x => x.Value.SliceName!), ignoreOrder: true);
    }

    [Fact]
    public void a_method_stating_only_a_domain_still_replaces_the_class_binding_as_the_fold_does()
    {
        var (bindings, fold) = read(DomainSpecs);

        var binding = bindings.Values.ShouldHaveSingleItem();
        binding.SliceName.ShouldBeNull();
        binding.Domain.ShouldBe("Billing");
        binding.CommandType.ShouldNotBeNull().Name.ShouldBe("Deposit");
        fold.Values.ShouldHaveSingleItem().ShouldNotBe("AccountSummary");
    }

    [Fact]
    public void the_manifest_puts_every_spec_on_the_slice_the_event_model_does()
    {
        var (bindings, fold) = read(ViewSpecs + QuerySpecs + TranslationSpecs + TheorySpecs + RebindingSpecs);

        // A pending spec is on its slice as a hotspot, not a specification, so the fold has every other one
        fold.Keys.ShouldBe(bindings.Keys.Where(x => x != "Account summary/a withdrawal lowers the balance"), ignoreOrder: true);
        foreach (var (identity, slice) in fold) bindings[identity].SliceName.ShouldBe(slice, identity);
    }

    private static (Dictionary<string, SpecificationBindingDescriptor> Bindings, Dictionary<string, string> Fold) read(string specs)
    {
        var outcome = GeneratorHarness.Run(SpecificationBodyTests.Usings + SpecificationBodyTests.Domain
                                           + SpecificationBodyTests.Vocabulary + Attributes + specs);
        outcome.CompilationErrors.ShouldBeEmpty();
        var assembly = load(outcome);

        var bindings = JasperFx.Events.EventModeling.SpecificationManifest.In(assembly).ToDictionary(x => x.Identity);
        var fold = GeneratedEventModel.For(assembly)!.Slices
            .SelectMany(slice => slice.Specifications.Select(spec => (spec.Identity, slice.Name)))
            .ToDictionary(x => x.Identity, x => x.Name);
        return (bindings, fold);
    }
}
