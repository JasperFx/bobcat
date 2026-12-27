using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// A static step helper is intercepted by a method with no receiver, calling it through its type. It used
/// to be given one like an instance helper's, which failed the CONSUMER's build in a generated file:
/// CS0721 when the helper's class is static, CS9144 and CS0176 when it is not.
/// </summary>
public class StaticStepHelperTests
{
    private static string compiles(string helpers, string body, int interceptors)
    {
        var outcome = GeneratorHarness.Run(
            $$"""
            using System.Threading.Tasks;
            using Bobcat;

            namespace Shop;

            public sealed class FactAttribute : System.Attribute;
            public record Store(string Name);

            {{helpers}}

            [BobcatFeature("Orders")]
            public class order_specs
            {
                [Fact]
                public async Task an_order()
                {
                    await Task.CompletedTask;
                    {{body}}
                }
            }
            """);

        var code = outcome.GeneratedSource("BobcatStepInterceptors");

        // That something was intercepted at all: a compile check over an empty file passes.
        var applications = code.Split("[global::System.Runtime.CompilerServices.InterceptsLocationAttribute(").Length - 1;
        applications.ShouldBe(interceptors, code);
        outcome.CompilationErrors.ShouldBeEmpty(code);

        return code;
    }

    [Theory]
    [InlineData("static class")]
    [InlineData("class")]
    public void every_return_shape_on_a_static_or_an_ordinary_class(string kind)
    {
        var code = compiles(
            $$"""
            public {{kind}} OrderSteps
            {
                [Given("an order for {customer}")]
                public static void AnOrder(string customer) { }

                [Given("a store")]
                public static Store AStore() => new("main");

                [When("it ships")]
                public static Task ItShips() => Task.CompletedTask;

                [Check("it is paid")]
                public static bool IsPaid(int lines = 2) => true;

                [Check("it is on hold")]
                public static Task<bool> IsOnHold() => Task.FromResult(true);

                [Given("the event {event}")]
                public static T Appended<T>(T @event) where T : class => @event;
            }
            """,
            """
            OrderSteps.AnOrder("Ann");
            var store = OrderSteps.AStore();
            await OrderSteps.ItShips();
            OrderSteps.IsPaid();
            await OrderSteps.IsOnHold();
            OrderSteps.Appended(store);
            """,
            interceptors: 6);

        code.ShouldContain("global::Shop.OrderSteps.AnOrder(customer)");
        code.ShouldContain("""new("customer", customer)""");
        code.ShouldNotContain("__bobcatReceiver");
    }

    [Fact]
    public void an_extension_helper_called_either_way()
    {
        // The receiver is an ordinary parameter of the declaration, so a placeholder may name it.
        var code = compiles(
            """
            public static class StoreSteps
            {
                [Then("{store} holds {count} orders")]
                public static void Holds(this Store store, int count) { }

                [Given("{item} is saved with {rows}")]
                public static T Saved<T>(this T item, StepTable rows) where T : class => item;
            }
            """,
            """"
            var store = new Store("main");
            store.Holds(3);
            StoreSteps.Holds(store, 3);
            store.Saved("""
                | sku |
                | a   |
                """);
            """",
            interceptors: 3);

        code.ShouldContain("this global::Shop.Store store, int count)");
        code.ShouldContain("""new("store", store), new("count", count)""");
        code.ShouldContain("""new("item", item), new("rows", rows)""");
    }

    [Fact]
    public void a_helper_with_out_ref_and_in_parameters()
    {
        var code = compiles(
            """
            public class Orders
            {
                [Given("an order for {customer}")]
                public void AnOrder(string customer, out int id) => id = 1;

                [When("{count} lines are added")]
                public static bool Added(ref int count, in Store store, ref readonly int max) => ++count < max;
            }
            """,
            """
            new Orders().AnOrder("Ann", out var id);
            var max = 4;
            Orders.Added(ref id, new Store("main"), in max);
            """,
            interceptors: 2);

        code.ShouldContain("AnOrder(customer, out id)");
        code.ShouldContain("global::Shop.Orders.Added(ref count, in store, in max)");
    }

    [Fact]
    public void a_static_helper_on_a_generic_class()
        => compiles(
            """
            public static class Streams<TId> where TId : notnull
            {
                [Given("the stream {id}")]
                public static void Started(TId id) { }

                [Given("{id} with {event}")]
                public static void Appended<T>(TId id, T @event) where T : class { }
            }
            """,
            """
            Streams<int>.Started(4);
            Streams<string>.Appended("a", new Store("main"));
            """,
            interceptors: 2);

    [Fact]
    public void a_helper_imported_with_using_static_or_written_in_the_test_class()
    {
        var outcome = GeneratorHarness.Run(
            """
            using Bobcat;
            using static Shop.OrderSteps;

            namespace Shop
            {
                public sealed class FactAttribute : System.Attribute;

                public static class OrderSteps
                {
                    [Given("an order")]
                    public static void AnOrder() { }
                }

                [BobcatFeature("Orders")]
                public class order_specs
                {
                    [When("it ships")]
                    internal static void ItShips() { }

                    [Fact]
                    public void an_order()
                    {
                        AnOrder();
                        ItShips();
                    }
                }
            }
            """);

        var code = outcome.GeneratedSource("BobcatStepInterceptors");
        code.ShouldContain("global::Shop.OrderSteps.AnOrder()");
        code.ShouldContain("global::Shop.order_specs.ItShips()");
        outcome.CompilationErrors.ShouldBeEmpty(code);
    }
}
