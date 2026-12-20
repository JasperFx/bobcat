using System.Text;
using System.Text.Json;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#967: a specification read from its source for review, with nothing run. The goldens are the
/// specification as a reviewer reads it, so a change in what the generator follows shows as a change in
/// the prose rather than in a JSON shape.
/// </summary>
public class SpecReviewTests
{
    private const string Domain =
        """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Bobcat;
        using Wolverine.Bobcat;
        using ShoppingCart;
        using Xunit;
        using static Bobcat.Specifications;
        using static ShoppingCart.Specs.Givens.CartEvents;
        using static ShoppingCart.Specs.Givens.ProductEvents;
        using Bobcat.Xunit;

        // Bobcat.Xunit's attributes, as far as the generator needs them: it matches them by name
        namespace Bobcat.Xunit
        {
            public class BobcatSpecAttribute : global::Xunit.FactAttribute
            {
                public string? Rule { get; set; }
                public bool Pending { get; set; }
            }

            public class BobcatTheoryAttribute : global::Xunit.TheoryAttribute { }
        }

        namespace ShoppingCart
        {
            public record CartCreated(Guid CartId);
            public record ItemAdded(Guid CartId, Guid ItemId, Guid ProductId, string? Description, decimal Price);
            public record CartSubmitted(Guid CartId, List<OrderedProduct> OrderedProducts, decimal TotalPrice);
            public record OrderedProduct(Guid ProductId, decimal Price);
            public record InventoryChanged(Guid ProductId, int Inventory);
            public record RoomNumber(int Value);
            public record RoomAdded(int RoomNumber, string RoomType);
            public record AddItem(Guid CartId, Guid ItemId, Guid ProductId, string Description, decimal Price);
            public record SubmitCart(Guid CartId);
            public record CartItem(Guid ItemId, Guid ProductId, string Description, decimal Price);
            public record CartItems(Guid Id, List<CartItem> Items, decimal TotalPrice);
            public class Cart { }
            public class Product { }
        }

        namespace ShoppingCart.Specs.Givens
        {
            public static class CartEvents
            {
                public static Specified<CartCreated> Created(Guid cart) => Specifications.Specify<CartCreated>().With(x => x.CartId, cart);

                public static Specified<ItemAdded> Added(Guid cart, Guid? item = null, Guid? product = null, decimal price = 10m)
                    => Specifications.Specify<ItemAdded>()
                        .With(x => x.CartId, cart)
                        .With(x => x.ItemId, item ?? Guid.NewGuid())
                        .With(x => x.ProductId, product ?? Guid.NewGuid())
                        .With(x => x.Price, price);

                public static Specified<CartSubmitted> Submitted(Guid cart, params OrderedProduct[] ordered)
                {
                    var submitted = Specifications.Specify<CartSubmitted>().With(x => x.CartId, cart);
                    return ordered.Length == 0
                        ? submitted
                        : submitted.With(x => x.OrderedProducts, ordered.ToList()).With(x => x.TotalPrice, ordered.Sum(x => x.Price));
                }
            }

            public static class ProductEvents
            {
                public static Specified<InventoryChanged> Stock(Guid product, int inventory)
                    => Specifications.Specify<InventoryChanged>().With(x => x.ProductId, product).With(x => x.Inventory, inventory);
            }
        }
        """;

