using System.Collections.Concurrent;
using Shouldly;

namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// A soak capture (bobcat#1029). When a specification fails during <c>bobcat soak</c>, the capture writes
/// down what the order board held at that moment, before the next attempt clears it. The specification
/// holds unless <c>BOBCAT_SOAK_PROBE=true</c> arms it, and then an order is shipped twice.
/// <c>Bobcat.Supervisor.Tests</c>' <c>RunFailedAndRepeatTests</c> soaks it.
/// </summary>
[BobcatFeature("Order board")]
public class SoakCaptureSpecs
{
    // Anything that runs before a failure can register one: a static constructor, an assembly fixture, a
    // module initializer. Outside a soak it does nothing.
    static SoakCaptureSpecs() => SoakCaptures.Register(new OrderBoardCapture());

    [BobcatSpec]
    public void an_order_ships_once()
    {
        var armed = Environment.GetEnvironmentVariable("BOBCAT_SOAK_PROBE") == "true";

        OrderBoard.Clear();
        OrderBoard.Ship("order-1");
        OrderBoard.Ship("order-2");
        if (armed) OrderBoard.Ship("order-1");

        OrderBoard.Shipments("order-1").ShouldBe(1);
    }
}

/// <summary>The system under test: what has shipped, in the order it did.</summary>
public static class OrderBoard
{
    private static readonly ConcurrentQueue<string> shipped = new();

    public static void Clear() => shipped.Clear();

    public static void Ship(string order) => shipped.Enqueue(order);

    public static int Shipments(string order) => shipped.Count(x => x == order);

    public static IReadOnlyList<string> Shipped => [.. shipped];
}

// #region soak-capture
/// <summary>Writes what the order board held when a soaked specification failed.</summary>
public sealed class OrderBoardCapture : ISoakCapture
{
    public Task Capture(SoakCaptureContext context, CancellationToken cancellation)
    {
        // Text, bytes or a copy of a file; each is capped, and a capture that throws only says so
        context.AddText("order-board.txt", string.Join(Environment.NewLine, OrderBoard.Shipped));
        return Task.CompletedTask;
    }
}
// #endregion soak-capture
