// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.AgencyListings;

/// <summary>
/// What differs between countries: currency, unit, the names of places and the clock that names the day. The facts of the
/// home itself (<see cref="Home"/>) are the same columns everywhere; what an agency does not publish stays empty.
/// </summary>
public sealed record Market
{
    private const string Home = "floor,year_built,renovation_year,energy_class,furnishing,heating,heating_system,orientation,position";

    /// <summary>The columns between the type of the home and its facts.</summary>
    public required string Own { get; init; }

    /// <summary>sqm or sqft, as in the names of the columns.</summary>
    public required string Unit { get; init; }

    public string Header => $"date,listing_id,purpose,property_type,{Own},{Home},balcony_{Unit},url";

    /// <summary>The column that holds the price.</summary>
    public required string Price { get; init; }

    /// <summary>The offset from UTC. Greece keeps winter time all year: the day only names the read.</summary>
    public required TimeSpan Clock { get; init; }

    public required Func<Listing, IReadOnlyList<string>> Cells { get; init; }

    public static Market Emirates { get; } = new()
    {
        Own = "city,area,building,bedrooms,bathrooms,size_sqft,price_aed,price_aed_sqft,rental_period,completion,permit",
        Unit = "sqft",
        Price = "price_aed",
        Clock = TimeSpan.FromHours(4),
        Cells = l => [l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms, Listing.Text(l.Size), Listing.Text(l.Price), Listing.Text(l.Rate),
            l.RentalPeriod, l.Completion, l.Permit],
    };

    public static Market Greece { get; } = new()
    {
        Own = "region,area,neighbourhood,bedrooms,bathrooms,size_sqm,price_eur,price_eur_sqm,rental_period,condition",
        Unit = "sqm",
        Price = "price_eur",
        Clock = TimeSpan.FromHours(2),
        Cells = l => [l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms, Listing.Text(l.Size), Listing.Text(l.Price), Listing.Text(l.Rate),
            l.RentalPeriod, l.Completion],
    };
}

/// <summary>
/// The facts of one listing on one day. No description, photo, name or phone number: only what statistics need.
/// </summary>
public sealed record Listing
{
    public required string Id { get; init; }

    /// <summary>sale or rent.</summary>
    public required string Purpose { get; init; }

    public string PropertyType { get; init; } = "";

    /// <summary>The city; in Greece the region.</summary>
    public string City { get; init; } = "";

    public string Area { get; init; } = "";

    /// <summary>The building; in Greece the neighbourhood.</summary>
    public string Building { get; init; } = "";

    public string Bedrooms { get; init; } = "";
    public string Bathrooms { get; init; } = "";

    /// <summary>In the unit of the market: square feet or square metres.</summary>
    public decimal? Size { get; init; }

    /// <summary>In the currency of the market. Null when the site shows no price ("price on request"); a price of 1 means the same.</summary>
    public decimal? Price { get; init => field = value > 1 ? value : null; }

    public string RentalPeriod { get; init; } = "";

    /// <summary>Ready or off-plan; in Greece the condition.</summary>
    public string Completion { get; init; } = "";

    public string Permit { get; init; } = "";

    // The facts of the home: the same for every agency, in the words of HomeWords.
    public string Floor { get; init; } = "";
    public string YearBuilt { get; init; } = "";
    public string RenovationYear { get; init; } = "";
    public string EnergyClass { get; init; } = "";
    public string Furnishing { get; init; } = "";

    /// <summary>As the agency writes it, such as "Underfloor Heating - Natural gas"; it fills two columns.</summary>
    public string Heating { get; init; } = "";

    public string Orientation { get; init; } = "";
    public string Position { get; init; } = "";

    /// <summary>In the unit of the market.</summary>
    public decimal? Balcony { get; init; }

    /// <summary>True when the page says sold or rented: its price is no longer asked.</summary>
    public bool Closed { get; init; }

    public decimal? Rate => Price is { } p && Size is > 0 and { } s ? Math.Round(p / s, 2, MidpointRounding.AwayFromZero) : null;