    private const string Specs =
        """
        namespace ShoppingCart.Specs
        {
            [BobcatFeature("AddItem")]
            [BobcatSlice(SliceType = typeof(AddItem))]
            public class add_item_specs : WolverineHttpSpec
            {
                private readonly Guid theCart = Guid.NewGuid();
                private readonly Guid theProduct = Guid.NewGuid();

                private Specified<AddItem> AddingTheProduct(Guid item) => Specify<AddItem>()
                    .With(x => x.CartId, theCart)
                    .With(x => x.ItemId, item)
                    .With(x => x.ProductId, theProduct)
                    .With(x => x.Description, "Coffee mug")
                    .With(x => x.Price, 10m);

                private Specified<ItemAdded> AddedTheProduct(Guid item) => Added(theCart, item, theProduct);

                [BobcatSpec]
                public async Task an_item_is_added_to_an_existing_cart()
                {
                    var first = Guid.NewGuid();
                    var second = Guid.NewGuid();
                    await GivenContext<Product>(theProduct, Stock(theProduct, 5));
                    await GivenEvents<Cart>(theCart, Created(theCart), AddedTheProduct(first));

                    await WhenPosted(AddingTheProduct(second), "/api/add-item");

                    ThenEvents(AddedTheProduct(second));
                }

                [BobcatSpec(Rule = "A cart holds at most 3 items")]
                public async Task a_fourth_item_is_refused()
                {
                    await GivenContext<Product>(theProduct, Stock(theProduct, 5));
                    await GivenEvents<Cart>(theCart,
                        Created(theCart),
                        AddedTheProduct(Guid.NewGuid()),
                        AddedTheProduct(Guid.NewGuid()),
                        AddedTheProduct(Guid.NewGuid()));

                    await WhenPosted(AddingTheProduct(Guid.NewGuid()), "/api/add-item");

                    ThenRefusedWith("The cart already holds 3 items");
                    ThenNoEvents();
                }

                [BobcatSpec]
                public async Task submitting_names_the_products()
                {
                    await GivenEvents<Cart>(theCart, Created(theCart), Submitted(theCart, new OrderedProduct(theProduct, 10m)));
                    ThenStreamIsStarted<Cart>(theCart);
                }
            }

            [BobcatFeature("GET /api/cart-items/{id}")]
            public class get_cart_items_specs : WolverineHttpSpec
            {
                [BobcatSpec]
                public async Task the_customer_sees_the_items_in_the_cart()
                {
                    var theCart = Guid.NewGuid();
                    var theItem = Guid.NewGuid();
                    var theProduct = Guid.NewGuid();

                    await GivenEvents<Cart>(theCart, Created(theCart), Added(theCart, theItem, theProduct, 10m).With(x => x.Description, "mug"));

                    ThenMatches(await WhenReading<CartItems>("/api/cart-items/{id}", theCart), Specify<CartItems>()
                        .With(x => x.Id, theCart)
                        .With(x => x.Items, Expect.Exactly(new CartItem(theItem, theProduct, "mug", 10m)))
                        .With(x => x.TotalPrice, 10m));
                }

                [BobcatSpec]
                public async Task an_unreadable_argument_is_shown_as_written()
                {
                    var products = new[] { Guid.NewGuid(), Guid.NewGuid() };
                    await GivenEvents<Product>(products.First(), Stock(products.Last(), Enumerable.Range(1, 3).Sum()));
                    // Then the stock is whatever it is
                    await ThenSingleReadModel<CartItems>(products.Select(x => x.ToString()).ToList());
                }
            }

            [BobcatFeature("Inventories")]
            public class inventories_specs : WolverineSpec
            {
                [BobcatTheory]
                [InlineData(5)]
                [InlineData(0)]
                public async Task the_reported_inventory_is_kept(int inventory)
                {
                    var theProduct = Guid.NewGuid();
                    await GivenEvents<Product>(theProduct, Stock(theProduct, inventory));
                    await WhenReceived(new SubmitCart(theProduct));
                }

                [BobcatSpec(Pending = true)]
                public void a_pending_spec() { }

                [BobcatSpec]
                public void tagged_events_read_with_their_tags()
                {
                    ThenEvents(
                        Specify<RoomAdded>().With(x => x.RoomNumber, 101).Tagged(new RoomNumber(101)),
                        Tagged(new RoomAdded(102, "suite"), new RoomNumber(102)),
                        Tagged(new RoomAdded(103, "double"), DateTime.UtcNow));
                }
            }
        }
        """;

    private static JsonElement review()
    {
        var outcome = GeneratorHarness.Run(Domain + "\n" + Specs, null, [SpecReviewStandIn.Reference]);
        outcome.CompilationErrors.ShouldBeEmpty();
        return Read(outcome.GeneratedSource("BobcatSpecReview"));
    }

    internal static JsonElement Read(string generated)
    {
        var start = generated.IndexOf("@\"", StringComparison.Ordinal) + 2;
        var end = generated.LastIndexOf("\")]", StringComparison.Ordinal);
        return JsonDocument.Parse(generated[start..end].Replace("\"\"", "\"")).RootElement;
    }

