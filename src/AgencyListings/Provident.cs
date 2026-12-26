// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>providentestate.com, Dubai. Its pages list "Key Information" as label and value.</summary>
public sealed class Provident : IAgencySite
{
    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Property Type", "Purpose", "Completion", "Furnishing Type", "Property ID", "Cheques", "Rental Period", "Description",
    };

    public string Name => "provident";

    public Uri Sitemap { get; } = new("https://providentestate.com/property_sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return (url.AbsolutePath.StartsWith("/buy/", StringComparison.Ordinal) || url.AbsolutePath.StartsWith("/let/", StringComparison.Ordinal))
            && url.AbsolutePath.Trim('/').Contains('/', StringComparison.Ordinal) && url.Query.Length == 0;
    }

    public Listing? Read(string html, Uri page)
    {
        var text = new PageText(html);
        int info = text.Find("Key Information");
        if (info < 0) return null;
        string id = text.After("Property ID", info, Labels);
        string? purpose = text.After("Purpose", info, Labels).ToUpperInvariant() switch
        {
            "FOR SALE" => "sale",
            "FOR RENT" => "rent",
            _ => null,
        };
        if (id.Length == 0 || purpose is null) return null;

        // Above the key information: price, title, "Apartment for Sale in <building>", ",", <area>, ",", <city>, beds, baths, size.
        int price = -1;
        for (int i = info; i >= 0 && i > info - 40; i--)
        {
            if (text.Texts[i].StartsWith("AED ", StringComparison.Ordinal))
            {
                price = i;
                break;
            }
        }
        string beds = "", baths = "";
        decimal? size = null;
        int end = info;
        for (int i = info - 1; i > Math.Max(price, 0) && i > info - 8; i--)
        {
            string t = text.Texts[i];
            if (t.EndsWith(" sq ft", StringComparison.OrdinalIgnoreCase)) size = PageText.Number(t);
            else if (t.EndsWith(" Bath", StringComparison.Ordinal) || t.EndsWith(" Baths", StringComparison.Ordinal)) baths = t.Split(' ')[0];
            else if (t.EndsWith(" Bed", StringComparison.Ordinal) || t.EndsWith(" Beds", StringComparison.Ordinal)) beds = t.Split(' ')[0];
            else if (t.Equals("Studio", StringComparison.OrdinalIgnoreCase)) beds = "0";
            else break;
            end = i;
        }
        (string building, string area, string city) = Place(text, price, end);
        return new Listing
        {
            Id = id,
            Purpose = purpose,
            PropertyType = text.After("Property Type", info, Labels),
            City = city,
            Area = area,
            Building = building,
            Bedrooms = beds,
            Bathrooms = baths,
            Size = size,
            Price = price < 0 ? null : PageText.Number(text.Texts[price]),
            RentalPeriod = text.After("Rental Period", info, Labels),
            Completion = text.After("Completion", info, Labels),
            Furnishing = text.After("Furnishing Type", info, Labels),
            Permit = text.After("DLD Permit Number", info, Labels) is var permit && permit.All(char.IsAsciiDigit) ? permit : "",
        };
    }

    /// <summary>The places before <paramref name="end"/>, from the building to the city, with "," as a text between them.</summary>
    private static (string Building, string Area, string City) Place(PageText text, int price, int end)
    {
        var places = new List<string>();
        for (int i = end - 1; i > Math.Max(price, 0); i -= 2)
        {
            places.Insert(0, text.Texts[i]);
            if (i - 1 <= price || text.Texts[i - 1] != ",") break;
        }
        if (places.Count < 2) return ("", "", "");
        int at = places[0].LastIndexOf(" in ", StringComparison.OrdinalIgnoreCase);
        return (at < 0 ? "" : places[0][(at + 4)..], places.Count > 2 ? places[^2] : "", places[^1]);
    }
}
