// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>skoreal.gr, Thessaloniki. The site map names the Greek pages; the English ones have the same facts and English words.</summary>
public sealed partial class SkoReal : IAgencySite
{
    /// <summary>The Greek letters of the energy classes, in the order of the Latin ones.</summary>
    private const string GreekClasses = "ΑΒΓΔΕΖΗ", LatinClasses = "ABCDEFG";

    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Code:", "Area:", "Rooms:", "Spaces:", "Living Room:", "Kitchen:", "Bathroom:", "WC:", "Balconies:", "Floor:", "Heating:", "Condition:",
        "Layout:", "Year built:", "Renovation Year:", "Energy Class:", "Additional",
    };

    public string Name => "skoreal";

    public Market Market => Market.Greece;

    public Uri Sitemap { get; } = new("https://skoreal.gr/sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Address().IsMatch(url.AbsolutePath) && url.Query.Length == 0;
    }

    public Uri Page(Uri listed)
    {
        ArgumentNullException.ThrowIfNull(listed);
        return new Uri(listed, "/en" + listed.AbsolutePath);
    }

    public Listing? Read(string html, Uri page)
    {
        var text = new PageText(html);
        int info = text.Find("Information");
        string id = text.After("Code:", info, Labels);
        int code = text.Find($"Property Code: {id}");
        Match title = text.Texts.Select(t => Title().Match(t)).FirstOrDefault(m => m.Success) ?? Match.Empty;
        if (info < 0 || id.Length == 0 || code < 0 || !title.Success) return null;
        // A lowered price follows the old one, so the last one counts. "€ / sq.m." is a rate.
        int price = text.Back(code, 6, t => t.EndsWith(" €", StringComparison.Ordinal));
        int place = text.Back(code, 8, t => t.Contains(", ", StringComparison.Ordinal)
            && !t.Contains("sq.m.", StringComparison.Ordinal) && !t.Contains('€', StringComparison.Ordinal));
        string[] places = place < 0 ? [] : text.Texts[place].Split(", ");
        string Of(string label) => text.After(label, info, Labels);
        bool rent = title.Groups[1].Value == "Rent";
        // The list after "Additional" ends at the contact; its entries are "Furnished" or "Orientation: West".
        int more = text.Find("Additional", info), end = text.Find("Contact", more);
        string[] extras = more < 0 || end < 0 ? [] : [.. text.Texts.Skip(more).Take(end - more)];
        const string facing = "Orientation: ";
        return new Listing
        {
            Id = id,
            Purpose = rent ? "rent" : "sale",
            PropertyType = title.Groups[2].Value,
            City = places.ElementAtOrDefault(0) ?? "",
            Area = places.ElementAtOrDefault(1) ?? "",
            Building = places.ElementAtOrDefault(2) ?? "",
            Bedrooms = Of("Rooms:"),
            Bathrooms = Of("Bathroom:"),
            Size = PageText.GreekNumber(Of("Area:")),
            Price = price < 0 ? null : PageText.GreekNumber(text.Texts[price]),
            RentalPeriod = rent ? "Monthly" : "",
            Completion = Of("Condition:"),
            Floor = Of("Floor:"),
            YearBuilt = Of("Year built:"),
            RenovationYear = Of("Renovation Year:"),
            Furnishing = extras.Contains("Furnished") ? "Furnished" : "",
            Heating = Of("Heating:"),
            Orientation = extras.FirstOrDefault(t => t.StartsWith(facing, StringComparison.Ordinal))?[facing.Length..] ?? "",
            Position = Of("Layout:"),
            Balcony = PageText.GreekNumber(Of("Balconies:")),
            EnergyClass = string.Concat(Of("Energy Class:").Select(c => GreekClasses.IndexOf(c, StringComparison.Ordinal) is >= 0 and var i ? LatinClasses[i] : c)),
        };
    }

    [GeneratedRegex("^/property/[0-9]+$")]
    private static partial Regex Address();

    [GeneratedRegex(@"^For (Sale|Rent) (.+?) [0-9][0-9.,]* sq\.m\.")]
    private static partial Regex Title();
}
