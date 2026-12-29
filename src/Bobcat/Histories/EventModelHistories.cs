using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bobcat.Engine;

namespace Bobcat.Histories;

/// <summary>What the Event Model says about one field of an event (bobcat#1037).</summary>
internal sealed record FieldShape(bool Identity, bool Generated, bool Pii, bool Optional)
{
    public FieldShape Or(FieldShape other)
        => new(Identity || other.Identity, Generated || other.Generated, Pii || other.Pii, Optional || other.Optional);
}

/// <summary>
/// Reads an aggregate's events out of the Event Model for <see cref="AnyHistory.FromEventModel{TAggregate}()"/>
/// (bobcat#1037). Core references no JasperFx, so the model is reached the way the generator reaches it: by
/// metadata name. A definition is built with its own <c>EventModelBuilder</c> and the descriptor read as the JSON
/// the publishing bridge already sends.
/// </summary>
internal static class EventModelHistories
{
    private const string Namespace = "JasperFx.Events.EventModeling";
    private const string DefinitionType = Namespace + ".EventModelDefinition";
    private const string DescriptorType = Namespace + ".EventModelDescriptor";
    private const string BuilderType = Namespace + ".EventModelBuilder";

    private static readonly JsonSerializerOptions _json = jsonOptions();
    private static readonly ConcurrentDictionary<Type, HistoryPlan> _plans = new();

    public static HistoryPlan PlanFor(Type aggregate) => _plans.GetOrAdd(aggregate, static a =>
    {
        var (models, unreadable) = modelsInTheProcess(a);
        try
        {
            return planFor(a, models);
        }
        catch (SpecCriticalException e) when (unreadable.Count > 0)
        {
            // One of these may have been the model meant: say so, rather than only that nothing was found
            throw new SpecCriticalException($"{e.Message} Not read: {string.Join("; ", unreadable)}.");
        }
    });

    public static HistoryPlan PlanFor(Type aggregate, object model) => planFor(aggregate, [describe(model)]);

    private sealed record Model(string Name, JsonElement Root);

    private static HistoryPlan planFor(Type aggregate, IReadOnlyList<Model> models)
    {
        var name = $"AnyHistory.FromEventModel<{aggregate.Name}>()";
        if (models.Count == 0)
        {
            throw new SpecCriticalException(
                $"{name} found no Event Model to read: no EventModelDefinition in the loaded assemblies. Declare one, or pass it: AnyHistory.FromEventModel<{aggregate.Name}>(new MyModel()).");
        }

        bool about(JsonElement slice)
            => array(slice, "aggregateTypes").Any(t => names(t, aggregate)) || (slice.TryGetProperty("startsStream", out var started) && names(started, aggregate));

        // Only the models that say something about this aggregate are named, so a message points at the one to change
        var relevant = models.Where(m => array(m.Root, "slices").Any(about)).ToList();
        var modelNames = string.Join(", ", (relevant.Count > 0 ? relevant : models).Select(x => $"'{x.Name}'"));
        var slices = relevant.SelectMany(x => array(x.Root, "slices")).Where(about).ToList();

        if (slices.Count == 0)
        {
            throw new SpecCriticalException(
                $"The Event Model {modelNames} declares nothing for {aggregate.Name}: no slice is against it (ForAggregate<{aggregate.Name}>(), Against<{aggregate.Name}>()) or starts its stream (StartsStream<{aggregate.Name}>()).");
        }

        var starting = slices.Where(s => s.TryGetProperty("startsStream", out var started) && names(started, aggregate)).ToList();
        var startEvents = starting.SelectMany(s => array(s, "emittedEvents")).ToList();
        if (startEvents.Count == 0)
        {
            var problem = starting.Count == 0
                ? $"never says which event starts {aggregate.Name}'s stream. Mark the slice that does with .StartsStream<{aggregate.Name}>()"
                : $"starts {aggregate.Name}'s stream in {string.Join(", ", starting.Select(sliceName))}, which emit no event. Add the event it starts with, .Emits<T>()";
            throw new SpecCriticalException(
                $"The Event Model {modelNames} {problem}. Its slices against {aggregate.Name} are {string.Join(", ", slices.Select(sliceName))}.");
        }

        var following = slices
            .Where(s => !starting.Contains(s) || (s.TryGetProperty("startsOrAppends", out var appends) && appends.ValueKind == JsonValueKind.True))
            .SelectMany(s => array(s, "emittedEvents"))
            .ToList();

        var unresolved = new List<string>();
        var starts = resolve(startEvents, unresolved);
        var included = resolve(following, unresolved).Where(x => !starts.Contains(x) || startsOrAppend(starting, x)).ToList();
        if (unresolved.Count > 0)
        {
            throw new SpecCriticalException(
                $"The Event Model {modelNames} names {string.Join(", ", unresolved.Distinct())} for {aggregate.Name}, and no loaded type is called that, so no history can hold one. Declare the event by its type, .Emits<T>().");
        }

        return new HistoryPlan(starts[0])
        {
            OtherStarts = [.. starts.Skip(1)],
            Included = included,
            Shapes = shapesOf(models, [.. starts, .. included]),
            FromModel = (aggregate, string.Join(", ", relevant.Select(x => x.Name)))
        };
    }

