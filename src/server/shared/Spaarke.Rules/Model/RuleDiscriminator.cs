using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// The schema name of a derived type of a polymorphic model type (the value of its "op", "test", "type" or "on" property), read from
/// the <see cref="JsonDerivedTypeAttribute"/> that registers it. One source of truth: the attribute list is the discriminator table.
/// </summary>
internal static class RuleDiscriminator
{
    private static readonly ConcurrentDictionary<Type, string> Names = new();

    internal static string Of(Type derived, Type polymorphicBase) =>
        Names.GetOrAdd(
            derived,
            static (type, baseType) => baseType.GetCustomAttributes<JsonDerivedTypeAttribute>()
                .Where(a => a.DerivedType == type)
                .Select(a => a.TypeDiscriminator as string)
                .FirstOrDefault()
                ?? throw new InvalidOperationException(type.Name + " is not registered as a derived type of " + baseType.Name + "."),
            polymorphicBase);
}
