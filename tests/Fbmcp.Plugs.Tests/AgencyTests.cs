// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Plugs.AgencyListings;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.Tests;

public sealed class AgencyTests : IDisposable
{
    private readonly FakeSite _site = new();
    private readonly Clock _clock = new() { Now = new DateTimeOffset(2026, 12, 24, 21, 0, 0, TimeSpan.Zero) };
    private readonly Dictionary<string, string> _pages = [];

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public AgencyTests() => _site.Handle = q =>
    {
        if (q.RawUrl == "/map.xml")
        {
            return FakeSite.Answer.Text("""<?xml version="1.0"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:image="http://www.google.com/schemas/sitemap-image/1.1">"""
                + string.Concat(_pages.Keys.Select(p => $"<url><loc>{_site.Url}{p}</loc><image:image><image:loc>{_site.Url}/buy/photo/x.jpg</image:loc></image:image></url>"))
                + $"<url><loc>{_site.Url}/new-projects/x/</loc></url></urlset>");
        }
        return _pages.TryGetValue(q.RawUrl!, out string? page) && page != "404" ? FakeSite.Answer.Text(page) : new(page == "404" ? 404 : 403);
    };

    public void Dispose() => _site.Dispose();

    /// <summary>A page built like providentestate.com's, with made-up facts.</summary>
    private static string Provident(string id, string price, string purpose = "For Sale", string beds = "<li>1 Bed</li>", string extra = "") => $"""
        <html><script>var x = "Key Information";</script><body><nav>AED</nav><h1>Flat with a view</h1><p>{price}</p><h2>Flat with a view</h2>
        <h3>Apartment for Sale in Hillsedge</h3><span>,</span><a>Dubai Hills</a><span>,</span><a>Dubai Hills Estate</a><span>,</span><a>Dubai</a>
        <ul>{beds}<li>2 Baths</li><li>1,711 sq ft</li></ul><h4>Key Information</h4>
        <dt>Property Type</dt><dd>Apartment</dd><dt>Purpose</dt><dd>{purpose}</dd><dt>Completion</dt><dd>Off-plan</dd>
        <dt>Furnishing Type</dt><dd>Unfurnished</dd><dt>Property ID</dt><dd>{id}</dd>{extra}<h4>Description</h4><p>Call Jane Agent</p>
        <p>DLD Permit Number</p><p>1234567890</p><p>Jane Agent</p></body></html>
        """;

    private Task<PlugReply> Fetch(string? cursor) => PlugHost.RunAsync(
        _site.Request(cursor, ("site", "provident"), ("sitemap", _site.Url + "/map.xml")),
        (r, http, ct) => new ListingsPlug(r, http, _clock).FetchAsync(ct), default, FakeSite.Fast);

    [Fact]
    public async Task A_day_has_one_row_per_listing_and_is_read_once()
    {
        _pages["/buy/flat-1/"] = Provident("PS-1", "AED 1,970,888");
        _pages["/let/flat-2/"] = Provident("PR-2", "AED 154,000", "For rent", "<li>Studio</li>", "<dt>Cheques</dt><dd>4</dd><dt>Rental Period</dt><dd>Yearly</dd>");
        _pages["/buy/gone/"] = "404";
        PlugReply reply = await Fetch(null);
        Assert.True(reply.Status == PlugReply.Ready, reply.Message);
        List<Dictionary<string, string>> rows = _site.Rows(reply);
        Assert.Equal(2, rows.Count);
        Dictionary<string, string> a = rows[0];
        // 21:00 UTC is already the next day in Dubai.
        Assert.Equal(("2026-12-25", "PS-1", "sale", "Apartment"), (a["date"], a["listing_id"], a["purpose"], a["property_type"]));
        Assert.Equal(("Dubai", "Dubai Hills Estate", "Hillsedge"), (a["city"], a["area"], a["building"]));
        Assert.Equal(("1", "2", "1711", "1970888", "1151.89"), (a["bedrooms"], a["bathrooms"], a["size_sqft"], a["price_aed"], a["price_aed_sqft"]));
        Assert.Equal(("1234567890", "Off-plan", "Unfurnished"), (a["permit"], a["completion"], a["furnishing"]));
        Assert.Equal(("rent", "0", "Yearly"), (rows[1]["purpose"], rows[1]["bedrooms"], rows[1]["rental_period"]));
        Assert.DoesNotContain("Jane", File.ReadAllText(Path.Combine(_site.OutDir, "listings.csv")), StringComparison.Ordinal);

        Assert.Equal(PlugReply.Nothing, (await Fetch(reply.Cursor)).Status);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal("2026-12-26", _site.Rows(await Fetch(reply.Cursor))[0]["date"]);
    }

