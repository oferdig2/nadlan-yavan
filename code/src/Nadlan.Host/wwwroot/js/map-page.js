// Map page composition: wires components together and owns the query state. No component talks to another directly.
(function (window, document, $) {
  "use strict";

  var Nadlan = window.Nadlan;
  var $status = $("#map-status");

  function setStatus(text, isError) {
    $status.text(text || "").toggleClass("error", !!isError);
  }

  function loadGoogleMaps(apiKey) {
    return new Promise(function (resolve, reject) {
      if (!apiKey) {
        reject(new Error("Google Maps API key is not configured: .\\config.ps1 set ms:host Nadlan:Maps:GoogleApiKey <key>"));
        return;
      }
      window.__nadlanMapsReady = resolve;
      // Google calls this when it rejects the key (wrong key, API not enabled, referrer not allowed).
      window.gm_authFailure = function () {
        setStatus("Google Maps rejected the API key - check it is enabled for the Maps JavaScript API and allows " + window.location.origin, true);
      };
      var script = document.createElement("script");
      script.src = "https://maps.googleapis.com/maps/api/js?key=" + encodeURIComponent(apiKey) + "&v=weekly&loading=async&callback=__nadlanMapsReady";
      script.async = true;
      script.onerror = function () { reject(new Error("Google Maps failed to load.")); };
      document.head.appendChild(script);
    });
  }

  /** @param {object|null} extent  from GET /api/parcels/extent: where the user's Parcels lie (Skroponeria first) */
  function start(config, ref, extent) {
    Nadlan.clientConfig = config; // read-only settings for components (storage on/off, max file size)
    var map = new google.maps.Map(document.getElementById("map"), {
      center: config.defaultCenter, zoom: config.defaultZoom, mapTypeId: "hybrid",
      streetViewControl: false, fullscreenControl: false, gestureHandling: "greedy"
    });

    // Open on the Parcels, not on a fixed point: fitted before the first search runs (that waits for "idle").
    if (extent && extent.count) {
      map.fitBounds({ west: extent.west, south: extent.south, east: extent.east, north: extent.north }, 40);
      google.maps.event.addListenerOnce(map, "idle", function () { if (map.getZoom() > 17) { map.setZoom(17); } }); // one Parcel: not max zoom
    }

    var state = { mode: "parcels", scope: "view", items: [], fitAfterLoad: false }; // the rectangle lives in rectangle.getBounds()
    var selection = Nadlan.createAssetSelection();
    var parcelOverlay, assetOverlay;

    var popups = Nadlan.createMapEntityPopupManager({
      container: document.getElementById("popup-layer"),
      selection: selection,
      onClose: function () { parcelOverlay.clearSelection(); assetOverlay.clearFocus(); },
      onCreateAsset: function (parcel) {
        Nadlan.assetEditor.open({ parcel: parcel }).then(function (saved) {
          if (!saved) { return; }
          popups.refreshParcel(parcel.parcelId);
          reload("Asset #" + saved.assetId + " created."); // both views: in Parcels view its outline and the "Has Asset" filter change
        }).catch(function (err) { setStatus("Could not open the asset editor: " + err.message, true); });
      },
      onEditAsset: function (assetId, parcel) {
        Nadlan.assetEditor.open({ parcel: parcel, assetId: assetId }).then(function (saved) {
          if (!saved) { return; }
          popups.refreshParcel(parcel.parcelId);
          reload(); // both views: price/status in Assets view, the "Has Asset" colour in Parcels view
        }).catch(function (err) { setStatus("Could not open the asset editor: " + err.message, true); });
      },
      onEditParcel: function (parcelId) { editParcel(parcelId); },
      onShowParcel: function (parcelId) { showParcelById(parcelId); }, // the Cadastre block's "Other parcels of this owner"
      onOpenFiles: function (type, id, title, parcelId) {
        Nadlan.filesDialog.open({
          attachedToType: type, attachedToId: id, title: title,
          onChanged: function () { popups.refreshParcel(parcelId); }
        }).catch(function (err) { setStatus(err.message, true); });
      }
    });

    parcelOverlay = Nadlan.createParcelMapOverlay(map, {
      onClick: function (p, domEvent) {
        if (mapDrop && mapDrop.isPicking()) { mapDrop.picked(p); return; } // Map drop: this click assigns a file
        if (workPanel && workPanel.isOpen()) { workPanel.clicked(p); return; } // Work open: a click selects / deselects
        if (!quickEntryOn()) { popups.showParcel(p); return; }
        // While a row is open every click adds or removes (no lost row on a plain click, and it works by touch).
        var rowClick = Nadlan.parcelQuickEntry.inRow() || (domEvent && (domEvent.ctrlKey || domEvent.metaKey));
        if (rowClick) { addToRow(p); } else { openQuickEntry(p); }
      },
      // Zoom in where the surface was clicked: to the detail zoom, or further when already there ("too many" view).
      onSurfaceClick: function (latLng) { map.setCenter(latLng); map.setZoom(Math.min(20, Math.max(config.parcelDetailMinZoom || 15, map.getZoom() + 2))); },
      // Legend checkboxes (colour filter): search again with them.
      onFilterChange: function () { if (state.mode === "parcels") { reload(); } }
    });
    assetOverlay = Nadlan.createAssetMapOverlay(map, {
      onClick: function (group, domEvent) {
        if (mapDrop && mapDrop.isPicking()) { mapDrop.picked(group); return; }
        // Ctrl+click (Cmd+click on a Mac) picks the parcel's Asset(s) straight on the map (owner, C2): the same selection
        // as the card's tick and the list. A plain click opens the card as before.
        if (domEvent && (domEvent.ctrlKey || domEvent.metaKey)) { toggleOnMap(group); return; }
        popups.showParcel(group);
      },
      isSelected: function (id) { return selection.has(id); }
    });
    assetOverlay.setVisible(false);
    selection.onChange(function () { assetOverlay.refreshStyles(); });

    // All of the parcel's Assets in or out together (beaches can't be selected: no Portfolio, no presentation).
    function toggleOnMap(group) {
      var ids = (group.assets || []).filter(function (a) { return !a.isBeach; }).map(function (a) { return a.assetId; });
      if (!ids.length) { setStatus("A beach can't be selected."); return; }
      var allIn = ids.every(function (id) { return selection.has(id); });
      if (allIn) { ids.forEach(function (id) { selection.toggle(id, false); }); } else { selection.addMany(ids); }
      setStatus((allIn ? "Removed from" : "Added to") + " the selection: " + ids.length + " Asset" + (ids.length === 1 ? "" : "s") +
        " (" + selection.size() + " selected). Ctrl+click another parcel to add it.");
    }

    // "Where am I": centre on the user; once the Parcels there are loaded, say (and highlight) which one they stand on.
    Nadlan.myLocation.createMyLocationControl(map, {
      onError: function (message) { setStatus(message, true); },
      onLocated: function (p) {
        state.standingAt = p;
        setStatus(p.accuracy > 150 ? "Your location is rough (± " + Math.round(p.accuracy) + " m) - GPS outdoors is more exact." : "");
        // Already centred there (the map didn't move, so no new search): use the Parcels already shown.
        var seqAtFix = requestSeq;
        setTimeout(function () { if (state.standingAt === p && requestSeq === seqAtFix) { showWhereIStand(state.items); } }, 1500);
      }
    });

    // "Paste a Google Maps link": a pin there; once the Parcels around it are loaded, say which one it falls in.
    Nadlan.mapLinkPin.createMapLinkPinControl(map, {
      onError: function (message) { setStatus(message, true); },
      onClear: function () { state.pinAt = null; setStatus(""); },
      onPin: function (p) {
        state.pinAt = p;
        setStatus("Looking for the Parcel at the pin…");
        var seqAtPin = requestSeq; // the map may not move (already there): then use the Parcels shown
        setTimeout(function () { if (state.pinAt === p && requestSeq === seqAtPin) { showPinnedParcel(state.items); } }, 1500);
      }
    });

    // Distance tool (remark 17): while measuring, map clicks add points instead of opening Parcel cards.
    Nadlan.mapMeasure.createMeasureControl(map, {
      setStatus: setStatus,
      onActiveChange: function (active) { setDrawing(active); }
    });

    // Quick OT/plot entry (Parcels view, Parcel editors): a click opens the small OT/plot form instead of the card.
    var $quick = $("[data-role=quick-entry]");
    var $digits = $("[data-role=ot-digits]").val(Nadlan.parcelQuickEntry.getDigits() || "");
    function quickEntryOn() { return $quick.prop("checked") && !$quick.closest("[hidden]").length; }
    $quick.on("change", function () {
      $(".quick-digits").prop("hidden", !this.checked);
      if (!this.checked) { Nadlan.parcelQuickEntry.close(); }
      setStatus(this.checked ? "Quick entry: click a parcel, type OT and plot, Enter saves. Ctrl+click (or Row) for several in a row." : "");
    });
    $digits.on("input", function () {
      var v = String(this.value).replace(/\D/g, "").replace(/^0+/, "");
      this.value = v;
      Nadlan.parcelQuickEntry.setDigits(v ? Number(v) : null);
    });

    function openQuickEntry(p) {
      Nadlan.parcelQuickEntry.open(p, {
        onSaved: function (parcelId, message, saved) { afterQuickSave([parcelId], message, saved); },
        onOpenCard: function (summary) { popups.showParcel(summary); },
        onStartRow: function (summary) { addToRow(summary); }, // the Row button: a row starting with this parcel
        onError: function (message) { setStatus(message, true); },
        onClose: function () { parcelOverlay.clearSelection(); }
      });
    }

    // Ctrl/⌘+click (or the Row button) in quick entry: several Parcels, numbered in click order, saved together.
    function addToRow(p) {
      Nadlan.parcelQuickEntry.toggleInRow(p, {
        onPreview: function (list) { parcelOverlay.setGroup(list); },
        onError: function (message) { setStatus(message, true); },
        onSaved: afterQuickSave,
        onClose: function () { parcelOverlay.clearSelection(); }
      });
    }

    // After a quick save the saved Parcels are recoloured where they are - no new search, so the next parcel can be
    // clicked at once. The legend counts and the list follow; a Parcel saved into a colour that is unticked leaves the
    // map (working through "to do" only, done ones disappear). The next pan or search reloads as usual.
    // The legend counts of the last search, kept for the in-place update after a save.
    function setCounts(counts) {
      state.kindCounts = counts || null;
      parcelOverlay.setCounts(counts || null);
    }

    function afterQuickSave(parcelIds, message, saved) {
      parcelIds.forEach(function (id) { popups.refreshParcel(id); });
      setStatus(message);
      if (state.mode !== "parcels") { return; }
      var shownKinds = parcelOverlay.getFilter().kinds; // undefined = every colour ticked
      var counts = state.kindCounts ? $.extend({}, state.kindCounts) : null;
      var gone = [], changed = [];
      saved.forEach(function (s) {
        var it = state.items.filter(function (x) { return x.summary.parcelId === s.parcelId; })[0];
        if (!it) { return; }
        var kind = s.ot && s.plot ? "done" : s.ot || s.plot ? "partial" : "todo"; // saved values passed the server's number rule
        if (counts) {
          counts[it.summary.kind] = Math.max(0, (counts[it.summary.kind] || 0) - 1);
          counts[kind] = (counts[kind] || 0) + 1;
        }
        it.summary = $.extend({}, it.summary, { ot: s.ot || null, plot: s.plot || null, kind: kind });
        if (shownKinds && shownKinds.indexOf(kind) < 0) { gone.push(s.parcelId); } else { changed.push(it.summary); }
      });
      if (gone.length) {
        state.items = state.items.filter(function (x) { return gone.indexOf(x.summary.parcelId) < 0; });
        parcelOverlay.removeItems(gone);
      }
      parcelOverlay.updateSummaries(changed);
      if (counts) { setCounts(counts); }
      results.update(state.items, state.truncated);
    }

    // While a drawing tool is active, polygons must not swallow the clicks.
    function setDrawing(active) {
      parcelOverlay.setInteractive(!active);
      assetOverlay.setInteractive(!active);
      $("body").toggleClass("is-drawing", active);
    }

    var rectangle = Nadlan.createMapRectangleSelector(map, {
      onCancel: function () { reload(); }, // Escape: search again with whatever rectangle (if any) is left
      onDrawingChange: setDrawing,
      onChange: function (bounds) {
        filters.setRectangleActive(!!bounds);
        if (bounds) { setScope("rectangle"); } else if (state.scope === "rectangle") { setScope("view"); }
        reload();
      }
    });

    var drawTool = Nadlan.createParcelDrawTool(map, {
      onDrawingChange: setDrawing,
      onShapeChange: function (hasShape) { Nadlan.parcelEditor.notifyShapeChange(hasShape); }
    });

    var filters = Nadlan.initializeMapFilterPanel(document.getElementById("filters"), {
      reference: ref,
      // Apply / Enter (not a pan, not a ticked colour): a search that finds exactly one Parcel / Asset zooms to it and selects it.
      onApply: function (how) { state.focusSingle = !!(how && how.submitted); reload(); },
      onScopeChange: function (scope) {
        state.scope = scope;
        if (scope !== "rectangle") { rectangle.cancel(); } // leaving rectangle mode must give the map its gestures back
        if (scope === "rectangle" && !rectangle.getBounds()) { startRectangle(); return; }
        reload();
      },
      onDrawRectangle: startRectangle,
      onClearRectangle: function () { rectangle.clear(); },
      // 📍 beside an area name: the map flies to that whole area (its Parcels' extent), whatever is being searched.
      onShowArea: function (areaId) {
        Nadlan.api.get("/api/parcels/extent", { areaId: areaId }).then(function (e) {
          if (!e.count) { setStatus("No Parcels you can see in " + (e.area || "that area") + "."); return; }
          announceAfterMove("Showing " + e.area + " (" + e.count.toLocaleString("en-US") + " parcels).");
          map.fitBounds({ west: e.west, south: e.south, east: e.east, north: e.north }, 40);
        }, function (err) { setStatus(err.message, true); });
      }
    });

    var results = Nadlan.initializeResultsPanel(document.getElementById("results"), {
      selection: selection,
      onItemClick: function (it) {
        fitGeometry(it.geometry, 17);
        if (state.mode === "assets") { assetOverlay.focus(it.summary.parcelId); } else { parcelOverlay.select(it.summary.parcelId); }
        popups.showParcel(it.summary);
      },
      onZoomToResults: function () { fitItems(state.items); },
      // The Work window open: a result row goes straight into the work, as a click on its polygon (owner, 2026-11-04).
      canWork: function () { return !!(workPanel && workPanel.isOpen()); },
      onWork: function (it) { if (workPanel && workPanel.isOpen()) { workPanel.clicked(it.summary); } },
      onAddToPortfolio: function () {
        Nadlan.portfolioPicker.open(selection.values()).then(function (r) {
          if (!r) { return; }
          setStatus(r.added + " asset(s) added to \"" + r.name + "\".");
          selection.clear();
        }).catch(function (err) { setStatus(err.message, true); });
      }
    });

    // start() drops the old rectangle silently, so bring the panel and (in rectangle scope) the results in line.
    function startRectangle() {
      rectangle.start();
      filters.setRectangleActive(false);
      if (state.scope === "rectangle") { reload(); }
      setStatus("Drag on the map to draw the search rectangle (Esc cancels).");
    }

    function setScope(scope) {
      state.scope = scope;
      filters.setScope(scope);
    }

    function setMode(mode) {
      state.mode = mode;
      popups.setView(mode);
      $("[data-view]").removeClass("active").filter("[data-view=" + mode + "]").addClass("active");
      $(".quick-entry-setting, [data-tool=work]").toggleClass("off-view", mode !== "parcels"); // Parcels view only
      $("[data-tool=portfolios]").toggleClass("off-view", mode !== "assets"); // Assets view only (owner, 2026-11-11)
      if (mode !== "parcels" && workPanel) { workPanel.close(); }
      if (mode !== "parcels") { Nadlan.parcelQuickEntry.close(); }
      parcelOverlay.setVisible(mode === "parcels");
      assetOverlay.setVisible(mode === "assets");
      filters.setMode(mode);
      results.setMode(mode);
      reload();
    }

    function currentArea() {
      if (state.scope === "rectangle") { return rectangle.getBounds(); }
      if (state.scope === "everywhere") { return null; }
      var b = map.getBounds();
      return b ? { west: b.getSouthWest().lng(), south: b.getSouthWest().lat(), east: b.getNorthEast().lng(), north: b.getNorthEast().lat() } : null;
    }

    var requestSeq = 0;
    // doneMessage: shown once the search finished (e.g. "Asset #12 created."), instead of clearing the status line.
    function reload(doneMessage) {
      state.doneMessage = typeof doneMessage === "string" ? doneMessage : ""; // every way the search can finish shows it
      // Claim a sequence number first: any search still in flight (maybe for the other mode) is now stale,
      // even if this reload can't run a search of its own.
      var seq = ++requestSeq;
      var focusSingle = state.focusSingle; // once, for this search only: the zoom that follows must not repeat it
      state.focusSingle = false;
      var mode = state.mode;
      var filter = filters.getFilter(mode);
      if (!filter) { clearResults("Fix the filter to search."); return; }
      if (mode === "parcels") {
        var colours = parcelOverlay.getFilter(); // the legend's checkboxes
        if (colours.nothing) { showSurface(null); clearResults("Tick at least one colour in the legend (and one of Has Asset / No Asset)."); return; }
        filter = $.extend({}, filter, colours);
      }
      if (state.scope === "rectangle" && !rectangle.getBounds()) { clearResults("Draw a rectangle to search in."); return; }

      var query = $.extend({}, filter, currentArea() || {});
      if (overview(mode, filter)) { loadOverview(seq, query); return; }
      var url = mode === "assets" ? "/api/assets" : "/api/parcels";
      // Parcels are never capped: past Maps:MaxParcelPolygons in view the server answers "too many" and the surface is drawn.
      if (mode === "parcels" && surfaceAllowed(filter)) { query.allowSurface = true; }
      setStatus("Searching…");
      Nadlan.api.get(url, query).then(function (res) {
        if (seq !== requestSeq || mode !== state.mode) { return; } // superseded by a newer search / mode switch
        if (res.tooMany) { showTooMany(seq, res); return; }
        if (mode === "parcels") { showSurface(null); setCounts(res.kindCounts); }
        state.items = res.items;
        state.truncated = res.truncated;
        (mode === "assets" ? assetOverlay : parcelOverlay).setItems(res.items);
        results.setItems(res.items, res.truncated);
        if (state.fitAfterLoad) { state.fitAfterLoad = false; fitItems(res.items); }
        setStatus(state.doneMessage);
        if (focusSingle) { focusOnlyResult(res.items, filter); }
        if (state.standingAt) { showWhereIStand(res.items); }
        if (state.pinAt) { showPinnedParcel(res.items); }
      }, function (err) {
        if (seq === requestSeq) { setStatus("Search failed: " + err.message, true); }
      });
    }

    // ---- Zoomed out: one surface instead of thousands of polygons (drawing them all is what slows the map) --------
    var detailZoom = config.parcelDetailMinZoom || 15;
    var seesAllParcels = Nadlan.session.canAny(["VIEW_ALL_PARCELS", "EDIT_ALL_PARCELS"]);
    var surfaces = {};      // level -> { version, surface } from GET /api/parcels/coverage
    var shownSurface = null; // "level|version" on the map now

    // Not with a KAEK/OT/plot/area/Asset filter (that set is small, and the surface would show every Parcel), and not for users
    // who see only some Parcels: they get their own polygons at any zoom. A colour (kind) filter is fine: the surface
    // has one layer per colour and hides the unticked ones.
    function surfaceAllowed(filter) {
      return seesAllParcels && !filter.registryId && !filter.ot && !filter.plot && filter.provisional === undefined && !filter.areaIds.length && filter.hasAssets === undefined &&
        !(filter.stages && filter.stages.length); // a Cadastre stage filter: the surface would show every Parcel
    }

    function overview(mode, filter) {
      return mode === "parcels" && surfaceAllowed(filter) && map.getZoom() < detailZoom;
    }

    // Detail zoom, but more Parcels in view than are drawn one by one: the fine surface instead of dropping any.
    function showTooMany(seq, res) {
      state.items = [];
      parcelOverlay.setItems([]);
      setCounts(res.kindCounts);
      if (!res.surface) { // a filter or a partial view: no surface stands for this set, so ask to narrow it
        showSurface(null);
        results.setMessage(res.count.toLocaleString("en-US") + " parcels match - too many to draw. " +
          (state.scope === "everywhere" ? "Search the visible map or a drawn rectangle, or narrow the filter." : "Zoom in, or narrow the filter."));
        setStatus(state.doneMessage || "");
        return;
      }
      results.setMessage(res.count.toLocaleString("en-US") + " parcels - too many to draw one by one, so they show as one surface. " +
        (state.scope === "view" ? "Zoom in a little to see them separately." : "Search the visible map, or draw a smaller rectangle, to see them separately."));
      setStatus(state.doneMessage || "");
      var cached = surfaces.fine;
      if (cached && cached.version === res.coverageVersion) { showSurface("fine"); return; }
      loadSurface(seq, "fine");
    }

    function showSurface(level) {
      var key = level ? level + "|" + surfaces[level].version : null;
      if (key === shownSurface) { return; }
      shownSurface = key;
      parcelOverlay.setSurface(level ? surfaces[level].surface : null);
    }

    function loadOverview(seq, query) {
      var level = map.getZoom() < 12 ? "overview" : "mid";
      setStatus("Searching…");
      Nadlan.api.get("/api/parcels/count", query).then(function (res) {
        if (seq !== requestSeq || state.mode !== "parcels") { return; }
        state.items = [];
        parcelOverlay.setItems([]);
        setCounts(res.kindCounts);
        results.setMessage(res.count.toLocaleString("en-US") + " parcel(s). Zoom in to see them one by one and to list them - or click the surface.");
        setStatus(state.doneMessage || "");
        var cached = surfaces[level];
        if (cached && cached.version === res.coverageVersion) { showSurface(level); return; }
        loadSurface(seq, level);
      }, function (err) { if (seq === requestSeq) { setStatus("Search failed: " + err.message, true); } });
    }

    function loadSurface(seq, level) {
      Nadlan.api.get("/api/parcels/coverage", { level: level }).then(function (res) {
        if (seq !== requestSeq || state.mode !== "parcels") { return; }
        if (res.pending) { // the server is computing it (just after a start)
          setStatus("Preparing the overview…");
          setTimeout(function () { if (seq === requestSeq) { loadSurface(seq, level); } }, 2000);
          return;
        }
        surfaces[level] = { version: res.version, surface: res.surface };
        showSurface(level);
        setStatus(state.doneMessage || "");
      }, function (err) { if (seq === requestSeq) { setStatus("Overview failed: " + err.message, true); } });
    }

    // Nothing from another mode or an older filter may stay on screen (e.g. Parcels shown as Assets).
    function clearResults(message) {
      state.items = [];
      setCounts(null);
      (state.mode === "assets" ? assetOverlay : parcelOverlay).setItems([]);
      results.setMessage(message);
      setStatus("");
    }

    function fitGeometry(geometry, maxZoom) {
      var bounds = new google.maps.LatLngBounds();
      geometry.coordinates[0].forEach(function (p) { bounds.extend({ lng: p[0], lat: p[1] }); });
      map.fitBounds(bounds, 120);
      // If the view didn't change, "idle" never fires for this fit - drop the listener so it can't snap
      // the zoom on the user's next pan.
      var once = google.maps.event.addListenerOnce(map, "idle", function () { if (map.getZoom() > maxZoom) { map.setZoom(maxZoom); } });
      setTimeout(function () { google.maps.event.removeListener(once); }, 1500);
    }

    // After centring on the user: the Parcel (or Asset's Parcel) under their feet, if any is in the results.
    function showWhereIStand(items) {
      var p = state.standingAt;
      state.standingAt = null;
      var found = Nadlan.myLocation.standingOn(p, items, function (it) { return [it.geometry]; });
      if (found.rough) {
        setStatus("Your location is ± " + Math.round(p.accuracy) + " m - too rough to tell which Parcel you're on (GPS outdoors is more exact).");
        return;
      }
      // One row per Parcel (in Assets view several Assets can stand on the same one).
      var parcels = [];
      found.hits.forEach(function (it) { if (!parcels.some(function (x) { return x.parcelId === it.summary.parcelId; })) { parcels.push(it.summary); } });
      if (!parcels.length) { setStatus("You're not on a Parcel in the results here."); return; }
      var name = function (s) { return s.registryId || "#" + s.parcelId; };
      if (parcels.length > 1) {
        // Overlapping Parcels (e.g. a provisional one over a real KAEK): say so instead of picking one.
        setStatus("You're where " + parcels.length + " Parcels overlap: " + parcels.map(name).join(", ") + ".");
        return;
      }
      if (state.mode === "assets") { assetOverlay.focus(parcels[0].parcelId); } else { parcelOverlay.select(parcels[0].parcelId); }
      setStatus("You're standing on Parcel " + name(parcels[0]) + (p.accuracy > 10 ? " (± " + Math.round(p.accuracy) + " m)" : "") + ".");
    }

    // After centring on a pasted location: the Parcel (or Asset's Parcel) the pin is in, if any is in the results.
    function showPinnedParcel(items) {
      var p = state.pinAt;
      state.pinAt = null; // once: later pans don't repeat it (the pin itself stays until removed)
      var where = p.exact ? "The pin" : "The pasted map view's centre (the link has no exact pin)";
      if (state.mode === "parcels" && map.getZoom() < detailZoom) { setStatus(where + " is shown - zoom in to see which Parcel it is in."); return; }
      var parcels = [];
      Nadlan.myLocation.standingOn({ lat: p.lat, lng: p.lng, accuracy: 0 }, items, function (it) { return [it.geometry]; }).hits
        .forEach(function (it) { if (!parcels.some(function (x) { return x.parcelId === it.summary.parcelId; })) { parcels.push(it.summary); } });
      var name = function (s) { return s.registryId || "#" + s.parcelId; };
      if (!parcels.length) {
        setStatus(where + " is not in " + (state.mode === "assets" ? "an Asset's Parcel" : "a Parcel") + " in the results here.");
        return;
      }
      if (parcels.length > 1) { setStatus(where + " is where " + parcels.length + " Parcels overlap: " + parcels.map(name).join(", ") + "."); return; }
      if (state.mode === "assets") { assetOverlay.focus(parcels[0].parcelId); } else { parcelOverlay.select(parcels[0].parcelId); }
      popups.showParcel(parcels[0]);
      setStatus(where + " is in Parcel " + name(parcels[0]) + ".");
    }

    // After Apply: exactly one Parcel (or one Asset's Parcel) found - zoom to it and select it. None found in the visible map
    // with a KAEK / OT / plot typed: it may simply be just outside the view (2026-11-16: a Parcel under the right panel).
    function focusOnlyResult(items, filter) {
      var parcels = [];
      items.forEach(function (it) { if (parcels.indexOf(it.summary.parcelId) < 0) { parcels.push(it.summary.parcelId); } });
      if (parcels.length === 1) {
        fitGeometry(items[0].geometry, 18);
        if (state.mode === "assets") { assetOverlay.focus(parcels[0]); } else { parcelOverlay.select(parcels[0]); }
        return;
      }
      if (!items.length && state.scope === "view" && (filter.registryId || filter.ot || filter.plot)) {
        setStatus("Not in the visible map. Set \"Search in\" to Everywhere, or move the map, to find it.");
      }
    }

    function fitItems(items) {
      if (!items.length) { return; }
      var bounds = new google.maps.LatLngBounds();
      items.forEach(function (it) { it.geometry.coordinates[0].forEach(function (p) { bounds.extend({ lng: p[0], lat: p[1] }); }); });
      map.fitBounds(bounds, 60);
    }

    function showParcelById(parcelId) {
      Nadlan.api.get("/api/parcels/" + parcelId).then(function (d) {
        fitGeometry(d.geometry, 18);
        popups.showParcel(d.summary);
      }, function (err) { setStatus(err.message, true); });
    }

    // The "visible map" scope follows panning/zooming. The others are fixed searches, but what is drawn still depends on
    // the zoom (a surface below the detail zoom, polygons above it): reload those when that changes.
    function drawKind() {
      if (state.mode !== "parcels" || map.getZoom() >= detailZoom) { return "detail"; }
      return map.getZoom() < 12 ? "overview" : "mid";
    }
    var lastDrawKind = null;
    // A message for a move about to happen (fly to an area, a marker): shown now and again when the search the move starts
    // finishes. Unused after 3 s (the map didn't move, so no search came), it expires - a later pan doesn't bring it back.
    function announceAfterMove(message) {
      state.afterMoveMessage = message;
      setStatus(message);
      setTimeout(function () { if (state.afterMoveMessage === message) { state.afterMoveMessage = null; } }, 3000);
    }

    map.addListener("idle", function () {
      var kind = drawKind();
      var changed = kind !== lastDrawKind;
      lastDrawKind = kind;
      // A message that belongs to this move (e.g. "Showing Paros") stays: the search it starts shows it when done.
      var message = state.afterMoveMessage;
      state.afterMoveMessage = null;
      if (state.scope === "view" || changed) { reload(message); }
    });

    $("[data-view]").on("click", function () { setMode($(this).data("view")); });
    // "Show on map" from a Portfolio: Assets view, only that Portfolio, searched everywhere, then zoom to it.
    function showPortfolio(portfolio) {
      filters.showOnlyPortfolio(portfolio);
      setScope("everywhere");
      state.fitAfterLoad = true;
      if (state.mode === "assets") { reload(); } else { setMode("assets"); }
      setStatus("Showing portfolio \"" + portfolio.name + "\".");
    }

    $("[data-tool=portfolios]").on("click", function () {
      Nadlan.portfolioPanel.openList({ onShowOnMap: showPortfolio });
    });

    $("[data-tool=new-parcel]").on("click", function () {
      if (state.mode !== "parcels") { setMode("parcels"); }
      Nadlan.parcelEditor.open({
        drawTool: drawTool,
        onSaved: function (parcelId) {
          reload("Parcel created."); // shown once the map has refreshed (a reload clears the status line)
          showParcelById(parcelId);
        },
        onShowParcel: showParcelById
      }).catch(function (err) { setStatus(err.message, true); });
    });

    function editParcel(parcelId) {
      Nadlan.parcelEditor.open({
        drawTool: drawTool,
        parcelId: parcelId,
        onDeleted: function (id, name) {
          popups.closeParcel(id);
          parcelOverlay.clearSelection();
          reload("Parcel " + name + " deleted.");
        },
        onSaved: function () {
          popups.refreshParcel(parcelId);
          reload("Parcel saved.");
        },
        onShowParcel: showParcelById
      }).catch(function (err) { setStatus(err.message, true); });
    }

    // Map drop (Admin, Data person): media dropped on the page; hovering a found KAEK shows that Parcel, a click on the
    // map assigns a file that wasn't found.
    var mapDrop = null;
    if (Nadlan.session.can("MAP_DROP") && Nadlan.mapDrop) {
      var dropHighlight = Nadlan.createMapHighlight(map);
      var geometryCache = {};
      var shownDropParcel = null;
      var dropMarker = null;
      // A file's coordinate where no Parcel was found: a marker there and the map on it - anywhere, also far from the areas.
      var showDropPoint = function (lat, lng, name) {
        var here = { lat: lat, lng: lng };
        if (!dropMarker) {
          dropMarker = new google.maps.Marker({ map: map, position: here, zIndex: 9997 });
        } else {
          dropMarker.setPosition(here);
          dropMarker.setMap(map);
        }
        dropMarker.setTitle((name ? name + ": " : "") + lat.toFixed(6) + ", " + lng.toFixed(6));
        dropHighlight.set([]);
        shownDropParcel = null;
        announceAfterMove("Marked " + (name ? name + " at " : "") + lat.toFixed(6) + ", " + lng.toFixed(6) + ".");
        map.panTo(here);
        if (map.getZoom() < 17) { map.setZoom(17); }
      };
      mapDrop = Nadlan.mapDrop.init({
        setStatus: setStatus,
        showParcel: function (parcelId) {
          if (shownDropParcel === parcelId) { return; }
          shownDropParcel = parcelId;
          var got = geometryCache[parcelId] || (geometryCache[parcelId] = Nadlan.api.get("/api/parcels/" + parcelId).then(function (d) { return d.geometry; }));
          got.then(function (geometry) {
            if (shownDropParcel !== parcelId) { return; }
            dropHighlight.set([{ id: parcelId, geometry: geometry, color: Nadlan.mapHighlightColors.selected }]);
            fitGeometry(geometry, 18);
          }, function (err) { delete geometryCache[parcelId]; setStatus(err.message, true); });
        },
        onAssigned: function (parcelId) {
          popups.refreshParcel(parcelId);
          reloadSoon();
        },
        showPoint: showDropPoint,
        clearPoint: function () { if (dropMarker) { dropMarker.setMap(null); } },
        // "+ Parcel here": the map on that spot, then the New parcel tool (the marker shows where to draw around).
        newParcelAt: function (lat, lng) {
          showDropPoint(lat, lng);
          $("[data-tool=new-parcel]").trigger("click");
        }
      });
      var reloadTimer = null;
      var reloadSoon = function () { clearTimeout(reloadTimer); reloadTimer = setTimeout(function () { reload(); }, 800); };
    }

    // Work (MANAGE_WORK, Parcels view): a request's parcels collected on the map, their works chosen in a small window.
    var workPanel = null;
    if (Nadlan.session.can("MANAGE_WORK") && Nadlan.workMapPanel) {
      workPanel = Nadlan.workMapPanel.init({ map: map, setStatus: setStatus });
      $("[data-tool=work]").on("click", function () { workPanel.open(); });
    }

    // "Cadastre changes" (Admin only, migration 034): polygons the importer's update mode found changed, for an Admin to decide.
    var me = Nadlan.session.user();
    if (me && me.isAdmin && Nadlan.cadastreChanges) {
      var cadastreChanges = Nadlan.cadastreChanges.init({
        map: map,
        areas: Nadlan.reference.active(ref.geographicAreas),
        setStatus: setStatus,
        showParcel: showParcelById,
        onChanged: function (parcelId) { if (parcelId) { popups.refreshParcel(parcelId); } reload(); }
      });
      $("[data-tool=cadastre-changes]").prop("hidden", false).on("click", function () { cadastreChanges.open(); });
    }

    filters.setMode("parcels");
    results.setMode("parcels");
    // Without all Parcels (Attorney, Buyer, ...) the Parcels view shows little: start where their Assets are.
    if (!Nadlan.session.canAny(["VIEW_ALL_PARCELS", "EDIT_ALL_PARCELS"])) { setMode("assets"); }
    // A deep link (the analytics page's "on the map"): /?parcel=12 opens that Parcel's card.
    var deepParcel = Number(new URLSearchParams(window.location.search).get("parcel"));
    if (deepParcel > 0) { showParcelById(deepParcel); }
  }

  // Phones and tablets (N7, owner 2026-10-31): "Hide search" folds the panel away so the map gets the screen; it always
  // starts open (not remembered), and stays open after a search.
  $(document).on("click", ".search-toggle", function () {
    var hidden = !document.body.classList.contains("search-hidden");
    document.body.classList.toggle("search-hidden", hidden);
    $(this).attr("aria-expanded", String(!hidden)).text(hidden ? "Search" : "Hide search");
    window.dispatchEvent(new Event("resize")); // the map takes the freed space
  });

  // Without USE_MAP the map is not for this user (an Agent works in the Asset table): nothing of the map loads. The
  // server already sends them to their landing page; this covers a page served before the role changed.
  Nadlan.session.ready.then(function (me) {
    if (!Nadlan.session.can("USE_MAP")) {
      if (me.homeUrl && me.homeUrl !== "/") {
        window.location.replace(me.homeUrl);
      } else {
        setStatus("Your role doesn't include the map. Ask an admin.", true);
      }

      return new Promise(function () { /* stays here */ });
    }

    return Promise.all([Nadlan.api.get("/api/config/client"), Nadlan.reference.load(), Nadlan.session.ready,
      Nadlan.api.get("/api/parcels/extent").catch(function () { return null; })]); // no extent: the default view
  })
    .then(function (loaded) {
      return loadGoogleMaps(loaded[0].googleMapsApiKey).then(function () { start(loaded[0], loaded[1], loaded[3]); });
    })
    .catch(function (err) { setStatus(err.message, true); });
})(window, document, jQuery);
