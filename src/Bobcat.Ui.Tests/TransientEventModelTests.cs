using Bobcat.Supervisor.Tests;
using Bobcat.Ui.EventModel;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// bobcat#907: test suites build sample Event Models in scratch folders, and their halves stayed on a
/// developer's console beside real models until someone removed them by hand. A half whose push says
/// it came from a checkout under the system temp folder is transient: listed as such, and forgotten
/// once it is older than the lifetime.
/// </summary>
public class TransientEventModelTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-transient-model-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static string model(string name, string slice)
        => $$"""{ "name": "{{name}}", "slices": [ { "name": "{{slice}}", "pattern": "Command" } ] }""";

    private static readonly string scratch = Path.Combine(Path.GetTempPath(), "clinic-e2e-1234");

    [Fact]
    public void a_root_under_the_temp_folder_is_transient_and_a_real_checkout_is_not()
    {
        EventModelPushOrigin.IsUnderTempFolder(scratch).ShouldBeTrue();
        EventModelPushOrigin.IsUnderTempFolder(Path.GetTempPath()).ShouldBeTrue();
        EventModelPushOrigin.IsUnderTempFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "code", "bank"))
            .ShouldBeFalse();
        EventModelPushOrigin.IsUnderTempFolder(null).ShouldBeFalse();

        if (!OperatingSystem.IsWindows())
        {
            EventModelPushOrigin.IsUnderTempFolder("/tmp/scratch").ShouldBeTrue();
            // A sibling that merely starts with the same letters is not inside it.
            EventModelPushOrigin.IsUnderTempFolder("/tmpfoo/bank").ShouldBeFalse();
        }

        EventModelPushOrigin.From(scratch, null, null)!.IsTransient.ShouldBeTrue();
        EventModelPushOrigin.From(null, "JasperFx/bank", "main")!.IsTransient.ShouldBeFalse();
    }

    [Fact]
    public void a_transient_half_is_listed_as_such_and_forgotten_once_past_its_lifetime()
    {
        var time = new FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);

        store.TryStore(model("Clinic", "BookVisit"), "Clinic-Specs", EventModelPushOrigin.From(scratch, null, null)).ShouldBeNull();
        store.TryStore(model("Bank", "OpenAccount"), "Bank-Specs", EventModelPushOrigin.From("/code/bank", "JasperFx/bank", "main"))
            .ShouldBeNull();

        var listed = store.Models().ToDictionary(m => m.Name);
        listed["Clinic"].Sources.ShouldHaveSingleItem().Transient.ShouldBeTrue();
        listed["Bank"].Sources.ShouldHaveSingleItem().Transient.ShouldBeFalse();

        time.Advance(TimeSpan.FromMinutes(59));
        store.SweepTransient(TimeSpan.FromHours(1)).ShouldBeEmpty();

        time.Advance(TimeSpan.FromMinutes(2));
        store.SweepTransient(TimeSpan.FromHours(1)).ShouldBe(["Clinic"]);

        store.Models().Select(m => m.Name).ShouldBe(["Bank"]);
        store.Read("Clinic").ShouldBeNull();

        // Gone from disk too: a restart does not bring it back.
        new EventModelStore(_dataPath, time).Models().Select(m => m.Name).ShouldBe(["Bank"]);
    }

    [Fact]
    public void a_half_pushed_again_is_kept_from_its_new_push_and_a_zero_lifetime_keeps_everything()
    {
        var time = new FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);
        var origin = EventModelPushOrigin.From(scratch, null, null);

        store.TryStore(model("Clinic", "BookVisit"), "Clinic-Specs", origin);
        time.Advance(TimeSpan.FromMinutes(50));
        store.TryStore(model("Clinic", "BookVisit"), "Clinic-Specs", origin);
        time.Advance(TimeSpan.FromMinutes(20));

        store.SweepTransient(TimeSpan.FromHours(1)).ShouldBeEmpty();
        store.SweepTransient(TimeSpan.Zero).ShouldBeEmpty();
        store.Models().ShouldHaveSingleItem().Name.ShouldBe("Clinic");
    }

    [Fact]
    public void only_the_transient_half_of_a_model_goes()
    {
        var time = new FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);

        store.TryStore(model("Wallets", "CreditWallet"), "default", EventModelPushOrigin.From("/code/wallets", null, null));
        store.TryStore(model("Wallets", "DebitWallet"), "Wallets-Tests", EventModelPushOrigin.From(scratch, null, null));
        time.Advance(TimeSpan.FromHours(2));

        store.SweepTransient(TimeSpan.FromHours(1)).ShouldBe(["Wallets"]);
        store.Models().ShouldHaveSingleItem().Sources.ShouldHaveSingleItem().Source.ShouldBe("default");
    }

    [Fact]
    public void the_lifetime_is_the_configuration_key_then_the_variable_then_an_hour()
    {
        TransientEventModelSweep.LifetimeFrom(10, "30").ShouldBe(TimeSpan.FromMinutes(10));
        TransientEventModelSweep.LifetimeFrom(null, "30").ShouldBe(TimeSpan.FromMinutes(30));
        TransientEventModelSweep.LifetimeFrom(null, "0").ShouldBe(TimeSpan.Zero);
        TransientEventModelSweep.LifetimeFrom(null, null).ShouldBe(EventModelStore.DefaultTransientLifetime);
        TransientEventModelSweep.LifetimeFrom(null, "soon").ShouldBe(EventModelStore.DefaultTransientLifetime);
    }
}
