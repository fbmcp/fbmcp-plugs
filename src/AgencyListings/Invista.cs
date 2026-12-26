// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>invista.gr, Thessaloniki and Halkidiki. Above the details: type, price, "Kalamaria / Votsi", then label and value.</summary>
public sealed partial class Invista : IAgencySite
{
    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Property code", "Square meters", "Rooms", "County", "Property type", "Transaction", "Construction year", "Heating system", "Energy class",
        "Floor", "Bathrooms", "Condition", "WC", "Description", "Furnished", "Elevator", "Double glazing",
        "Siting", "Orientation", "Renovation year", "Balcony area",
    };

    public string Name => "invista";

    public Market Market => Market.Greece;

    public Uri Sitemap { get; } = new("https://invista.gr/sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Address().IsMatch(url.AbsolutePath) && url.Query == "?locale=en_US";
    }

    public Listing? Read(string html, Uri page)
    {
        var text = new PageText(html);
        int code = text.Find("Property code"), details = text.Find("Property details", code);
        if (code < 3 || details < 0) return null;
        string id = text.After("Property code", code, Labels);
        string? purpose = text.After("Transaction", details, Labels) switch
        {
            "Sale" => "sale",
            "Rent" => "rent",
            _ => null,
        };
        if (id.Length == 0 || purpose is null) return null;
        int price = text.Back(code, 4, t => t.StartsWith('€'));
        string shown = price < 0 ? "" : text.Texts[price];
        string[] places = text.Texts[code - 1].Split(" / ");
        // The details end at the description; the similar properties below have the same labels.
        int end = text.Find("Description", details) is >= 0 and var d ? d : text.Find("Approximate location", details);
        string Of(string label) => text.Find(label, details) is >= 0 and var at && (end < 0 || at < end) ? text.After(label, details, Labels) : "";
        return new Listing
        {
            Id = id,
            Purpose = purpose,
            PropertyType = Of("Property type"),
            City = text.After("County", code, Labels),
            Area = places[0],
            Building = places.ElementAtOrDefault(1) ?? "",
            Bedrooms = text.Find("Rooms", code) is >= 0 and var rooms && rooms < details ? text.After("Rooms", code, Labels) : "",
            Bathrooms = Of("Bathrooms"),
            Size = PageText.Number(text.After("Square meters", code, Labels)),
            Price = PageText.Number(shown),
            RentalPeriod = purpose == "rent" ? "Monthly" : "",
            Completion = Of("Condition"),
            Floor = Of("Floor"),
            YearBuilt = Of("Construction year"),
            RenovationYear = Of("Renovation year"),
            Furnishing = text.Find("Furnished", details) is >= 0 and var furnished && (end < 0 || furnished < end) ? "Furnished" : "",
            Heating = Of("Heating system"),
            Orientation = Of("Orientation"),
            Position = Of("Siting"),
            Balcony = PageText.Number(Of("Balcony area")),
            EnergyClass = Of("Energy class"),
        };
    }

    [GeneratedRegex("^/[0-9]+/")]
    private static partial Regex Address();
}
