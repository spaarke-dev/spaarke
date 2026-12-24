// -----------------------------------------------------------------------------
// OwedItem.cs
//
// #4203 (H9b) — one thing a completed run still owes, with the next step for the operator.
// -----------------------------------------------------------------------------

using System.Text.Json.Serialization;

namespace Sprk.Provisioning.ControlPlane.Models;

/// <summary>Work a completed run leaves for a person.</summary>
/// <param name="Item">What is owed, by name (a setting name; never a value or a record id).</param>
/// <param name="Next">What to run or decide next.</param>
public sealed record OwedItem(
    [property: JsonPropertyName("item")] string Item,
    [property: JsonPropertyName("next")] string Next);
