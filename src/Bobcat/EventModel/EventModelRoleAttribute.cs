namespace Bobcat;

/// <summary>
/// The Event Modeling role a type plays when a projected specification calls a vocabulary method
/// (bobcat#462). Read by the generator off <see cref="EventModelRoleAttribute"/>.
/// </summary>
public enum SliceRole
{
    /// <summary>
    /// A command the specification sends. The <b>last</b> call carrying one in a test is its act, and
    /// that command is the slice's; earlier ones arranged state.
    /// </summary>
    Command,

    /// <summary>
    /// The aggregate whose stream the specification arranges, acts on or reads. Stamps nothing on a Query slice
    /// (bobcat#501): a stream arranged for a query is setup, and one the query reads is a <see cref="Context"/>.
    /// </summary>
    Aggregate,

    /// <summary>An event the act emits.</summary>
    Event,

    /// <summary>
    /// An event laid down <em>before</em> the act. On a View slice it is what the projection consumes
    /// (<c>ConsumedEvents</c>); on a Command slice it is the aggregate's own history and stamps nothing
    /// (bobcat#297); on a Query slice it is setup feeding a projection and stamps nothing either (bobcat#501). It
    /// still reaches the specification's resolved types either way.
    /// </summary>
    ArrangedEvent,

    /// <summary>
    /// A read model the specification asserts on (an arranged one is <see cref="ArrangedReadModel"/>). On a method that also declares a read-only HTTP
    /// trigger (<c>[EventModelTrigger(ActTrigger.Http, HttpMethod = "GET")]</c> or <c>"HEAD"</c>) it is what the
    /// act <em>reads</em>, and makes the slice a Query (bobcat#501): the type goes to <c>ReadsFrom</c>, not to the
    /// read models the slice produces.
    /// </summary>
    ReadModel,

    /// <summary>
    /// A document the specification asserts on. It reaches the specification's resolved types only, never a
    /// slot on the slice — a document is not an aggregate, event or read model.
    /// </summary>
    Document,

    /// <summary>A message the act sends, publishes or schedules.</summary>
    Message,

    /// <summary>
    /// A stream (or model) the specification arranges only so the act can <em>look it up</em> — the Client an
    /// <c>OpenAccount</c> handler loads to check it exists — not the stream the command decides against
    /// (bobcat#502). Stamped into the slice's <c>ReadsFrom</c> (jasperfx#824), where it becomes a read model
    /// linked into the slice's processor; never into <c>AggregateTypes</c>. It still reaches the specification's
    /// resolved types.
    /// </summary>
    Context,

    /// <summary>
    /// A read model (or any document) stored <em>before</em> the act — <c>GivenReadModel&lt;T&gt;</c> (bobcat#614).
    /// Decided per slice once every specification has folded in, like <see cref="ArrangedEvent"/>: on a View slice
    /// it is the slice's read model; on any other slice (a Command, a Query, an Automation) it is a lookup the act
    /// reads before deciding, stamped into <c>ReadsFrom</c> as a <see cref="Context"/> is. It still reaches the
    /// specification's resolved types either way.
    /// </summary>
    ArrangedReadModel,
}

