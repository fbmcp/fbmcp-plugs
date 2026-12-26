// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>moonstayad.com, Abu Dhabi. The facts come as value and label: "2", "Bedrooms", "1178", "Sq.Ft.", "For Sale price", "AED", "2000000".</summary>
public sealed partial class Moonstay : IAgencySite
{
    private static readonly HashSet<string> None = new(StringComparer.Ordinal);

    public string Name => "moonstay";

    public Uri Sitemap { get; } = new("https://www.moonstayad.com/sitemap.xml");

    /// <summary>Only numbered listings: a page without a number is a whole project.</summary>
    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.AbsolutePath.StartsWith("/properties/", StringComparison.Ordinal) && Number().IsMatch(url.AbsolutePath);
    }

    public Listing? Read(string html, Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = new PageText(html);
        int beds = text.Find("Bedrooms"), info = text.Find("Property Information", beds);
        if (beds < 3 || info < 0 || Number().Match(page.AbsolutePath) is not { Success: true } id) return null;
        int currency = text.Back(info, 8, t => t == "AED");
        if (currency < 0) return null;
        string label = text.Texts[currency - 1];
        bool rent = label.Contains("Rent", StringComparison.OrdinalIgnoreCase);
        if (!rent && !label.Contains("Sale", StringComparison.OrdinalIgnoreCase) && !label.Contains("Starting", StringComparison.OrdinalIgnoreCase)) return null;
        string Before(string unit) => text.Find(unit, beds) is var at && at > 0 && at < info ? text.Texts[at - 1] : "";
        int address = text.Find("Address", info);
        bool placed = address >= 0 && address + 3 < text.Texts.Count;
        return new Listing
        {
            Id = id.Groups[1].Value.ToUpperInvariant(),
            Purpose = rent ? "rent" : "sale",
            PropertyType = text.Texts[beds - 2],
            City = placed ? text.Texts[address + 2] : "",
            Area = placed ? text.Texts[address + 3] : "",
            Building = text.Texts[beds - 3],
            Bedrooms = text.Texts[beds - 1],
            Bathrooms = Before("Bathrooms"),
            Size = PageText.Number(Before("Sq.Ft.")),
            Price = PageText.Number(text.Texts[currency + 1]),
            RentalPeriod = !rent ? "" : label.Contains("month", StringComparison.OrdinalIgnoreCase) ? "Monthly" : "Yearly",
            Completion = label.Contains("Starting", StringComparison.OrdinalIgnoreCase) ? "Off-plan" : "",
            Permit = text.After("Madhmoun Permit", info, None).Split('#')[0] is var permit && permit.All(char.IsAsciiDigit) ? permit : "",
        };
    }

    [GeneratedRegex("-(m[sl]-[0-9]+)$")]
    private static partial Regex Number();
}
