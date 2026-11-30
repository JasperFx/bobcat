using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Tests.Runtime;

/// <summary>
/// bobcat#552: the vocabulary a suite writes when a listing asks for it, the way the spec manifest is
/// written (<see cref="SpecManifestTests"/>): only when asked, where the asker nominated, and never at
/// the cost of the suite.
/// </summary>
[Collection("spec-vocabulary")]
public class SpecVocabularyTests : IDisposable
{
    private readonly string? _previousPath = Environment.GetEnvironmentVariable(SpecVocabulary.PathVariable);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "bobcat-spec-vocabulary-" + Guid.NewGuid().ToString("n"));

    public SpecVocabularyTests() => SpecVocabulary.Reset();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(SpecVocabulary.PathVariable, _previousPath);
        SpecVocabulary.Reset();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    // What the generator bakes in: its own JSON, which this type only writes and reads
    private const string Document =
        """
        {"suite":"Shipping.Specs","helpers":[
          {"id":"Shipping.OrderSteps.AnOrderFor(string, int)","keyword":"Given","text":"an order for {customer} of {quantity} items",
           "class":"Shipping.OrderSteps","method":"AnOrderFor","kind":"step","signature":"AnOrderFor(string customer, int quantity = 1)",
           "parameters":[{"name":"customer","type":"string"},{"name":"quantity","type":"int","optional":true}],
           "source":"project","assembly":"Shipping.Specs","calls":3,"specs":2},
          {"id":"Bobcat.CritterStack.CritterStackSpec.GivenEvents<TAggregate>(object, params object[])","keyword":"Given","text":"events",
           "class":"Bobcat.CritterStack.CritterStackSpec","method":"GivenEvents","kind":"vocabulary",
           "signature":"GivenEvents<TAggregate>(object id, params object[] events)","returns":"Task",
           "parameters":[{"name":"id","type":"object"},{"name":"events","type":"object[]","modifier":"params"}],
           "typeParameters":["TAggregate"],"roles":[{"role":"Aggregate","from":"TAggregate"},{"role":"ArrangedEvent","from":"events"}],
           "act":"MessageReceived","trigger":"Http POST","outcome":"Refusal",
           "source":"reference","assembly":"WolverineFx.Bobcat","static":true,"calls":0,"specs":0,
           "somethingANewerGeneratorAdded":true}
        ]}
        """;

    private static readonly System.Reflection.Assembly thisSuite = typeof(SpecVocabularyTests).Assembly;

    [Fact]
    public void nothing_is_written_and_the_document_is_never_built_when_nobody_asked()
    {
        Environment.SetEnvironmentVariable(SpecVocabulary.PathVariable, null);

        var built = false;
        SpecVocabulary.WriteIfRequested(thisSuite, () => { built = true; return Document; }).ShouldBeFalse();

        built.ShouldBeFalse("a suite that was not asked should not load the document");
    }

    [Fact]
    public void it_is_written_where_the_asker_nominated_and_reads_back_whole()
    {
        var path = Path.Combine(_directory, "nested", "vocabulary.json");
        Environment.SetEnvironmentVariable(SpecVocabulary.PathVariable, path);

        SpecVocabulary.WriteIfRequested(thisSuite, () => Document).ShouldBeTrue();

        var vocabulary = SpecVocabulary.Read(path);
        vocabulary.Suite.ShouldBe("Shipping.Specs");
        vocabulary.Helpers.Count.ShouldBe(2);

        var own = vocabulary.Helpers[0];
        own.Id.ShouldBe("Shipping.OrderSteps.AnOrderFor(string, int)");
        own.Keyword.ShouldBe("Given");
        own.Text.ShouldBe("an order for {customer} of {quantity} items");
        own.Class.ShouldBe("Shipping.OrderSteps");
        own.Method.ShouldBe("AnOrderFor");
        own.Kind.ShouldBe(SpecVocabulary.StepKind);
        own.Source.ShouldBe(SpecVocabulary.ProjectSource);
        own.Parameters.ShouldBe(
        [
            new VocabularyParameter("customer", "string"),
            new VocabularyParameter("quantity", "int") { Optional = true }
        ]);
        (own.Calls, own.Specs).ShouldBe((3, 2));
        own.Returns.ShouldBeNull();
        own.Roles.ShouldBeNull();

        var shared = vocabulary.Helpers[1];
        shared.Kind.ShouldBe(SpecVocabulary.VocabularyKind);
        shared.Source.ShouldBe(SpecVocabulary.ReferenceSource);
        shared.Assembly.ShouldBe("WolverineFx.Bobcat");
        shared.Returns.ShouldBe("Task");
        shared.TypeParameters.ShouldBe(["TAggregate"]);
        shared.Parameters[1].Modifier.ShouldBe("params");
        shared.Roles.ShouldBe([new VocabularyRole("Aggregate", "TAggregate"), new VocabularyRole("ArrangedEvent", "events")]);
        shared.Act.ShouldBe("MessageReceived");
        shared.Trigger.ShouldBe("Http POST");
        shared.Outcome.ShouldBe("Refusal");
        shared.Static.ShouldBe(true);
    }

    [Fact]
    public void an_unwritable_path_is_reported_and_never_fails_the_suite()
    {
        Environment.SetEnvironmentVariable(SpecVocabulary.PathVariable, _directory);
        Directory.CreateDirectory(_directory);

        var errors = new StringWriter();
        SpecVocabulary.WriteIfRequested(thisSuite, () => Document, errors).ShouldBeFalse();

        errors.ToString().ShouldStartWith($"Bobcat could not write its vocabulary to '{_directory}'");
    }

    [Fact]
    public void the_entry_assemblys_catalogue_is_the_one_kept_whichever_initializer_ran_first()
    {
        var path = Path.Combine(_directory, "vocabulary.json");
        Environment.SetEnvironmentVariable(SpecVocabulary.PathVariable, path);

        var entry = System.Reflection.Assembly.GetEntryAssembly().ShouldNotBeNull();
        var library = typeof(SpecVocabulary).Assembly;
        var another = typeof(Shouldly.ShouldBeTestExtensions).Assembly;

        // A referenced assembly with specifications of its own registers first...
        SpecVocabulary.WriteIfRequested(library, () => """{"suite":"Library","helpers":[]}""").ShouldBeTrue();

        // ...another one does not replace it...
        SpecVocabulary.WriteIfRequested(another, () => """{"suite":"Another","helpers":[]}""").ShouldBeFalse();
        SpecVocabulary.Read(path).Suite.ShouldBe("Library");

        // ...and the host's does, because its catalogue already holds every helper of what it references
        SpecVocabulary.WriteIfRequested(entry, () => """{"suite":"Host","helpers":[]}""").ShouldBeTrue();
        SpecVocabulary.Read(path).Suite.ShouldBe("Host");

        SpecVocabulary.WriteIfRequested(library, () => """{"suite":"Library","helpers":[]}""").ShouldBeFalse();
        SpecVocabulary.Read(path).Suite.ShouldBe("Host");
    }

    [Fact]
    public void a_vocabulary_round_trips_through_its_own_json()
    {
        var vocabulary = SpecVocabulary.FromJson(Document).ShouldNotBeNull();

        var again = SpecVocabulary.FromJson(vocabulary.ToJson()).ShouldNotBeNull();

        again.Suite.ShouldBe(vocabulary.Suite);
        again.Helpers.Select(x => x.Id).ShouldBe(vocabulary.Helpers.Select(x => x.Id));
        again.Helpers[1].Roles.ShouldBe(vocabulary.Helpers[1].Roles);

        // Nothing a helper does not say is written: no null members
        vocabulary.ToJson().ShouldNotContain("null");
    }
}