/// <summary>
/// Declares the Event Modeling role a scenario vocabulary method's argument or type argument plays
/// (bobcat#462), so a projected specification reaches the Event Model with its command, events,
/// aggregates, read models and messages — everything a <c>.feature</c> file's type captures used to
/// stamp — with nothing authored in the test itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from metadata, never by method name.</b> The generator reads this off the resolved method
/// symbol, the way it reads <c>[Given]</c>/<c>[Then]</c> off a base fixture in a referenced package. A
/// vocabulary in another repository (WolverineFx.Bobcat's <c>WolverineScenario</c>) declares its own roles,
/// and renaming one of its methods cannot silently stop the roles being stamped.
/// </para>
/// <para>
/// <b><see cref="From"/> names where the type comes from</b> — a type parameter or a value parameter of
/// the attributed method. Write it with <c>nameof</c>, which C# 11 allows for a method's own parameters
/// and type parameters in an attribute on that method, so a rename keeps the two in step:
/// </para>
/// <list type="bullet">
/// <item>a <b>type parameter</b> — <c>GivenEvents&lt;TAggregate&gt;</c> is
/// <c>[EventModelRole(SliceRole.Aggregate, nameof(TAggregate))]</c>; the role's type is the type argument
/// at the call site;</item>
/// <item>a <b>value parameter</b> — <c>WhenReceived(object message)</c> is
/// <c>[EventModelRole(SliceRole.Command, nameof(message))]</c>; the role's type is read off the argument
/// expression: <c>new T(…)</c>, <c>typeof(T)</c>, <c>Specify&lt;T&gt;()</c> at the root of a
/// <c>.With(…)</c> chain, <c>Expect.Value(…)</c>, <c>Tagged(value, …)</c>, or failing those the
/// argument's static type when it is a concrete type of the application's own. A <c>params</c>
/// parameter contributes every element.</item>
/// <item>a <b>type parameter of a type declaring the method</b> — <c>class AggregateScenario&lt;TAggregate&gt;</c>
/// with <c>[EventModelRole(SliceRole.Aggregate, nameof(TAggregate))] Task GivenStream(Guid id)</c>; the role's
/// type is the type argument the closed scenario supplies, so a test deriving from
/// <c>AggregateScenario&lt;Account&gt;</c> stamps <c>Account</c> at every <c>GivenStream</c> call.</item>
/// </list>
/// <para>
/// An argument whose type cannot be known at compile time — <c>object</c>, an interface, a table of rows,
/// a <c>null</c> — contributes nothing rather than a guess. A method may carry several roles, one
/// attribute each: <c>GivenEvents&lt;TAggregate&gt;(id, params object[] events)</c> is both an
/// <see cref="SliceRole.Aggregate"/> and an <see cref="SliceRole.ArrangedEvent"/>.
/// </para>
/// <para>
/// A type generated code cannot write <c>typeof</c> of — a private, protected or file-local type, or a
/// generic one closed over such a type — contributes nothing either.
/// </para>
/// <para>
/// <b>Inherited by overrides, and only by overrides.</b> The generator walks an <c>override</c> back to the
/// declaration that carries the attribute, so a derived scenario need not restate it — the same reach
/// <c>Inherited = true</c> has under reflection. A method that <em>hides</em> the vocabulary's
/// (<c>new Task WhenReceived(object m) =&gt; base.WhenReceived(m)</c>) or wraps it under another name
/// (<c>Task GivenAccount(Guid id, params object[] events) =&gt; GivenEvents&lt;Account&gt;(id, events)</c>)
/// is a different method, and the generator reads only the attributes on the method a test calls, never
/// what that method's body calls. <b>A forwarding wrapper must re-declare the attributes</b>, naming its
/// own parameters, or its calls stamp no roles; the same goes for <see cref="EventModelTriggerAttribute"/>.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class EventModelRoleAttribute : Attribute
{
    /// <param name="role">The role the type plays.</param>
    /// <param name="from">The type parameter or value parameter (of the method, or a type parameter of its declaring type) the type is read from — write it with <c>nameof</c>.</param>
    public EventModelRoleAttribute(SliceRole role, string from)
    {
        Role = role;
        From = from;
    }

    /// <summary>The role the type plays.</summary>
    public SliceRole Role { get; }

    /// <summary>
    /// The type parameter or value parameter of the attributed method — or a type parameter of a type
    /// declaring it — that the type is read from.
    /// </summary>
    public string From { get; }
}

