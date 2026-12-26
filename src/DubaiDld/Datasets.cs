// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

namespace Fbmcp.Plugs.DubaiDld;

/// <summary>
/// One published dataset. <paramref name="Columns"/> are kept under their own names, without "_en". The Arabic twins and
/// load_timestamp, which changes with every publication, are left out.
/// </summary>
internal sealed record Dataset(string Name, int Id, string DateColumn, string[] Columns)
{
    /// <summary>The names in the plug's CSV files.</summary>
    public string Header => string.Join(',', Columns.Select(c => c.EndsWith("_en", StringComparison.Ordinal) ? c[..^3] : c));

    public static Dataset? Of(string name) => All.FirstOrDefault(d => d.Name == name);

    public static readonly Dataset[] All =
    [
        new("transactions", 470061, "instance_date",
        [
            "transaction_id", "instance_date", "trans_group_en", "procedure_name_en", "actual_worth", "meter_sale_price",
            "procedure_area", "property_type_en", "property_sub_type_en", "property_usage_en", "reg_type_en", "rooms_en",
            "area_id", "area_name_en", "building_name_en", "project_name_en", "project_number", "master_project_en",
            "nearest_landmark_en", "nearest_mall_en", "nearest_metro_en", "has_parking", "rent_value", "meter_rent_price",
            "no_of_parties_role_1", "no_of_parties_role_2", "no_of_parties_role_3",
        ]),
        new("rents", 468586, "contract_start_date",
        [
            "contract_id", "line_number", "contract_start_date", "contract_end_date", "contract_reg_type_en", "annual_amount",
            "contract_amount", "actual_area", "no_of_prop", "ejari_bus_property_type_en", "ejari_property_type_en",
            "ejari_property_sub_type_en", "property_usage_en", "tenant_type_en", "is_free_hold", "area_id", "area_name_en",
            "project_name_en", "project_number", "master_project_en", "nearest_landmark_en", "nearest_mall_en", "nearest_metro_en",
        ]),
        new("buildings", 459613, "creation_date",
        [
            "property_id", "creation_date", "parent_property_id", "parcel_id", "building_number", "property_type_en",
            "property_sub_type_en", "land_type_en", "land_number", "land_sub_number", "area_id", "area_name_en",
            "project_id", "project_name_en", "master_project_id", "master_project_en", "zone_id", "actual_area",
            "built_up_area", "common_area", "actual_common_area", "floors", "bld_levels", "rooms", "rooms_en", "flats",
            "offices", "shops", "car_parks", "elevators", "swimming_pools", "is_free_hold", "is_lease_hold",
            "is_registered", "pre_registration_number",
        ]),
        new("price-index", 468732, "first_date_of_month",
        [
            "first_date_of_month",
            "all_monthly_index", "all_quarterly_index", "all_yearly_index",
            "all_monthly_price_index", "all_quarterly_price_index", "all_yearly_price_index",
            "flat_monthly_index", "flat_quarterly_index", "flat_yearly_index",
            "flat_monthly_price_index", "flat_quarterly_price_index", "flat_yearly_price_index",
            "villa_monthly_index", "villa_quarterly_index", "villa_yearly_index",
            "villa_monthly_price_index", "villa_quarterly_price_index", "villa_yearly_price_index",
        ]),
    ];
}