    private static bool startsOrAppend(IReadOnlyList<JsonElement> starting, Type type)
        => starting.Any(s => s.TryGetProperty("startsOrAppends", out var appends) && appends.ValueKind == JsonValueKind.True
                             && array(s, "emittedEvents").Any(e => names(e, type)));

    private static string sliceName(JsonElement slice) => slice.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";

    private static IEnumerable<JsonElement> array(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string? text(JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A type descriptor naming <paramref name="type"/>: by full name, or by name where it was declared as a string.</summary>
    private static bool names(JsonElement descriptor, Type type)
    {
        if (descriptor.ValueKind != JsonValueKind.Object) return false;
        var fullName = text(descriptor, "fullName");
        if (fullName == type.FullName || fullName == type.FullName?.Replace('+', '.')) return true;
        return string.IsNullOrEmpty(text(descriptor, "assemblyName")) && (fullName == type.Name || text(descriptor, "name") == type.Name);
    }

    private static List<Type> resolve(IEnumerable<JsonElement> descriptors, List<string> unresolved)
    {
        var types = new List<Type>();
        foreach (var descriptor in descriptors)
        {
            var type = typeOf(descriptor);
            if (type is null) unresolved.Add(text(descriptor, "name") ?? text(descriptor, "fullName") ?? "?");
            else if (!types.Contains(type)) types.Add(type);
        }

        return types;
    }

    private static Type? typeOf(JsonElement descriptor)
    {
        var fullName = text(descriptor, "fullName");
        if (string.IsNullOrEmpty(fullName)) return null;

        var assemblyName = text(descriptor, "assemblyName");
        var assemblies = loaded().ToList();
        if (!string.IsNullOrEmpty(assemblyName))
        {
            var named = assemblies.FirstOrDefault(x => x.GetName().Name == assemblyName)?.GetType(fullName);
            if (named is not null) return named;
        }

        var found = assemblies.Select(x => x.GetType(fullName)).OfType<Type>().Distinct().ToList();
        if (found.Count == 1) return found[0];
        if (found.Count > 1 || !string.IsNullOrEmpty(assemblyName)) return null;

        // Declared by name only: the one loaded type of that name, if there is exactly one
        var byName = assemblies.SelectMany(typesIn).Where(x => x.Name == fullName && !x.IsGenericTypeDefinition).Distinct().ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    private static IReadOnlyDictionary<Type, IReadOnlyDictionary<string, FieldShape>> shapesOf(IReadOnlyList<Model> models, IReadOnlyList<Type> events)
    {
        var shapes = new Dictionary<Type, Dictionary<string, FieldShape>>();

        void add(Type type, string field, FieldShape shape)
        {
            if (!shapes.TryGetValue(type, out var fields)) shapes[type] = fields = new Dictionary<string, FieldShape>(StringComparer.OrdinalIgnoreCase);
            fields[field] = fields.TryGetValue(field, out var known) ? known.Or(shape) : shape;
        }

        foreach (var shape in models.SelectMany(x => array(x.Root, "shapes")))
        {
            if (!shape.TryGetProperty("type", out var declared)) continue;
            var type = events.FirstOrDefault(x => names(declared, x));
            if (type is null) continue;

            foreach (var field in array(shape, "fields"))
            {
                if (text(field, "name") is not { Length: > 0 } fieldName) continue;
                add(type, fieldName, new FieldShape(flag(field, "identity"), flag(field, "generated"), flag(field, "pii"), flag(field, "optional")));
            }
        }

        // [Generated] and [Pii] on the type itself are as much the model as a Shape<T>() is: JasperFx reflects them the same way
        foreach (var type in events)
        {
            var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(x => (x.Name, (ICustomAttributeProvider)x))
                .Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(x => (x.Name, (ICustomAttributeProvider)x)))
                .Concat(type.GetConstructors().SelectMany(c => c.GetParameters()).Where(x => x.Name is not null).Select(x => (x.Name!, (ICustomAttributeProvider)x)));

            foreach (var (memberName, provider) in members)
            {
                var attributes = provider.GetCustomAttributes(inherit: true).Select(x => x.GetType().FullName).ToList();
                var generated = attributes.Contains("JasperFx.GeneratedAttribute");
                var pii = attributes.Contains("JasperFx.PiiAttribute");
                if (generated || pii) add(type, memberName, new FieldShape(false, generated, pii, false));
            }
        }

        return shapes.ToDictionary(x => x.Key, x => (IReadOnlyDictionary<string, FieldShape>)x.Value);
    }

    private static bool flag(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    // ---- reaching the model --------------------------------------------------------------------

    private static (IReadOnlyList<Model> Models, IReadOnlyList<string> Unreadable) modelsInTheProcess(Type aggregate)
    {
        var assemblies = loaded().Prepend(aggregate.Assembly).Distinct()
            .Where(x => x.GetName().Name?.StartsWith("JasperFx", StringComparison.Ordinal) != true)
            .Where(x => x == aggregate.Assembly || x.GetReferencedAssemblies().Any(r => r.Name == "JasperFx.Events"));

        var definitions = assemblies
            .SelectMany(typesIn)
            .Where(x => x is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false } && derivesFrom(x, DefinitionType)
                        && x.GetConstructor(Type.EmptyTypes) is not null)
            .Distinct()
            .OrderBy(x => x.FullName, StringComparer.Ordinal);

        // A definition that can't be built is somebody else's problem unless it was the one this history needed
        var (models, unreadable) = (new List<Model>(), new List<string>());
        foreach (var definition in definitions)
        {
            try
            {
                models.Add(describe(Activator.CreateInstance(definition)!));
            }
            catch (Exception e)
            {
                unreadable.Add(e is SpecCriticalException ? e.Message : $"{definition.Name}: {e.GetType().Name}: {e.Message}");
            }
        }

        return (models, unreadable);
    }

    private static Model describe(object model)
    {
        var type = model.GetType();
        try
        {
            if (derivesFrom(type, DescriptorType)) return new Model(nameOf(model), JsonSerializer.SerializeToElement(model, type, _json));
            if (!derivesFrom(type, DefinitionType))
            {
                throw new SpecCriticalException(
                    $"AnyHistory.FromEventModel(...) takes an EventModelDefinition or an EventModelDescriptor, not a {type.Name}.");
            }

            var builderType = baseOf(type, DefinitionType)!.Assembly.GetType(BuilderType)
                              ?? throw new SpecCriticalException($"No {BuilderType} beside {type.Name}'s EventModelDefinition, so its model can't be built.");
            var builder = Activator.CreateInstance(builderType)!;
            type.GetMethod("Configure", [builderType])!.Invoke(model, [builder]);
            var name = nameOf(model);
            var descriptor = builderType.GetMethod("Build", [typeof(string)])!.Invoke(builder, [name])!;
            return new Model(name, JsonSerializer.SerializeToElement(descriptor, descriptor.GetType(), _json));
        }
        catch (SpecCriticalException)
        {
            throw;
        }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException { InnerException: { } thrown } ? thrown : e;
            throw new SpecCriticalException($"The Event Model {type.Name} could not be read: {inner.GetType().Name}: {inner.Message}");
        }
    }

    private static string nameOf(object model) => model.GetType().GetProperty("Name")?.GetValue(model) as string ?? model.GetType().Name;

    private static bool derivesFrom(Type type, string fullName) => baseOf(type, fullName) is not null;

    private static Type? baseOf(Type type, string fullName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.FullName == fullName) return current;
        }

        return null;
    }

    private static IEnumerable<Assembly> loaded() => AppDomain.CurrentDomain.GetAssemblies().Where(x => !x.IsDynamic);

    private static IEnumerable<Type> typesIn(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
        catch
        {
            return [];
        }
    }

    private static JsonSerializerOptions jsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null));
        return options;
    }
}