/// <summary>
/// Declares how a scenario act reaches the application (bobcat#462, bobcat#463): stamped as the slice's
/// JasperFx <c>TriggerKind</c> of the same name — and, for HTTP, its route and verb — when this method is the specification's act.
/// </summary>
/// <remarks>
/// <para>
/// Read only off the call the generator takes as the act — the last one carrying a
/// <see cref="SliceRole.Command"/>, or a read act (<see cref="HttpMethod"/>, bobcat#501) — so an HTTP call that
/// merely arranges state does not make a message-driven slice an HTTP one. A call inside a local function or a
/// lambda is never the act.
/// </para>
/// <para>
/// Like <see cref="EventModelRoleAttribute"/>, it reaches an <c>override</c> but not a method that hides
/// or forwards to the attributed one: such a wrapper must re-declare it.
/// </para>
/// <para>
/// <b>A derived fact, not a declaration.</b> Upstream's <c>TriggerKind</c> is derived by the producing
/// source and never declared through the overlay, which is why this sits on the <em>vocabulary</em> — the
/// act says how it dispatches — and not on <c>[BobcatSlice]</c>, where a test would be claiming it.
/// </para>
/// <code>
/// [EventModelRole(SliceRole.Command, nameof(command))]
/// [EventModelTrigger(ActTrigger.Http, Route = nameof(route), HttpMethod = "POST")]
/// public Task WhenPosted(object command, string route, Action&lt;Scenario&gt;? configure = null)
/// </code>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class EventModelTriggerAttribute : Attribute
{
    public EventModelTriggerAttribute(ActTrigger kind) => Kind = kind;

    /// <summary>How the act reaches the application.</summary>
    public ActTrigger Kind { get; }

    /// <summary>
    /// The value parameter carrying the HTTP route — write it with <c>nameof</c>. A non-empty compile-time
    /// constant is stamped as it is. An interpolated string (<c>$"/api/accounts/{id}/deposits"</c>) takes the
    /// template of the one endpoint whose literal segments match it, with a parameter at every hole — an endpoint
    /// attribute (Wolverine's <c>[WolverinePost]</c> family, MVC's <c>[HttpPost]</c> / <c>[Route]</c>) in the
    /// compilation or its references (bobcat#500). With no single match the template is rebuilt from the
    /// interpolation, each hole named for its expression, and any read or resolved route on the slice replaces
    /// it. Anything else — a helper call, a variable — leaves the kind certain and the route unknown, which is
    /// better on a canvas than a wrong route, and is reported as BOBCAT038 (info). When several specifications of
    /// one slice disagree, a known route wins over an unknown one whatever order they are read in. Ignored on
    /// any kind but <see cref="ActTrigger.Http"/>.
    /// </summary>
    public string? Route { get; set; }

    /// <summary>
    /// The value parameter carrying an ASP.NET Core <b>route name</b> in place of a route — write it with
    /// <c>nameof</c> (bobcat#500). A constant route name is resolved at compile time against the endpoint
    /// attributes in the compilation and its references that declare it — <c>[WolverinePost("…", RouteName = "…")]</c>,
    /// <c>[HttpPost("…", Name = "…")]</c>, <c>[Route("…", Name = "…")]</c> — and that endpoint's template is
    /// stamped as the route. A name only a minimal API's <c>.WithName("…")</c> declares cannot be resolved before
    /// the host runs: the route stays unknown, and BOBCAT038 (info) says so. Either way the name is stamped as the
    /// slice's <c>PublisherOrigin.HttpRouteName</c> (JasperFx 2.85.0). A method may declare both
    /// <see cref="Route"/> and <see cref="RouteName"/>; a route argument that can be known wins. Ignored on any
    /// kind but <see cref="ActTrigger.Http"/>.
    /// </summary>
    public string? RouteName { get; set; }

    /// <summary>
    /// The HTTP verb, for an <see cref="ActTrigger.Http"/> act; <c>POST</c> when not set. It travels with
    /// the route it was declared beside.
    /// </summary>
    /// <remarks>
    /// <c>GET</c> or <c>HEAD</c> on a method with a <see cref="SliceRole.ReadModel"/> role and no
    /// <see cref="SliceRole.Command"/> makes it a <b>read act</b> (bobcat#501): the last one a test makes is its
    /// act, and its slice is a Query unless a command act or a declared pattern says otherwise. The trigger is what
    /// tells a read act from an assertion such as <c>ThenReadModel&lt;T&gt;</c>, which carries the same role.
    /// </remarks>
    public string? HttpMethod { get; set; }
}

/// <summary>
/// How a scenario act reaches the application: the value of <see cref="EventModelTriggerAttribute.Kind"/>.
/// </summary>
/// <remarks>
/// <para>
/// Bobcat's own since bobcat#744, replacing JasperFx's <c>TriggerKind</c> on the attribute so core references no
/// JasperFx. The members are <c>TriggerKind</c>'s, with the same names: the generator reads the member by NAME and
/// stamps the JasperFx member of that name onto the slice, so the descriptor is unchanged. A distinct type name
/// rather than a second <c>TriggerKind</c> keeps a vocabulary file that also imports
/// <c>JasperFx.Events.EventModeling</c> free of an ambiguous reference (CS0104).
/// </para>
/// </remarks>
public enum ActTrigger
{
    /// <summary>An HTTP endpoint (e.g. a Wolverine.Http route). Route and verb travel on the attribute.</summary>
    Http,