    /// <summary>A specification as the review reads it, one line per step and per grid row.</summary>
    internal static string Prose(JsonElement spec)
    {
        var sb = new StringBuilder();
        sb.Append(spec.GetProperty("id").GetString());
        if (spec.GetProperty("rule").ValueKind == JsonValueKind.String) sb.Append(" [rule: ").Append(spec.GetProperty("rule").GetString()).Append(']');
        if (spec.GetProperty("pending").GetBoolean()) sb.Append(" [pending]");
        sb.AppendLine();

        foreach (var example in spec.GetProperty("examples").EnumerateArray()) sb.Append("  example ").AppendLine(example.GetString());

        foreach (var step in spec.GetProperty("steps").EnumerateArray())
        {
            var indent = new string(' ', 2 + 2 * (step.TryGetProperty("depth", out var depth) ? depth.GetInt32() : 0));
            sb.Append(indent).Append(step.GetProperty("keyword").GetString()).Append(" (").Append(step.GetProperty("kind").GetString()).Append(") ")
                .AppendLine(step.GetProperty("text").GetString());

            if (step.TryGetProperty("grid", out var grid))
            {
                sb.Append(indent).Append("  | ").Append(string.Join(" | ", grid.GetProperty("columns").EnumerateArray().Select(x => x.GetString()))).AppendLine(" |");
                foreach (var row in grid.GetProperty("rows").EnumerateArray())
                    sb.Append(indent).Append("  | ").Append(string.Join(" | ", row.EnumerateArray().Select(x => x.GetString()))).AppendLine(" |");
            }

            if (step.TryGetProperty("unreadable", out var unreadable))
                sb.Append(indent).Append("  unreadable: ").AppendLine(string.Join("; ", unreadable.EnumerateArray().Select(x => x.GetString())));
        }

        return sb.ToString().TrimEnd();
    }

