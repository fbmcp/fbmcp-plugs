// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>grecahouse.com, mostly Athens. The place, "Property ID :", the price and the main facts stand together; the rest is under "Property Specifications".</summary>
public sealed partial class GrecaHouse : IAgencySite
{
    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Type :", "Region :", "Floor", "Bedrooms", "Rooms", "Living rooms", "Kitchens", "Bathrooms", "WC", "Year built", "Energy class", "Condition",
        "Renovation Year", "Heating Type", "Air conditioning", "Elevator", "Orientation", "View", "Map", "Furnished",
    };

    public string Name => "greca-house";

    public Market Market => Market.Greece;

    public Uri Sitemap { get; } = new("https://grecahouse.com/sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Address().IsMatch(url.AbsolutePath) && url.Query.Length == 0;
    }

    public Listing? Read(string html, Uri page)
    {
        var text = new PageText(html);
        int id = text.Find("Property ID :"), type = text.Find("Type :", id);
        if (id < 1 || type < 0 || type > id + 20) return null;
        string shown = text.Texts[id + 2].StartsWith('€') ? text.Texts[id + 2] : "";
        bool rent = shown.EndsWith("/month", StringComparison.Ordinal) || Rental().IsMatch(page?.AbsolutePath ?? "");
        // "Athens - Center, Pangrati, Profitis Ilias" or "Dafni, Ano Dafni" or "Palaio Faliro".
        string[] places = text.Texts[id - 1].Split(", ");
        string Fact(string unit) => text.Find(unit, id) is >= 0 and var at && at < type ? text.Texts[at - 1] : "";
        int specs = text.Find("Property Specifications", type), end = text.Find("Interested in this property?", specs);
        string Of(string label) => specs >= 0 && text.Find(label, specs) is >= 0 and var at && (end < 0 || at < end) ? text.After(label, specs, Labels) : "";
        return new Listing
        {
            Id = text.Texts[id + 1],
            Purpose = rent ? "rent" : "sale",
            PropertyType = text.After("Type :", type, Labels),
            City = text.After("Region :", type, Labels),
            Area = places.Length > 1 ? places[^2] : places[0],
            Building = places.Length > 1 ? places[^1] : "",
            Bedrooms = Fact("Beds"),
            Bathrooms = Fact("Baths"),
            Size = PageText.Number(Fact("Area") is { Length: > 0 } built ? built : Fact("Plot area")),
            Price = PageText.Number(shown),
            RentalPeriod = rent ? "Monthly" : "",
            Completion = Of("Condition"),
            Floor = Of("Floor"),
            YearBuilt = Of("Year built"),
            RenovationYear = Of("Renovation Year"),
            Furnishing = Of("Furnished") is "Yes" or "✓" ? "Furnished" : "",
            Heating = Of("Heating Type"),
            // This site calls the position in the building "orientation".
            Position = Of("Orientation"),
            EnergyClass = Of("Energy class") is { Length: <= 2 } energy ? energy : "",
        };
    }

    [GeneratedRegex("^/en/properties/[0-9]+-")]
    private static partial Regex Address();

    [GeneratedRegex("/[0-9]+-rent-")]
    private static partial Regex Rental();
}