    /// <summary>A gRPC service method.</summary>
    Grpc,

    /// <summary>An inbound message handled by a message handler; the command type is the trigger.</summary>
    MessageHandler,

    /// <summary>A scheduled or recurring job.</summary>
    JobScheduler,

    /// <summary>A person acting through a UI.</summary>
    Human,

    /// <summary>An external system pushing into the model.</summary>
    External
}

/// <summary>
/// Declares that a scenario vocabulary method is an <b>act</b> even though nothing on it names the command it
/// sends (bobcat#615) — <c>WhenActing(description, services =&gt; …)</c> runs a lambda, so the type it dispatches
/// is not on the call.
/// </summary>
/// <remarks>
/// <para>
/// A method with a <see cref="SliceRole.Command"/> role or an <see cref="EventModelTriggerAttribute"/> is already an
/// act; this is for one with neither. When a test's last act names no command, its slice is never inferred a View
/// (an asserted read model is not what such a test is about) and no earlier, arranging command is taken for the
/// slice's: the pattern is left null rather than guessed. Bind the test to its slice with
/// <c>[BobcatSpec(typeof(TheCommand))]</c> to put it on the model by name.
/// </para>
/// <para>
/// Like <see cref="EventModelRoleAttribute"/>, it reaches an <c>override</c> but not a method that hides or
/// forwards to the attributed one: such a wrapper must re-declare it.
/// </para>
/// <para>
/// <b>With a <see cref="ActKind"/> it also says what kind of act the step is (bobcat#861)</b>, for the
/// specification body the generator carries onto the Event Model: <c>WhenTimePasses(TimeSpan duration)</c> is
/// <c>[EventModelAct(ActKind.TimeAdvances, From = nameof(duration))]</c>, <c>WhenScheduledMessagesAreExecuted()</c>
/// is <c>[EventModelAct(ActKind.ScheduledMessagesExecute)]</c>, and <c>WhenPublished(object message)</c> carries
/// <c>[EventModelAct(ActKind.MessagePublished)]</c> beside its <see cref="SliceRole.Command"/> role. Without a kind,
/// the body derives one from what else the act declares: a command behind an HTTP trigger is an HTTP request, a
/// command otherwise is a message received, a read act is a read model queried, and an act stating nothing of the
/// kind stays off the body rather than being guessed.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class EventModelActAttribute : Attribute
{
    /// <summary>An act whose kind the body derives from its roles and trigger, or leaves unsaid.</summary>
    public EventModelActAttribute()
    {
    }

    /// <param name="kind">What kind of act the step is, for the specification body (bobcat#861).</param>
    public EventModelActAttribute(ActKind kind) => Kind = kind;

    /// <summary>The kind of act, when declared; null leaves it to the roles and trigger to say.</summary>
    public ActKind? Kind { get; }

    /// <summary>
    /// The value parameter carrying the act's subject where no role names it — write it with <c>nameof</c>: the
    /// span for <see cref="ActKind.TimeAdvances"/>, the event for <see cref="ActKind.ForeignEventReceived"/>. Its
    /// compile-time constant is written into the body; a value that is not constant leaves the body's slot empty.
    /// </summary>
    public string? From { get; set; }
}

/// <summary>
/// What kind of act a scenario step is (bobcat#861): the value of <see cref="EventModelActAttribute.Kind"/>, and
/// the member of the same name on JasperFx's <c>SpecificationActKind</c> that the generator stamps onto the
/// specification body. Read by member name, like <see cref="ActTrigger"/>, so core references no JasperFx.
/// </summary>
public enum ActKind
{
    /// <summary>A message (a command) handled: <c>WhenReceived</c>.</summary>
    MessageReceived,

    /// <summary>A message published to the bus: <c>WhenPublished</c>.</summary>
    MessagePublished,

    /// <summary>An HTTP request: the verb, route and body the trigger and the command role give.</summary>
    HttpRequest,

    /// <summary>A read model queried: a read act (bobcat#501).</summary>
    ReadModelQueried,

