// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Plugs.AgencyListings;
using Fbmcp.Plugs.Sdk;

return await PlugHost.MainAsync((request, http, ct) => new ListingsPlug(request, http, TimeProvider.System).FetchAsync(ct)).ConfigureAwait(false);
