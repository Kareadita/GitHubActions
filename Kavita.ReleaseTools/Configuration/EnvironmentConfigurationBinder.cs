using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;

namespace Kavita.ReleaseTools.Configuration;

/// <summary>
/// Fills properties marked with <see cref="FromEnvironmentAttribute"/> from the environment, after
/// the YAML configuration has been read.
/// </summary>
public static class EnvironmentConfigurationBinder
{

    private const char ListSeparator = ',';
    private const char EntrySeparator = ';';
    private const char KeyValueSeparator = '=';
    private const StringSplitOptions SplitOptions = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;

    private static readonly HashSet<Type> ListTypes =
    [
        typeof(List<>), typeof(IList<>), typeof(ICollection<>),
        typeof(IEnumerable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>)
    ];

    private static readonly HashSet<Type> DictionaryTypes =
    [
        typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>)
    ];

    public static void Apply(object? target, Func<string, string?>? getVariable = null)
    {
        if (target is null) return;

        Bind(target, getVariable ?? Environment.GetEnvironmentVariable, target.GetType().Name);
    }

    private static void Bind(object target, Func<string, string?> getVariable, string path)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            // Indexers can't be read without arguments
            if (property.GetIndexParameters().Length > 0) continue;

            var propertyPath = $"{path}.{property.Name}";

            if (TryBindFromEnvironment(target, property, propertyPath, getVariable)) continue;

            if (property.GetValue(target) is IHasEnvironmentValues nested)
            {
                Bind(nested, getVariable, propertyPath);
            }
        }
    }

    /// <summary>
    /// Binds the property when it carries <see cref="FromEnvironmentAttribute"/>.
    /// </summary>
    /// <returns>
    /// Whether the property was an environment value, so the caller knows not to look for nested
    /// sections inside it.
    /// </returns>
    private static bool TryBindFromEnvironment(object target, PropertyInfo property, string propertyPath,
        Func<string, string?> getVariable)
    {
        if (property.GetCustomAttribute<FromEnvironmentAttribute>() is not { } attribute) return false;

        if (!property.CanWrite)
        {
            throw new InvalidOperationException(
                $"{propertyPath} is marked with FromEnvironment, but has no setter");
        }

        var value = getVariable(attribute.VariableName);
        if (string.IsNullOrWhiteSpace(value)) return true;

        property.SetValue(target, ConvertValue(value, attribute.VariableName, propertyPath, property.PropertyType));
        return true;
    }

    private static object? ConvertValue(string value, string variableName, string propertyPath, Type type)
    {
        var targetType = Nullable.GetUnderlyingType(type) ?? type;

        try
        {
            if (TryConvertDictionary(value, variableName, propertyPath, targetType, out var dictionary))
                return dictionary;

            if (TryConvertList(value, variableName, propertyPath, targetType, out var list))
                return list;

            return targetType.IsEnum
                ? Enum.Parse(targetType, value, ignoreCase: true)
                : TypeDescriptor.GetConverter(targetType).ConvertFromInvariantString(value);
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Cannot parse environment variable {variableName} ('{value}') as {targetType.Name} for {propertyPath}",
                e);
        }
    }

    private static bool TryConvertDictionary(string value, string variableName, string propertyPath, Type type, out object? result)
    {
        result = null;
        if (!IsGenericOf(type, DictionaryTypes)) return false;

        var args = type.GetGenericArguments();
        var dictionary = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(args))!;

        foreach (var entry in value.Split(EntrySeparator, SplitOptions))
        {
            var separatorIndex = entry.IndexOf(KeyValueSeparator);
            if (separatorIndex <= 0)
                throw new FormatException($"Entry '{entry}' is not in key{KeyValueSeparator}value form.");

            var key = ConvertValue(entry[..separatorIndex].Trim(), variableName, propertyPath, args[0])!;
            var val = ConvertValue(entry[(separatorIndex + 1)..].Trim(), variableName, propertyPath, args[1]);

            dictionary[key] = val;
        }

        result = dictionary;
        return true;
    }

    private static bool TryConvertList(string value, string variableName, string propertyPath, Type type, out object? result)
    {
        result = null;
        if (!IsGenericOf(type, ListTypes)) return false;

        var elementType = type.GetGenericArguments()[0];
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;

        foreach (var item in value.Split(ListSeparator, SplitOptions))
            list.Add(ConvertValue(item, variableName, propertyPath, elementType));

        result = list;
        return true;
    }

    private static bool IsGenericOf(Type type, HashSet<Type> genericDefinitions) => type.IsGenericType && genericDefinitions.Contains(type.GetGenericTypeDefinition());
}