    /// <summary>Time advancing by the span <see cref="EventModelActAttribute.From"/> names: <c>WhenTimePasses</c>.</summary>
    TimeAdvances,

    /// <summary>An event from another system entering a translation slice.</summary>
    ForeignEventReceived,

    /// <summary>The scheduled messages executing: <c>WhenScheduledMessagesAreExecuted</c>.</summary>
    ScheduledMessagesExecute,
}

/// <summary>
/// Declares what a <c>Then</c> step of the scenario vocabulary asserts when no <see cref="SliceRole"/> can say it
/// (bobcat#861) — a refusal, that nothing was emitted, a consistency boundary — so the specification body the
/// generator carries onto the Event Model shows the step beside the events and read models the roles already give.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from metadata, never by method name</b>, like <see cref="EventModelRoleAttribute"/>: the vocabulary lives
/// in other packages, and the attribute travels with the method. It reaches an <c>override</c> but not a method
/// that hides or forwards to the attributed one.
/// </para>
/// <code>
/// [EventModelOutcome(OutcomeKind.Refusal, nameof(reason), Mentioning = nameof(mentioning))]
/// public void ThenRefusedWith(string reason, params object[] mentioning)
///
/// [EventModelOutcome(OutcomeKind.NothingEmitted)]
/// public void ThenNoEvents()
///
/// [EventModelRole(SliceRole.Message, nameof(T))]
/// [EventModelOutcome(OutcomeKind.MessageScheduled)]
/// public void ThenMessageScheduled&lt;T&gt;()
/// </code>
/// <para>
/// A value the body shows (<see cref="From"/>, <see cref="Mentioning"/>) is written only when it is a compile-time
/// constant at the call; anything else leaves the slot empty rather than guessing.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class EventModelOutcomeAttribute : Attribute
{
    /// <param name="kind">What the step asserts.</param>
    public EventModelOutcomeAttribute(OutcomeKind kind) => Kind = kind;

    /// <param name="kind">What the step asserts.</param>
    /// <param name="from">
    /// The value parameter carrying the step's subject — write it with <c>nameof</c>: a refusal's reason, a boundary
    /// expectation's query, the event that would or would not conflict.
    /// </param>
    public EventModelOutcomeAttribute(OutcomeKind kind, string from)
    {
        Kind = kind;
        From = from;
    }

    /// <summary>What the step asserts.</summary>
    public OutcomeKind Kind { get; }

    /// <summary>The value parameter carrying the step's subject, when the kind has one.</summary>
    public string? From { get; }

    /// <summary>
    /// For a refusal: the (usually <c>params</c>) parameter carrying the values the reason mentions — write it with
    /// <c>nameof</c>. Constants among them reach the body; the rest are left out.
    /// </summary>
    public string? Mentioning { get; set; }
}

/// <summary>
/// What a <c>Then</c> step asserts beyond what a <see cref="SliceRole"/> names (bobcat#861): the value of
/// <see cref="EventModelOutcomeAttribute.Kind"/>.
/// </summary>
public enum OutcomeKind
{
    /// <summary>The act was refused by a rule or the state: <c>ThenRefusedWith</c>.</summary>
    Refusal,

    /// <summary>The act was refused as invalid input.</summary>
    ValidationRefusal,

    /// <summary>The act was refused over HTTP, answered as problem details.</summary>
    ProblemDetailsRefusal,

    /// <summary>The act was refused because the stream or document does not exist.</summary>
    NotFoundRefusal,

    /// <summary>The act succeeded and appended nothing: <c>ThenNoEvents</c>, dcb.events' <c>then nothing</c>.</summary>
    NothingEmitted,

    /// <summary>For a DCB slice, the boundary query the act read: <c>ThenTheConsistencyBoundaryIs</c>.</summary>
    BoundaryExpectation,

    /// <summary>An event that would conflict with the boundary the act read, folded into its boundary expectation.</summary>
    WouldConflict,

    /// <summary>An event that would not conflict with the boundary the act read, folded into its boundary expectation.</summary>
    WouldNotConflict,

    /// <summary>
    /// The message the step's <see cref="SliceRole.Message"/> role names was scheduled rather than sent:
    /// <c>ThenMessageScheduled</c>.
    /// </summary>
    MessageScheduled,
}
