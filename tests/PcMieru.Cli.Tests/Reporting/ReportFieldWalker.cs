using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcMieru.Core;
using PcMieru.Core.Hardware.Model;

namespace PcMieru.Cli.Tests.Reporting;

/// <summary>
/// Lists every string leaf a report model can put into the JSON, by the same path syntax the Redactor uses: dotted
/// camelCase property names from the root, "[]" for a list, a Value&lt;T&gt; is the same place as its T (its "value"
/// is not a segment), and a dictionary value is "path.*" (the key is data, the value is the field).
/// Only what the serializer would write is listed: public readable properties, not [JsonIgnore]d, and not a type
/// or property that has its own converter (a date, a process key, a 64-bit counter are not free text).
/// </summary>
internal static class ReportFieldWalker
{
    public static SortedSet<string> StringPaths(params Type[] roots)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            Visit(root, string.Empty, [], found);
        }

        return found;
    }

    private static void Visit(Type type, string path, List<Type> stack, SortedSet<string> found)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        // A Guid is written as text, and it is the shape a NIC id, a disk GUID or a machine id takes: it is a string field for this purpose,
        // so adding one forces a class to be given to it (it was skipped as a number before 0.7.8).
        if (type == typeof(string) || type == typeof(Guid))
        {
            found.Add(path);
            return;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Value<>))
        {
            Visit(type.GetGenericArguments()[0], path, stack, found);
            return;
        }

        // A field whose type says nothing about what is in it cannot be classified by looking at the type: it could hold free text a
        // person named. Fail instead of walking past it, so adding one forces a decision (give it a real type).
        if (type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonDocument)
            || typeof(System.Text.Json.Nodes.JsonNode).IsAssignableFrom(type))
        {
            throw new InvalidOperationException(
                $"The report model has a field of the untyped kind {type.Name} at '{path}'. Its content cannot be classified from its type: "
                + "give it a concrete type (so each string in it is a field of its own) and classify those strings.");
        }

        // A type with a converter of its own writes whatever the converter writes. For a value type (a date, a process key, a 128-bit counter, an
        // enum as text) that is a number or a short token and not free text; for a class or record it can be anything, so it is as untyped as object.
        if (type.GetCustomAttribute<JsonConverterAttribute>() is not null && !type.IsValueType)
        {
            throw Untyped(type, path, "a type with a converter of its own");
        }

        if (type.IsPrimitive || type.IsEnum || type == typeof(decimal) || type == typeof(DateTime) || type == typeof(TimeSpan)
            || type == typeof(DateTimeOffset) || type.GetCustomAttribute<JsonConverterAttribute>() is not null)
        {
            return;
        }

        // A collection that does not say what it holds (IEnumerable, IList, ICollection, IDictionary, ArrayList, Hashtable, Array) is a list of object.
        if (IsUntypedCollection(type))
        {
            throw Untyped(type, path, "a collection that does not name its item type");
        }

        if (ItemTypeOfDictionary(type) is { } dictionaryValue)
        {
            Visit(dictionaryValue, path + ".*", stack, found);
            return;
        }

        if (type.IsArray)
        {
            Visit(type.GetElementType()!, path + "[]", stack, found);
            return;
        }

        if (type != typeof(object) && typeof(IEnumerable).IsAssignableFrom(type) && ItemTypeOfEnumerable(type) is { } item)
        {
            Visit(item, path + "[]", stack, found);
            return;
        }

        if (stack.Contains(type))
        {
            return;
        }

        stack.Add(type);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !property.CanRead
                || property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
            {
                continue;
            }

            var name = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            var propertyPath = path.Length == 0 ? name : path + "." + name;
            if (property.GetCustomAttribute<JsonConverterAttribute>() is not null)
            {
                // A property with its own converter: a number, a date or an enum as text is not free text, but a string or an object
                // (a class, a record, a list) can be written as anything, so it cannot be classified from its type.
                var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (propertyType.IsValueType)
                {
                    continue;
                }

                throw Untyped(propertyType, propertyPath, "a property with a converter of its own");
            }

            Visit(property.PropertyType, propertyPath, stack, found);
        }

        stack.RemoveAt(stack.Count - 1);
    }

    private static InvalidOperationException Untyped(Type type, string path, string why) =>
        new($"The report model has a field of the untyped kind {type.Name} at '{path}' ({why}). Its content cannot be classified from its type: "
            + "give it a concrete type (so each string in it is a field of its own) and classify those strings.");

    private static bool IsUntypedCollection(Type type)
    {
        if (type == typeof(string) || type.IsArray && type.GetElementType() is not null)
        {
            return false;
        }

        if (type == typeof(Array) || (typeof(IDictionary).IsAssignableFrom(type) && ItemTypeOfDictionary(type) is null))
        {
            return true;
        }

        return typeof(IEnumerable).IsAssignableFrom(type) && ItemTypeOfDictionary(type) is null && ItemTypeOfEnumerable(type) is null;
    }

    private static Type? ItemTypeOfDictionary(Type type)
    {
        foreach (var candidate in new[] { type }.Concat(type.GetInterfaces()))
        {
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() is var d
                && (d == typeof(IDictionary<,>) || d == typeof(IReadOnlyDictionary<,>)))
            {
                return candidate.GetGenericArguments()[1];
            }
        }

        return null;
    }

    private static Type? ItemTypeOfEnumerable(Type type)
    {
        foreach (var candidate in new[] { type }.Concat(type.GetInterfaces()))
        {
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                return candidate.GetGenericArguments()[0];
            }
        }

        return null;
    }
}
