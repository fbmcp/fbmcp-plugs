// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>kentriki.gr, Athens and the rest of Greece. The address of a page holds the name of an employee, so no link is kept.</summary>
public sealed partial class Kentriki : IAgencySite
{
    public string Name => "kentriki";

    public Market Market => Market.Greece;

    public Uri Sitemap { get; } = new("https://www.kentriki.gr/sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Address().IsMatch(url.AbsolutePath) && url.Query.Length == 0;
    }

    public string Link(Uri page) => "";

    public Listing? Read(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = new PageText(html);
        int id = text.Find("ID:");
        if (id < 0 || id + 3 >= text.Texts.Count) return null;
        string? purpose = text.Texts[id + 2] switch
        {
            "FOR SALE" => "sale",
            "FOR RENT" => "rent",
            _ => null,
        };
        if (purpose is null) return null;
        int end = text.Find("Description", id) is >= 0 and var d ? d : Math.Min(id + 20, text.Texts.Count);
        string Before(string label, int back) => text.Find(label, id) is >= 0 and var at && at < end && at - back > id ? text.Texts[at - back] : "";
        string shown = text.Texts[id + 3];
        // "Nydri, Lefkada, Ionian Islands", above the button for favourites.
        int button = text.Back(id, 8, t => t == "ADD TO FAVORITES");
        string[] places = button < 1 ? [] : text.Texts[button - 1].Split(", ");
        return new Listing
        {
            Id = $"{text.Texts[id + 1]}-{Code(page)}",
            Purpose = purpose,
            PropertyType = Category().Match(html) is { Success: true } m ? m.Groups[1].Value : "",
            City = places.Length > 0 ? places[^1] : "",
            Area = places.Length > 1 ? places[^2] : "",
            Building = places.Length > 2 ? places[0] : "",
            Bedrooms = Before("Bedrooms", 1),
            Bathrooms = Before("Bathrooms", 1),
            // "656m", a raised "2", "Size". Thousands come as "1,250" and as "2.090".
            Size = Before("Size", 2) is var size && size.Contains(',', StringComparison.Ordinal) ? PageText.Number(size) : PageText.GreekNumber(size),
            Price = shown.StartsWith('€') ? PageText.Number(shown) : null,
            RentalPeriod = purpose != "rent" ? "" : shown.Contains("week", StringComparison.OrdinalIgnoreCase) ? "Weekly"
                : shown.Contains("day", StringComparison.OrdinalIgnoreCase) || shown.Contains("night", StringComparison.OrdinalIgnoreCase) ? "Daily" : "Monthly",
        };
    }

    /// <summary>The homes of one project share a number. The last step of the address tells them apart; it does not name the employee.</summary>
    private static string Code(Uri page) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(page.AbsolutePath.TrimEnd('/').Split('/')[^1])))[..6];

    [GeneratedRegex("^/properties/[^/]+/[0-9]+[-_]")]
    private static partial Regex Address();

    /// <summary>The third step of the path to the page: Residential, Commercial or Land.</summary>
    [GeneratedRegex("\"position\":3,\"name\":\"([^\"]*)\"")]
    private static partial Regex Category();
}
