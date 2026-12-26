// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>
/// One word per fact for all agencies, so that their homes can be compared. A word that is not known here is kept as
/// the agency wrote it: it shows up in the data and can be added, and nothing is lost.
/// </summary>
public static class HomeWords
{
    private static readonly (string Part, string Word)[] Sources =
    [
        ("natural gas", "Gas"), ("heat pump", "Heat pump"), ("air condition", "Air conditioning"), ("petrol", "Oil"), ("oil", "Oil"),
        ("electric", "Electric"), ("thermal accumulator", "Electric"),
    ];

    private static readonly (string Part, string Word)[] Systems =
        [("underfloor", "Underfloor"), ("individual", "Individual"), ("autonomous", "Autonomous"), ("central", "Central")];

    // The rarer fact first: a corner home is also at the front.
    private static readonly (string Part, string Word)[] Positions =
    [
        ("corner", "Corner"), ("through-apartment", "Through"), ("side to side", "Through"), ("on the facade", "Front"), ("front facing", "Front"),
    ];

    /// <summary>"Underfloor Heating - Heat pump" is heated by a heat pump; "Individual - Petrol" (petroleum) by oil.</summary>
    public static string Heating(string text) => First(Sources, text) ?? text;

    /// <summary>
    /// How the heat gets there, or "" when the agency does not say. Individual is a boiler of the home itself; autonomous is
    /// the building's boiler with the home's own control.
    /// </summary>
    public static string HeatingSystem(string text) => First(Systems, text) ?? "";

    /// <summary>One of eight directions. "East-Meridian" is the Greek way to say south-east.</summary>
    public static string Orientation(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "NORTH" => "North",
            "NORTH-EAST" => "North-East",
            "EAST" => "East",
            "SOUTH-EAST" or "EAST-MERIDIAN" => "South-East",
            "SOUTH" or "MERIDIAN" => "South",
            "SOUTH-WEST" or "WEST-MERIDIAN" => "South-West",
            "WEST" => "West",
            "NORTH-WEST" => "North-West",
            _ => text,
        };
    }

    /// <summary>Where the home is in its building. Of "Corner - through-apartment - front facing" the first word of the list below counts.</summary>
    public static string Position(string text) => First(Positions, text) ?? text;

    private static string? First((string Part, string Word)[] words, string text) =>
        Array.Find(words, w => Starts(text, w.Part)).Word;

    /// <summary>True when a word of the text starts with the part: "oil" is not in "Fan coil" or "Boiler".</summary>
    private static bool Starts(string text, string part)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (int at = text.IndexOf(part, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at == 0 || !char.IsLetter(text[at - 1])) return true;
        }
        return false;
    }
}
