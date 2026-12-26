// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Plugs.DubaiDld;
using Fbmcp.Plugs.Sdk;

return await PlugHost.MainAsync((request, http, ct) => new DubaiPlug(request, http).FetchAsync(ct)).ConfigureAwait(false);
