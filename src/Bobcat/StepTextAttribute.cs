namespace Bobcat;

/// <summary>
/// How a call to this vocabulary method reads in a specification reviewed <b>without running it</b>
/// (bobcat#967): <c>bobcat preview</c>, the Specifications tab of <c>bobcat ui</c> and the slice drawer
/// on the Event Model canvas.
/// </summary>
/// <remarks>
/// <para>
/// <b>Review only.</b> Unlike <see cref="GivenAttribute"/> and its family, this opens no step, plans
/// nothing and generates no interceptor. It is for a vocabulary method that records its own sentence
/// as it runs (WolverineFx.Bobcat's <c>GivenEvents</c>, <c>WhenPosted</c>, <c>ThenEvents</c>, …), where
/// a step attribute would record every call twice. Write the template so it reads as the sentence the
/// method records at run time.
/// </para>
/// <para>
/// <b>Placeholders bind by name</b>, like a step attribute's: <c>{events}</c> is filled from the
/// <c>events</c> argument at the call site, rendered from source by Bobcat's generator. A type
/// parameter is a placeholder too (<c>{TAggregate}</c> renders the type argument's name). A
/// <c>params</c> or collection argument renders its items comma-separated, and moves to a grid under
/// the step when the sentence grows past <c>ScenarioValues.InlineLimit</c>, as the run time does. A
/// placeholder naming neither a parameter nor a type parameter is BOBCAT047.
/// </para>
/// <code>
/// [StepText("{TAggregate} {id} has already recorded {events}")]
/// public Task GivenEvents&lt;TAggregate&gt;(Guid id, params object[] events)
/// </code>
/// <para>
/// A vocabulary method without one still renders, from its name and its arguments
/// (<c>Given events Cart #theCart: CartCreated(CartId: #theCart)</c>), so a library that has not
/// declared its text yet is never silent.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class StepTextAttribute : Attribute
{
    public StepTextAttribute(string template) => Template = template;

    /// <summary>The step's text, with <c>{parameter}</c> and <c>{TypeParameter}</c> placeholders.</summary>
    public string Template { get; }

    /// <summary>
    /// Given, When or Then. Unset, the keyword is the one the method's name opens with
    /// (<c>GivenEvents</c> is a Given), and a name opening with none of them reads as a Then.
    /// </summary>
    public string? Keyword { get; set; }
}