    [Fact]
    public async Task A_refused_read_stops_and_the_next_one_goes_on()
    {
        _pages["/buy/flat-1/"] = Provident("PS-1", "AED 1");
        _pages["/buy/flat-2/"] = Provident("PS-2", "AED 2");
        Func<System.Net.HttpListenerRequest, FakeSite.Answer> normal = _site.Handle;
        _site.Handle = q => q.RawUrl == "/buy/flat-2/" ? new(403) : normal(q);
        PlugReply refused = await Fetch(null);
        Assert.Equal(PlugReply.Failed, refused.Status);
        Assert.Contains("403", refused.Message, StringComparison.Ordinal);

        _site.Handle = normal;
        PlugReply rest = await Fetch(null);
        Assert.Equal(2, _site.Rows(rest).Count);
        Assert.Equal(1, _site.Asked.Count(a => a == "/buy/flat-1/"));
    }

    [Fact]
    public async Task A_site_that_changed_fails()
    {
        for (int i = 0; i < 4; i++) _pages[$"/buy/flat-{i}/"] = "<html><body>A new design</body></html>";
        Assert.Contains("the site changed", (await Fetch(null)).Message, StringComparison.Ordinal);
        for (int i = 0; i < 4; i++) _pages[$"/buy/flat-{i}/"] = Provident($"PS-{i}", "Price on request");
        Assert.Contains("show a price", (await Fetch(null)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nas_Luxury_pages_are_read()
    {
        var site = new NasLuxury();
        Listing l = site.Read("""
            <script type="application/ld+json">{"priceCurrency":"USD"}</script><h2>Address</h2><strong>City:</strong><span>Al Reem Island</span>
            <strong>State/county:</strong><span>Abu Dhabi</span><strong>Area:</strong><span>Shams Abu Dhabi</span><strong>Country:</strong><span>United Arab Emirates</span>
            <h2>Details</h2><strong>Property ID</strong><span>N-1</span><strong>Price</strong><span>AED105,000</span><strong>Property Size</strong><span>1035</span>
            <strong>Bedrooms</strong><span>2</span><strong>Bathrooms</strong><span>3</span><strong>Property Type</strong><span>Apartment</span>
            <strong>Property Status</strong><span>Residential Rent</span><h2>Contact Information</h2>
            """, new Uri("https://nasluxury.com/property/x/"))!;
        Assert.Equal(("N-1", "rent", "Apartment", "Abu Dhabi", "Al Reem Island", "Shams Abu Dhabi", "2", "3"),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((1035m, 105000m), (l.Size, l.Price));
        Assert.True(site.IsListing(new Uri("https://nasluxury.com/property/x/")));
        Assert.False(site.IsListing(new Uri("https://nasluxury.com/ar/property/x/")));
        Assert.False(site.IsListing(new Uri("https://nasluxury.com/property/")));
    }

    [Fact]
    public void Moonstay_pages_are_read()
    {
        var site = new Moonstay();
        var page = new Uri("https://www.moonstayad.com/properties/sky-tower-ms-0102");
        static string Html(string label) => $"""
            <title>2 Bedroom Apartment</title><h1>Sky Tower</h1><p>Apartment</p><b>2</b><i>Bedrooms</i><b>3</b><i>Bathrooms</i><b>1320</b><i>Sq.Ft.</i>
            <p>{label}</p><p>AED</p><p>155000</p><p>Apartment in Shams</p><h2>Property Information</h2><p>Madhmoun Permit</p><p>2026000#2025000</p><p>Jane Agent</p>
            <h2>Address</h2><p>Sky Tower</p><p>Abu Dhabi</p><p>Al Reem Island</p>
            """;
        Listing l = site.Read(Html("Rent per year price"), page)!;
        Assert.Equal(("MS-0102", "rent", "Apartment", "Abu Dhabi", "Al Reem Island", "Sky Tower", "2", "3"),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((1320m, 155000m, "Yearly", "2026000"), (l.Size, l.Price, l.RentalPeriod, l.Permit));
        l = site.Read(Html("Starting price from"), page)!;
        Assert.Equal(("sale", "Off-plan", ""), (l.Purpose, l.Completion, l.RentalPeriod));
        Assert.Null(site.Read(Html("Something new"), page));
        Assert.True(site.IsListing(page));
        Assert.False(site.IsListing(new Uri("https://www.moonstayad.com/ar/properties/sky-tower-ms-0102")));
        Assert.False(site.IsListing(new Uri("https://www.moonstayad.com/properties/radiant-elite-tower")));
    }

    [Fact]
    public void SkoReal_pages_are_read_in_English_and_a_lowered_price_counts()
    {
        var site = new SkoReal();
        var listed = new Uri("https://skoreal.gr/property/26933");
        Assert.True(site.IsListing(listed));
        Assert.False(site.IsListing(new Uri("https://skoreal.gr/print/26933")));
        Assert.Equal("https://skoreal.gr/en/property/26933", site.Page(listed).AbsoluteUri);
        Listing l = site.Read("""
            <title>For Rent Apartment 65 sq.m. Sikies</title><p>Property: 26933</p><h1>For Rent Apartment 65 sq.m. Sikies</h1>
            <p>Thessaloniki - Suburbs, Sikies, Agioi Theodoroi</p><s>1.500 €</s><b>1.470 €</b><p>22,62 € / sq.m.</p><p>Property Code: 26933</p><p>Jane Agent</p>
            <h2>Information</h2><b>Code:</b><i>26933</i><b>Area:</b><i>65,5 sq.m</i><b>Rooms:</b><i>2</i><b>Bathroom:</b><i>1</i><b>Floor:</b><i>Ground floor</i>
            <b>Condition:</b><i>New-built</i><b>Year built:</b><i>2025</i><b>Energy Class:</b><i>Β+</i>
            <b>Renovation Year:</b><i>2026</i><b>Heating:</b><i>Underfloor Heating - Natural gas</i><b>Layout:</b><i>on the facade</i><b>Balconies:</b><i>20 sq.m.</i>
            <b>Additional</b><i>Furnished</i><i>Orientation: East-Meridian</i><b>Contact</b><i>Orientation: West</i>
            """, site.Page(listed))!;
        Assert.Equal(("26933", "rent", "Apartment", "Thessaloniki - Suburbs", "Sikies", "Agioi Theodoroi", "2", "1"),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((65.5m, 1470m, "Monthly", "New-built", "2025", "B+"), (l.Size, l.Price, l.RentalPeriod, l.Completion, l.YearBuilt, l.EnergyClass));
        Assert.Equal("2026-12-25,26933,rent,Apartment,Thessaloniki - Suburbs,Sikies,Agioi Theodoroi,2,1,65.5,1470,22.44,Monthly,New-built,Ground floor,2025,2026,B+,Furnished,Gas,Underfloor,South-East,Front,20,https://x.test/",
            l.Line(site.Market, "2026-12-25", "https://x.test/"));
    }

    [Fact]
    public void Every_market_has_the_same_home_facts_and_a_missing_one_stays_empty()
    {
        const string home = ",floor,year_built,renovation_year,energy_class,furnishing,heating,heating_system,orientation,position,balcony_";
        var bare = new Listing { Id = "1", Purpose = "sale" };
        foreach (Market market in new[] { Market.Greece, Market.Emirates })
        {
            Assert.EndsWith($"{home}{market.Unit},url", market.Header, StringComparison.Ordinal);
            string line = bare.Line(market, "2026-12-25", "");
            Assert.Equal(market.Header.Split(',').Length, line.Split(',').Length);
            Assert.EndsWith(",,,,,,,,,,,", line, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Underfloor Heating - Heat pump", "Heat pump", "Underfloor")]
    [InlineData("Individual - Petrol", "Oil", "Individual")]
    [InlineData("Autonomous - natural gas", "Gas", "Autonomous")]
    [InlineData("Central - oil", "Oil", "Central")]
    [InlineData("Fan coil", "Fan coil", "")]
    [InlineData("", "", "")]
    public void Heating_words(string text, string heating, string system) =>
        Assert.Equal((heating, system), (HomeWords.Heating(text), HomeWords.HeatingSystem(text)));

    [Theory]
    [InlineData("Corner - through-apartment - front facing", "Corner")]
    [InlineData("Through-apartment - front facing", "Through")]
    [InlineData("Side to side", "Through")]
    [InlineData("on the facade", "Front")]
    [InlineData("Side", "Side")]
    [InlineData("", "")]
    public void Position_words(string text, string word) => Assert.Equal(word, HomeWords.Position(text));

    [Theory]
    [InlineData("East-Meridian", "South-East")]
    [InlineData("South - East", "South-East")]
    [InlineData("West", "West")]
    [InlineData("Towards the park", "Towards the park")]
    public void Orientation_words(string text, string word) => Assert.Equal(word, HomeWords.Orientation(text));

    [Theory]
    [InlineData("1.854,40 sq.m.", "1854.40")]
    [InlineData("399.000 €", "399000")]
    [InlineData("60.5 sq.m", "60.5")]
    [InlineData("2318 sq.m", "2318")]
    [InlineData("on request", null)]
    public void Greek_numbers(string text, string? number) =>
        Assert.Equal(number is null ? null : decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture), PageText.GreekNumber(text));

    [Fact]
    public void Invista_pages_are_read_without_the_similar_properties()
    {
        var site = new Invista();
        var page = new Uri("https://invista.gr/60888/x?locale=en_US");
        Listing l = site.Read("""
            <h1>Shop</h1><p>€1,300/month</p><p>Kalamaria / Votsi</p><b>Property code</b><i>60888</i><b>Square meters</b><i>30.5 m²</i><b>County</b><i>Thessaloniki - Suburbs</i>
            <h2>Property details</h2><b>Property type</b><i>Shop</i><b>Transaction</b><i>Rent</i><b>Energy class</b><i>C</i><b>Floor</b><i>Ground floor</i>
            <b>Siting</b><i>Corner</i><b>Balcony area</b><i>15 m²</i><b>Heating system</b><b>Orientation</b><i>West</i>
            <h2>Description</h2><p>Call Jane</p><p>Rooms</p><p>9</p><b>Bathrooms</b><i>7</i><label>Furnished</label>
            """, page)!;
        Assert.Equal(("60888", "rent", "Shop", "Thessaloniki - Suburbs", "Kalamaria", "Votsi", "", ""),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((30.5m, 1300m, "C", "Ground floor"), (l.Size, l.Price, l.EnergyClass, l.Floor));
        // "Furnished" below the details belongs to the search form.
        Assert.Equal(("Corner", 15m, "", "West", ""), (l.Position, l.Balcony, l.Heating, l.Orientation, l.Furnishing));
        Assert.True(site.IsListing(page));
        Assert.False(site.IsListing(new Uri("https://invista.gr/60888/x")));
    }

    [Fact]
    public void Kentriki_pages_are_read_and_the_link_that_names_an_employee_is_not_kept()
    {
        var site = new Kentriki();
        var page = new Uri("https://www.kentriki.gr/properties/jane-agent/7854-flat/");
        static string Html(string price) => $$"""
            <script type="application/ld+json">{"@type":"ListItem","position":3,"name":"Residential","item":"x"}</script><p>Nydri, Lefkada, Ionian Islands</p><p>ADD TO FAVORITES</p>
            <h1>Flat</h1><b>ID:</b><i>7854</i><p>FOR SALE</p><p>{{price}}</p><p>81m<sup>2</sup></p><p>Size</p><p>2</p><p>Bedrooms</p><p>1</p><p>Bathrooms</p><h2>Description</h2><p>Jane</p>
            """;
        Assert.True(site.IsListing(page));
        Assert.Equal("", site.Link(page));
        Listing l = site.Read(Html("€380,000"), page)!;
        Assert.StartsWith("7854-", l.Id, StringComparison.Ordinal);
        // Another employee is still the same home; another home of the project is not.
        Assert.Equal(l.Id, site.Read(Html("€380,000"), new Uri("https://www.kentriki.gr/properties/john-agent/7854-flat/"))!.Id);
        Assert.NotEqual(l.Id, site.Read(Html("€380,000"), new Uri("https://www.kentriki.gr/properties/jane-agent/7854-penthouse/"))!.Id);
        Assert.Equal(("sale", "Residential", "Ionian Islands", "Lefkada", "Nydri", "2", "1"),
            (l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((81m, 380000m), (l.Size, l.Price));
        Assert.Null(site.Read(Html("Price on application"), page)!.Price);
    }

    [Fact]
    public void Barnes_pages_are_read_and_a_sold_one_is_closed()
    {
        var site = new Barnes();
        var page = new Uri("https://barnes-greece.com/properties/buy/unique-apartment");
        static string Html(string badge) => $"""
            <title>Unique Apartment | Neo Faliro, Southern Suburbs | BARNES</title><a>Contact</a>{badge}<h1>Unique Apartment | Neo Faliro, Southern Suburbs</h1><b>€</b><b>370,000</b>
            <p>55 m²</p><p>Reference : 13182-S</p><h2>Unique Apartment | Neo Faliro, Southern Suburbs</h2><h3>Characteristics</h3><b>REFERENCE</b><i>13182-S</i><b>TYPE</b><i>Apartment</i>
            <b>E.P.C</b><i>Soon Available</i><b>LOCATION</b><i>Neo Faliro</i><b>PLOT AREA</b><i>563.38 m²</i><b>BUILDING AREA</b><i>55 m²</i><b>FLOOR</b><i>6</i><b>BEDROOMS</b><i>1</i><h3>Amenities</h3><p>Jane</p>
            """;
        Listing l = site.Read(Html("<i>New</i>"), page)!;
        Assert.Equal(("13182-S", "sale", "Apartment", "Southern Suburbs", "Neo Faliro", "1", "6", ""),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Bedrooms, l.Floor, l.EnergyClass));
        Assert.Equal((55m, 370000m, false), (l.Size, l.Price, l.Closed));
        Assert.True(site.Read(Html("<i>Sold</i>"), page)!.Closed);
        Assert.True(site.IsListing(page));
        Assert.False(site.IsListing(new Uri("https://barnes-greece.com/el/properties/buy/unique-apartment")));
    }

    [Fact]
    public void Greca_House_pages_are_read()
    {
        var site = new GrecaHouse();
        var sale = new Uri("https://grecahouse.com/en/properties/108606-apartment-dafni-42sqm");
        static string Html(string price, string place) => $"""
            <a>Properties</a><h1>Flat</h1><p>{place}</p><p>Property ID :</p><p>GH-108606</p>{price}<b>2</b><i>Beds</i><i>•</i><b>1</b><i>Baths</i><i>•</i><b>42.15 m²</b><i>Area</i>
            <b>Type :</b><i>Apartment</i><b>Region :</b><i>Athens South</i><p>Call Jane</p><h2>Property Specifications</h2><b>Floor</b><i>Floor 1</i><b>Bedrooms</b><i>2</i>
            <b>Energy class</b><i>Pending</i><b>Condition</b><i>Under construction</i><b>Heating Type</b><i>Heat pump</i><b>Orientation</b><i>Front facing</i><b>Furnished</b><i>✓</i><h2>Interested in this property?</h2><b>Year built</b><i>1900</i>
            """;
        Listing l = site.Read(Html("<p>€248,000</p><p>€5,884/m²</p>", "Athens - Southern Suburbs, Dafni, Ano Dafni"), sale)!;
        Assert.Equal(("GH-108606", "sale", "Apartment", "Athens South", "Dafni", "Ano Dafni", "2", "1"),
            (l.Id, l.Purpose, l.PropertyType, l.City, l.Area, l.Building, l.Bedrooms, l.Bathrooms));
        Assert.Equal((42.15m, 248000m, "Under construction", "Floor 1", "", ""), (l.Size, l.Price, l.Completion, l.Floor, l.YearBuilt, l.EnergyClass));
        Assert.Equal(("Heat pump", "Front facing", "", "Furnished"), (l.Heating, l.Position, l.Orientation, l.Furnishing));
        l = site.Read(Html("<p>€2,700/month</p><p>€15/m²/month</p>", "Palaio Faliro"), sale)!;
        Assert.Equal(("rent", 2700m, "Monthly", "Palaio Faliro", ""), (l.Purpose, l.Price, l.RentalPeriod, l.Area, l.Building));
        Assert.Null(site.Read(Html("<p>Price on request</p>", "Dafni"), sale)!.Price);
        Assert.True(site.IsListing(sale));
        Assert.False(site.IsListing(new Uri("https://grecahouse.com/el/properties/108606-dafni")));
        Assert.False(site.IsListing(new Uri("https://grecahouse.com/en/properties/region/athens-center")));
    }

    [Fact]
    public void A_price_of_one_means_no_price()
    {
        Assert.Null(new Listing { Id = "1", Purpose = "sale", Price = 1, Size = 50 }.Price);
        Assert.Equal(300, new Listing { Id = "1", Purpose = "rent", Price = 300 }.Price);
    }
}