    public string Line(Market market, string day, string link)
    {
        ArgumentNullException.ThrowIfNull(market);
        return CsvLine.Of([day, Id, Purpose, PropertyType, .. market.Cells(this), Floor, YearBuilt, RenovationYear, EnergyClass, Furnishing,
            HomeWords.Heating(Heating), HomeWords.HeatingSystem(Heating), HomeWords.Orientation(Orientation), HomeWords.Position(Position),
            Text(Balcony), link]);
    }

    internal static string Text(decimal? d) => d?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>One agency's website: where its listings are and how a listing page reads.</summary>
public interface IAgencySite
{
    string Name { get; }

    Market Market => Market.Emirates;

    Uri Sitemap { get; }

    /// <summary>True for the page of one listing, in one language.</summary>
    bool IsListing(Uri url);

    /// <summary>The page to read for an address in the site map: the English one.</summary>
    Uri Page(Uri listed) => listed;

    /// <summary>The link to keep with the row; "" when the address names a person.</summary>
    string Link(Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.AbsoluteUri;
    }

    /// <summary>The facts on a listing's page, or null when the page does not read like a listing.</summary>
    Listing? Read(string html, Uri page);
}

/// <summary>A page as its visible texts in order, and the ways the sites label a value.</summary>
public sealed partial class PageText
{
    private readonly List<string> _texts = [];

    public PageText(string html)
    {
        string body = Hidden().Replace(html, " ");
        foreach (string piece in Tag().Split(body))
        {
            string text = Space().Replace(WebUtility.HtmlDecode(piece), " ").Trim();
            if (text.Length > 0) _texts.Add(text);
        }
    }

    public IReadOnlyList<string> Texts => _texts;

    /// <summary>The place of <paramref name="text"/> from <paramref name="start"/> on, or -1.</summary>
    public int Find(string text, int start = 0) => start < 0 ? -1 : _texts.IndexOf(text, Math.Min(start, _texts.Count));

    /// <summary>The text after <paramref name="label"/>, or "" when the label is missing or the next text is a label too.</summary>
    public string After(string label, int start, IReadOnlySet<string> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        int at = Find(label, start);
        return at >= 0 && at + 1 < _texts.Count && !labels.Contains(_texts[at + 1]) ? _texts[at + 1] : "";
    }

    /// <summary>The place of the last text before <paramref name="end"/> that fits, at most <paramref name="reach"/> texts back, or -1.</summary>
    public int Back(int end, int reach, Func<string, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(fits);
        for (int i = end - 1; i >= 0 && i >= end - reach; i--)
        {
            if (fits(_texts[i])) return i;
        }
        return -1;
    }

    /// <summary>The first number in a text, "1,970,888" and "AED 1,970,888" included; null without one.</summary>
    public static decimal? Number(string text) =>
        Digits().Match(text) is { Success: true } m
        && decimal.TryParse(m.Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal n) ? n : null;

    /// <summary>The first number in a text written the Greek way: "1.854,40" and "399.000 €". "60.5" is a decimal: a dot groups three digits.</summary>
    public static decimal? GreekNumber(string text)
    {
        if (GreekDigits().Match(text) is not { Success: true } m) return null;
        string n = m.Value;
        if (n.Contains(',', StringComparison.Ordinal) || Grouped().IsMatch(n)) n = n.Replace(".", "", StringComparison.Ordinal).Replace(',', '.');
        return decimal.TryParse(n, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d) ? d : null;
    }

    [GeneratedRegex(@"[0-9][0-9.]*(,[0-9]+)?")]
    private static partial Regex GreekDigits();

    [GeneratedRegex(@"^[0-9]{1,3}(\.[0-9]{3})+$")]
    private static partial Regex Grouped();

    [GeneratedRegex(@"<(script|style|noscript|svg|template)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"[0-9][0-9,]*(\.[0-9]+)?")]
    private static partial Regex Digits();
}
