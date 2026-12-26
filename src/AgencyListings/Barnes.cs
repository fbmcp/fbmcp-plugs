// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>barnes-greece.com, Athens and the rest of Greece. Its title ends with the place: "Unique Apartment | Neo Faliro, Southern Suburbs".</summary>
public sealed class Barnes : IAgencySite
{
    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "REFERENCE", "TYPE", "E.P.C", "LOCATION", "PLOT AREA", "BUILDING AREA", "FLOOR", "BEDROOMS", "BATHROOMS", "YEAR BUILT", "Amenities",
    };

    public string Name => "barnes";

    public Market Market => Market.Greece;

    public Uri Sitemap { get; } = new("https://barnes-greece.com/sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.AbsolutePath is var p && url.Query.Length == 0
            && (p.StartsWith("/properties/buy/", StringComparison.Ordinal) || p.StartsWith("/properties/rent/", StringComparison.Ordinal)) && p.Trim('/').Split('/').Length == 3;
    }

    public Listing? Read(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = new PageText(html);
        int top = text.Texts.ToList().FindIndex(t => t.StartsWith("Reference :", StringComparison.Ordinal)), facts = text.Find("Characteristics", top);
        if (top < 0 || facts < 0 || top + 1 >= text.Texts.Count) return null;
        int end = text.Find("Amenities", facts) is >= 0 and var a ? a : Math.Min(facts + 26, text.Texts.Count);
        string Of(string label) => text.Find(label, facts) is >= 0 and var at && at < end ? text.After(label, facts, Labels) : "";
        string id = Of("REFERENCE");
        if (id.Length == 0) return null;
        bool rent = page.AbsolutePath.StartsWith("/properties/rent/", StringComparison.Ordinal);
        // Up from the reference: photos, rooms, size, price and "€", the title, and badges such as "New" or "Sold".
        string title = text.Texts[top + 1];
        int start = text.Back(top, 14, t => t == title);
        int euro = text.Back(top, 10, t => t == "€");
        bool closed = start > 0 && Enumerable.Range(1, 3).Any(i => start - i >= 0 && text.Texts[start - i] is "Sold" or "Rented");
        string place = title.LastIndexOf(" | ", StringComparison.Ordinal) is >= 0 and var bar ? title[(bar + 3)..] : "";
        int comma = place.LastIndexOf(", ", StringComparison.Ordinal);
        string location = Of("LOCATION");
        return new Listing
        {
            Id = id,
            Purpose = rent ? "rent" : "sale",
            Closed = closed,
            PropertyType = Of("TYPE"),
            City = comma < 0 ? place : place[(comma + 2)..],
            Area = location.Length > 0 ? location : comma < 0 ? "" : place[..comma],
            Bedrooms = Of("BEDROOMS"),
            Bathrooms = Of("BATHROOMS"),
            Size = PageText.Number(Of("TYPE") != "Plot" && Of("BUILDING AREA") is { Length: > 0 } built ? built : Of("PLOT AREA")),
            Price = euro > start ? PageText.Number(text.Texts[euro + 1]) : null,
            RentalPeriod = rent ? "Monthly" : "",
            Floor = Of("FLOOR"),
            YearBuilt = Of("YEAR BUILT"),
            EnergyClass = Of("E.P.C") is { Length: <= 2 } epc ? epc : "",
        };
    }
}