    private static string prose(string id)
        => Prose(review().GetProperty("specs").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id));

    [Fact]
    public void shared_givens_and_helpers_are_followed_with_their_arguments()
    {
        prose("AddItem/an item is added to an existing cart").ShouldBe(
            """
            AddItem/an item is added to an existing cart
              Given (Given) Product #theProduct has already recorded InventoryChanged(ProductId: #theProduct, Inventory: 5)
              And (Given) Cart #theCart has already recorded CartCreated(CartId: #theCart), ItemAdded(CartId: #theCart, ItemId: #first, ProductId: #theProduct, Price: 10)
              When (When) AddItem(CartId: #theCart, ItemId: #second, ProductId: #theProduct, Description: "Coffee mug", Price: 10) is posted to "/api/add-item"
              Then (Then) ItemAdded(CartId: #theCart, ItemId: #second, ProductId: #theProduct, Price: 10) are emitted
            """);
    }

    [Fact]
    public void a_long_list_of_values_moves_to_a_grid_as_it_does_at_run_time()
    {
        prose("AddItem/a fourth item is refused").ShouldBe(
            """
            AddItem/a fourth item is refused [rule: A cart holds at most 3 items]
              Given (Given) Product #theProduct has already recorded InventoryChanged(ProductId: #theProduct, Inventory: 5)
              And (Given) Cart #theCart has already recorded CartCreated, ItemAdded, ItemAdded, ItemAdded
                | event | values |
                | CartCreated | CartId: #theCart |
                | ItemAdded | CartId: #theCart, ItemId: #Item, ProductId: #theProduct, Price: 10 |
                | ItemAdded | CartId: #theCart, ItemId: #Item, ProductId: #theProduct, Price: 10 |
                | ItemAdded | CartId: #theCart, ItemId: #Item, ProductId: #theProduct, Price: 10 |
              When (When) AddItem(CartId: #theCart, ItemId: #Item, ProductId: #theProduct, Description: "Coffee mug", Price: 10) is posted to "/api/add-item"
              Then (Then) refused with "The cart already holds 3 items"
              And (Then) no events are emitted
            """);
    }

    [Fact]
    public void a_helper_with_a_body_folds_its_condition()
    {
        prose("AddItem/submitting names the products").ShouldBe(
            """
            AddItem/submitting names the products
              Given (Given) Cart #theCart has already recorded CartCreated, CartSubmitted
                | event | values |
                | CartCreated | CartId: #theCart |
                | CartSubmitted | CartId: #theCart, OrderedProducts: [OrderedProduct(ProductId: #theProduct, Price: 10)], TotalPrice: 10 |
              Then (Then) stream is started Cart #theCart
            """);
    }

    [Fact]
    public void an_act_inside_an_assertion_comes_first_and_a_long_expectation_moves_to_a_grid()
    {
        prose("GET /api/cart-items/{id}/the customer sees the items in the cart").ShouldBe(
            """
            GET /api/cart-items/{id}/the customer sees the items in the cart
              Given (Given) Cart #theCart has already recorded CartCreated, ItemAdded
                | event | values |
                | CartCreated | CartId: #theCart |
                | ItemAdded | CartId: #theCart, ItemId: #theItem, ProductId: #theProduct, Price: 10, Description: "mug" |
              When (When) CartItems is read from "/api/cart-items/{id}"
              Then (Then) the response matches CartItems
                | expected | values |
                | CartItems | Id: #theCart, Items: [CartItem(ItemId: #theItem, ProductId: #theProduct, Description: "mug", Price: 10)], TotalPrice: 10 |
            """);
    }

    [Fact]
    public void what_cannot_be_followed_is_shown_as_written_and_listed()
    {
        prose("GET /api/cart-items/{id}/an unreadable argument is shown as written").ShouldBe(
            """
            GET /api/cart-items/{id}/an unreadable argument is shown as written
              Given (Given) Product products.First() has already recorded InventoryChanged(ProductId: products.Last(), Inventory: Enumerable.Range(1, 3).Sum())
                unreadable: products.First(); products.Last(); Enumerable.Range(1, 3).Sum()
              Then (Then) the stock is whatever it is
                Then (Then) single read model CartItems products.Select(x => x.ToString()).ToList()
                  unreadable: products.Select(x => x.ToString()).ToList()
            """);
    }

    [Fact]
    public void a_theory_reads_its_parameters_as_placeholders_beside_its_examples()
    {
        prose("Inventories/the reported inventory is kept").ShouldBe(
            """
            Inventories/the reported inventory is kept
              example (inventory: 5)
              example (inventory: 0)
              Given (Given) Product #theProduct has already recorded InventoryChanged(ProductId: #theProduct, Inventory: <inventory>)
              When (When) SubmitCart(CartId: #theProduct) is received
            """);
    }

    [Fact]
    public void a_pending_spec_is_listed_as_pending()
    {
        prose("Inventories/a pending spec").ShouldBe("Inventories/a pending spec [pending]");
    }

    [Fact]
    public void every_spec_carries_where_it_is_and_a_hash_of_its_source()
    {
        var spec = review().GetProperty("specs").EnumerateArray().First();
        spec.GetProperty("line").GetInt32().ShouldBeGreaterThan(0);
        spec.GetProperty("sourceHash").GetString()!.Length.ShouldBe(16);
        spec.GetProperty("class").GetString().ShouldBe("ShoppingCart.Specs.add_item_specs");
        spec.GetProperty("slice").GetString().ShouldBe("AddItem");
    }

    [Fact]
    public void a_step_text_placeholder_naming_nothing_is_bobcat047_where_the_vocabulary_is_declared()
    {
        var outcome = GeneratorHarness.Run(
            """
            using System;
            using System.Threading.Tasks;
            using Bobcat;

            public class Vocabulary
            {
                [StepText("{stream} has already recorded {events} for {TAggregate}")]
                public Task GivenEvents<TAggregate>(Guid id, params object[] events) => Task.CompletedTask;
            }
            """);

        var diagnostic = outcome.Diagnostics.Single(x => x.Id == "BOBCAT047");
        diagnostic.GetMessage().ShouldContain("'{stream}'");
        diagnostic.GetMessage().ShouldContain("(it takes id, events, TAggregate)");
    }

    [Fact]
    public void a_tagged_event_reads_with_its_tags_and_a_strong_typed_id_as_what_it_wraps_and_the_clock_as_written()
    {
        prose("Inventories/tagged events read with their tags").ShouldBe(
            """
            Inventories/tagged events read with their tags
              Then (Then) RoomAdded, RoomAdded, RoomAdded are emitted
                | event | values |
                | RoomAdded | RoomNumber: 101 tagged [RoomNumber(101)] |
                | RoomAdded | RoomNumber: 102, RoomType: "suite" tagged [RoomNumber(102)] |
                | RoomAdded | RoomNumber: 103, RoomType: "double" tagged [DateTime.UtcNow] |
            """);
    }
}
