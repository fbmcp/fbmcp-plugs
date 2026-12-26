// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>
/// nasluxury.com, Abu Dhabi. The structured data in its pages gives the price in the wrong currency (USD), so the
/// visible details are read: they say AED.
/// </summary>
public sealed class NasLuxury : IAgencySite
{
    private static readonly HashSet<string> Labels = new(StringComparer.Ordinal)
    {
        "Property ID", "Price", "Property Size", "Bedrooms", "Bathrooms", "Property Type", "Property Status", "Contact Information",
        "City:", "State/county:", "Area:", "Country:", "Details", "Bedroom", "Bathroom", "Land Area", "Garage", "Year Built",
    };

    private static readonly string[] OtherLanguages = ["/ar/", "/ru/", "/zh-hans/"];

    public string Name => "nas-luxury";

    public Uri Sitemap { get; } = new("https://nasluxury.com/property-sitemap.xml");

    public bool IsListing(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string path = url.AbsolutePath;
        return path.StartsWith("/property/", StringComparison.Ordinal) && path.Length > "/property/".Length
            && !OtherLanguages.Any(l => path.StartsWith(l, StringComparison.Ordinal)) && url.Query.Length == 0;
    }

    public Listing? Read(string html, Uri page)
    {
        var text = new PageText(html);
        int details = text.Find("Property ID");
        if (details < 0) return null;
        string Of(string label) => text.After(label, details, Labels);
        string status = Of("Property Status");
        string? purpose = status.Contains("Rent", StringComparison.OrdinalIgnoreCase) ? "rent"
            : status.Contains("Sale", StringComparison.OrdinalIgnoreCase) || status.Contains("Buy", StringComparison.OrdinalIgnoreCase)
              || status.Contains("Off", StringComparison.OrdinalIgnoreCase) ? "sale" : null;
        string id = Of("Property ID");
        if (id.Length == 0 || purpose is null) return null;
        string price = Of("Price");
        int address = text.Find("City:");
        return new Listing
        {
            Id = id,
            Purpose = purpose,
            PropertyType = Of("Property Type"),
            City = text.After("State/county:", address, Labels),
            Area = text.After("City:", address, Labels),
            Building = text.After("Area:", address, Labels),
            Bedrooms = Of("Bedrooms") is { Length: > 0 } b ? b : Of("Bedroom"),
            Bathrooms = Of("Bathrooms") is { Length: > 0 } t ? t : Of("Bathroom"),
            Size = PageText.Number(Of("Property Size")),
            Price = price.Contains("AED", StringComparison.OrdinalIgnoreCase) ? PageText.Number(price) : null,
            RentalPeriod = purpose == "rent" ? "Yearly" : "",
            Completion = status.Contains("Off", StringComparison.OrdinalIgnoreCase) ? "Off-plan" : "",
        };
    }
}
