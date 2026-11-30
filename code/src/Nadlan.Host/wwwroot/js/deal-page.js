// One deal for the office (deal.html?id=12; ?newFromAsset=5 starts one): the header (title, status, price and internal
// notes - office only), its Assets, the parties (Buyers, Sellers, others) with their portal links, the tasks (from templates
// or free; roles in play with upload spots) and the documents (stage, next handler, which task, new versions).
// Who sees what in the portal: a party sees a task when one of their roles on this deal is in play there - unless the
// office hid the task or the document from them, or keeps the property from them (V2, migration 034).
(function (window, document, $) {
  "use strict";

  var Nadlan = window.Nadlan;
  var esc = Nadlan.format.escapeHtml;
  var $main = $("#deal");
  var params = new URLSearchParams(window.location.search);
  var dealId = Number(params.get("id")) || null;
  var lists = null, view = null;

  function api(promise, onDone) {
    return promise.then(onDone || load, function (err) { Nadlan.dialog.showError("Deal", err); });
  }
  function day(utc) { return utc ? new Date(utc).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" }) : ""; }
  function when(utc) { return utc ? new Date(utc).toLocaleString("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" }) : ""; }
  function latest(list) { return list.filter(Boolean).reduce(function (a, b) { return a === null || Date.parse(b) > Date.parse(a) ? b : a; }, null); }
  function plural(n, word) { return n + " " + word + (n === 1 ? "" : "s"); }
  function money(v, currency) {
    if (v === null || v === undefined || v === "") { return ""; }
    var n = Number(v).toLocaleString("en-US", { maximumFractionDigits: 2 });
    return !currency || currency === "EUR" ? "€" + n : n + " " + currency;
  }
  function colorOf(c) { return /^#[0-9a-fA-F]{6}$/.test(c || "") ? c : "#64748b"; }
  function statusChip(name, color) { return "<span class=\"deal-status\"><i style=\"background:" + colorOf(color) + "\"></i>" + esc(name) + "</span>"; }

  // ---- folding (owner, 2026-11-30): every section and every task folds to one summary line ---------------------------
  // Nothing is saved on the server or in the browser. Folding never re-renders, so a half-typed field elsewhere stays.
  // How the page opens (owner, 2026-11-30): everything folded. A new deal (no tasks yet) opens its first section, the
  // Deal; a deal with tasks opens the Tasks section with each task folded. What is folded / unfolded by hand holds while
  // the page is open (saves re-render it), not across visits.
  var folded = {};
  function isFolded(k) {
    if (Object.prototype.hasOwnProperty.call(folded, k)) { return folded[k]; }
    var hasTasks = view.tasks.length > 0;
    if (k === "sec:deal") { return hasTasks; }
    if (k === "sec:tasks") { return !hasTasks; }
    return true;
  }
  function foldButton(isFolded) {
    return "<button type=\"button\" class=\"deal-toggle\" data-toggle aria-expanded=\"" + !isFolded + "\" title=\"Fold / unfold\">▾</button>";
  }
  function section(key, title, summary, tools, body) {
    var k = "sec:" + key, f = isFolded(k);
    return "<section class=\"deal-section" + (f ? " folded" : "") + "\" data-fold=\"" + k + "\"><h2>" + foldButton(f) +
      "<span class=\"deal-sec-title\" data-toggle>" + title + "</span><span class=\"deal-summary\">" + summary + "</span>" +
      (tools ? "<span class=\"deal-tools\">" + tools + "</span>" : "") + "</h2><div class=\"deal-body\">" + body + "</div></section>";
  }

  // The tasks in the order the page shows them: by group (first seen), then as listed.
  function orderedTasks() {
    var groups = [], byGroup = {};
    view.tasks.forEach(function (e) {
      var g = e.task.groupName || "Tasks";
      if (!byGroup[g]) { byGroup[g] = []; groups.push(g); }
      byGroup[g].push(e);
    });
    return { groups: groups, byGroup: byGroup, list: [].concat.apply([], groups.map(function (g) { return byGroup[g]; })) };
  }
  function taskDocs(t) { return view.documents.filter(function (d) { return d.dealTaskId === t.dealTaskId; }); }
  // A task's last change: the task itself or its newest document.
  function taskTouched(e) { return latest([e.task.updatedUtc].concat(taskDocs(e.task).map(function (d) { return d.uploadedUtc; }))); }
  function opt(value, text, selected) { return "<option value=\"" + esc(String(value)) + "\"" + (selected ? " selected" : "") + ">" + esc(text) + "</option>"; }
  function role(code) { return lists.roles.filter(function (r) { return r.code === code; })[0]; }
  function size(bytes) { return Nadlan.formatFileSize ? Nadlan.formatFileSize(bytes) : bytes + " B"; }

  // The deal's parties once per Contact (one Contact may hold several roles).
  function contacts() {
    var seen = {}, list = [];
    view.parties.forEach(function (p) {
      if (!seen[p.contactId]) { seen[p.contactId] = { contactId: p.contactId, name: p.contactName, roles: [] }; list.push(seen[p.contactId]); }
      seen[p.contactId].roles.push(p.roleName);
    });
    return list;
  }
  function names(contactIds) {
    return contacts().filter(function (c) { return contactIds.indexOf(c.contactId) >= 0; }).map(function (c) { return c.name; }).join(", ");
  }
  function hiddenHtml(hiddenFrom, what) {
    var list = contacts();
    return "<h4>Hidden from <span class=\"muted\">- these parties don't see " + what + ", even with their role in play</span></h4>" +
      (list.length ? "<div class=\"deal-chips\">" + list.map(function (c) {
        return "<label class=\"nowrap\"><input type=\"checkbox\" data-hide=\"" + c.contactId + "\"" + (hiddenFrom.indexOf(c.contactId) >= 0 ? " checked" : "") + "> " +
          esc(c.name) + " <span class=\"muted\">(" + esc(c.roles.join(", ")) + ")</span></label>";
      }).join("") + "</div>" : "<p class=\"muted\">No parties yet.</p>");
  }
  function hiddenValue($form) { return $form.find("[data-hide]:checked").map(function () { return Number($(this).data("hide")); }).get(); }

  // ---- a new deal from an Asset ---------------------------------------------------------------------------------

  function startFromAsset(assetId) {
    $main.html("<div class=\"deal-section\"><h2>New deal</h2><p>Start a deal for Asset " + assetId + "? You run it: you add the parties, " +
      "tasks and documents, and you see it in Deals.</p><p><button type=\"button\" class=\"btn btn-primary\" data-act=\"start\">Start the deal</button> " +
      "<a class=\"btn\" href=\"/deals.html\">Cancel</a></p><div data-role=\"open-deals\"></div></div>");
    // Or add it to a deal that is already open (several Assets in one deal, V2).
    Nadlan.api.get("/api/deals", { closed: false }).then(function (rows) {
      if (!rows.length) { return; }
      $main.find("[data-role=open-deals]").html("<h3 class=\"deal-group\">Or add it to an open deal</h3><ul class=\"deal-rows\">" + rows.map(function (d) {
        return "<li><span class=\"grow\">" + esc(d.title) + " <span class=\"muted\">" + d.assetCount + " asset" + (d.assetCount === 1 ? "" : "s") + "</span></span>" +
          "<button type=\"button\" class=\"btn btn-small\" data-add-to=\"" + d.dealId + "\">Add to this deal</button></li>";
      }).join("") + "</ul>");
    });
    $main.on("click", "[data-add-to]", function () {
      var id = Number($(this).data("add-to"));
      $(this).prop("disabled", true);
      Nadlan.api.get("/api/deals/" + id).then(function (v) {
        var ids = v.assets.map(function (a) { return a.assetId; });
        if (ids.indexOf(assetId) < 0) { ids.push(assetId); }
        return Nadlan.api.put("/api/deals/" + id + "/assets", { assetIds: ids });
      }).then(function () { window.location.replace("/deal.html?id=" + id); }, function (err) { Nadlan.dialog.showError("Add to deal", err); });
    });
    $main.on("click", "[data-act=start]", function () {
      var $btn = $(this).prop("disabled", true);
      Nadlan.api.post("/api/deals", { assetId: assetId }).then(function (r) {
        window.location.replace("/deal.html?id=" + r.dealId);
      }, function (err) { Nadlan.dialog.showError("New deal", err); $btn.prop("disabled", false); });
    });
  }

  // ---- render -----------------------------------------------------------------------------------------------------

  function headerHtml(d) {
    var tasksTouched = latest(view.tasks.map(taskTouched));
    var lastTask = view.tasks.filter(function (e) { return taskTouched(e) === tasksTouched; })[0];
    var lastUpdate = latest([d.updatedUtc, tasksTouched].concat(view.documents.map(function (x) { return x.uploadedUtc; })));
    var notes = (d.internalNotes || "").trim();
    var summary = "<b>" + esc(d.title) + "</b> · " + statusChip(d.statusName, d.statusColor) +
      (money(d.price, d.currencyCode) ? " · " + esc(money(d.price, d.currencyCode)) : "") +
      (notes ? " <span class=\"deal-notes-mark\" title=\"" + esc(notes) + "\">💬</span>" : "") +
      " <span class=\"muted\">· updated " + esc(day(lastUpdate)) + "</span>";
    var dates = "Opened " + esc(when(d.createdUtc)) + (d.createdByName ? " by " + esc(d.createdByName) : "") +
      " · last update " + esc(when(lastUpdate)) +
      (lastTask ? " · last task update " + esc(when(tasksTouched)) + " (" + esc(lastTask.task.name) + ")" : "") +
      (d.closedUtc ? " · closed " + esc(day(d.closedUtc)) : "");
    return section("deal", "Deal", summary,
      Nadlan.session.user().isAdmin ? "<button type=\"button\" class=\"btn btn-small\" data-act=\"history\">History</button>" : "",
      "<form class=\"deal-head\" data-role=\"head\">" +
      "<label>Title<input class=\"input\" name=\"title\" maxlength=\"200\" required value=\"" + esc(d.title) + "\"></label>" +
      "<label>Status<select class=\"input\" name=\"dealStatusId\">" + lists.statuses.filter(function (s) { return s.isActive || s.id === d.dealStatusId; })
        .map(function (s) { return opt(s.id, s.name, s.id === d.dealStatusId); }).join("") + "</select></label>" +
      "<label>Price <span class=\"deal-office\">office only</span><input class=\"input\" name=\"price\" inputmode=\"decimal\" value=\"" + (d.price === null || d.price === undefined ? "" : esc(String(d.price))) + "\"></label>" +
      "<label>Currency<input class=\"input\" name=\"currencyCode\" maxlength=\"3\" value=\"" + esc(d.currencyCode || "EUR") + "\"></label>" +
      "<label class=\"wide\">Internal notes <span class=\"deal-office\">office only</span><textarea class=\"input\" name=\"internalNotes\">" + esc(d.internalNotes || "") + "</textarea></label>" +
      "<div class=\"wide\"><button type=\"submit\" class=\"btn btn-primary\">Save</button> <span class=\"muted\">" + dates + "</span></div>" +
      "</form>");
  }

  function assetLabel(a) { return [a.propertyType || "Asset", a.area, a.otPlot || (a.kaek ? "KAEK " + a.kaek : null)].filter(Boolean).join(" · "); }

  function assetsHtml(assets) {
    var summary = assets.length ? plural(assets.length, "asset") + ": " + assets.map(function (a) { return esc(assetLabel(a)); }).join(", ") : "no assets yet";
    return section("assets", "Assets", summary, assets.length
      ? "<a class=\"btn btn-small\" href=\"/present.html?assets=" + assets.map(function (a) { return a.assetId; }).join(",") + "\" target=\"_blank\" rel=\"noopener\">View in 2D / 3D</a>"
      : "", "<ul class=\"deal-rows\">" +
      assets.map(function (a, i) {
        return "<li><span class=\"grow\"><strong>" + esc(a.propertyType || "Asset") + (a.area ? " · " + esc(a.area) : "") + "</strong> " +
          "<span class=\"muted\">" + [a.otPlot, a.kaek ? "KAEK " + a.kaek : null, a.plotSqm ? Nadlan.format.sqm(a.plotSqm) : null].filter(Boolean).map(esc).join(" · ") + "</span></span>" +
          "<span class=\"muted\">#" + a.assetId + "</span>" +
          (assets.length > 1
            ? "<button type=\"button\" class=\"btn btn-small\" data-asset-move=\"" + i + ",-1\"" + (i === 0 ? " disabled" : "") + " title=\"Up\">↑</button>" +
              "<button type=\"button\" class=\"btn btn-small\" data-asset-move=\"" + i + ",1\"" + (i === assets.length - 1 ? " disabled" : "") + " title=\"Down\">↓</button>" +
              "<button type=\"button\" class=\"btn btn-small\" data-asset-remove=\"" + a.assetId + "\" title=\"Take this Asset off the deal\">Remove</button>"
            : "") + "</li>";
      }).join("") + "</ul>" +
      "<div class=\"deal-add\"><input class=\"input deal-contact\" data-role=\"asset-search\" type=\"text\" aria-label=\"Add an Asset\"> " +
      "<span class=\"muted\">KAEK, or OT / plot (e.g. 9/83)</span></div>");
  }

  function partyRow(p) {
    var login = p.userId
      ? (p.lastLoginUtc ? "signed in " + day(p.lastLoginUtc) : "login made, not signed in yet") + (p.userRoleName ? " · " + esc(p.userRoleName) : "")
      : "no login";
    return "<li><span class=\"grow\"><strong>" + esc(p.contactName) + "</strong> <span class=\"chip\">" + esc(p.roleName) + "</span>" +
      (p.ownershipPercent ? " " + esc(String(Number(p.ownershipPercent))) + "%" : "") +
      "<div class=\"muted\">" + [p.email, p.phone].filter(Boolean).map(esc).join(" · ") + (p.email || p.phone ? " · " : "") + login + "</div></span>" +
      "<label class=\"nowrap\" title=\"The deal's Assets and the 2D / 3D view in the portal. Off: no Asset, no map, and the deal shows as 'Deal " + dealId + "' to them (the title names the plot)\"><input type=\"checkbox\" data-sees-assets=\"" + p.dealPartyId + "\"" + (p.canSeeAssets ? " checked" : "") + "> sees the property</label>" +
      (canEditContacts() ? "<button type=\"button\" class=\"btn btn-small\" data-edit-contact=\"" + p.contactId + "\" title=\"Edit " + esc(p.contactName) + "'s details: email, phone, ...\">Contact</button>" : "") +
      "<button type=\"button\" class=\"btn btn-small\" data-portal=\"" + p.dealPartyId + "\">Portal link</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-remove-party=\"" + p.dealPartyId + "\">Remove</button></li>";
  }

  function partyBlock(title, rows, kind) {
    return "<h3 class=\"deal-group\">" + title + "</h3><ul class=\"deal-rows\">" + (rows.length ? rows.map(partyRow).join("") : "<li class=\"muted\">None yet.</li>") + "</ul>" +
      "<div class=\"deal-add\" data-add=\"" + kind + "\">" +
      (kind === "other"
        // Not Customer: on a deal the customers are its Buyers and Sellers (review 2026-11-25: three look-alike roles).
        ? "<select class=\"input\" name=\"role\" aria-label=\"Role\">" + lists.roles.filter(function (r) { return r.isActive && !r.isSystem && r.code !== "CUSTOMER"; })
            .map(function (r) { return opt(r.id, r.name); }).join("") + "</select>"
        : "") +
      "<input class=\"input deal-contact\" type=\"text\" aria-label=\"Contact\">" +
      (kind === "SELLER" ? "<input class=\"input\" name=\"percent\" inputmode=\"decimal\" placeholder=\"% share\" size=\"7\" aria-label=\"Ownership %\">" : "") +
      (Nadlan.session.can("MANAGE_CONTACTS") ? "<button type=\"button\" class=\"btn btn-small\" data-new-contact>+ New contact</button>" : "") +
      "</div>";
  }

  function partiesHtml(parties) {
    var buyers = parties.filter(function (p) { return p.roleCode === "BUYER"; });
    var sellers = parties.filter(function (p) { return p.roleCode === "SELLER"; });
    var others = parties.filter(function (p) { return p.roleCode !== "BUYER" && p.roleCode !== "SELLER"; });
    var who = function (list) { return list.map(function (p) { return esc(p.contactName); }).filter(function (n, i, all) { return all.indexOf(n) === i; }).join(", "); };
    var summary = parties.length
      ? contacts().length + (contacts().length === 1 ? " party" : " parties") +
        " · " + (buyers.length ? "Buyer: " + who(buyers) : "no buyer yet") + (sellers.length ? " · Seller: " + who(sellers) : "")
      : "no parties yet";
    return section("parties", "Parties", summary, "",
      "<p class=\"muted\">Each party sees, in the portal, the tasks where one of their roles is in play - nothing else of this deal.</p>" +
      partyBlock("Buyers", buyers, "BUYER") +
      "<div data-role=\"suggest\"></div>" +
      partyBlock("Sellers", sellers, "SELLER") +
      partyBlock("Other parties", others, "other"));
  }

  function docRow(d, docs) {
    var assigned = view.parties.filter(function (p) { return p.dealPartyId === d.assignedToDealPartyId; })[0];
    var newer = docs.some(function (x) { return x.replacesFileAttachmentId === d.fileAttachmentId; });
    return "<li class=\"" + (newer ? "older" : "") + "\"><a class=\"grow\" href=\"/api/files/" + d.fileAttachmentId + "/content\" target=\"_blank\" rel=\"noopener\">" + esc(d.originalFileName) + "</a>" +
      "<span class=\"chip\">" + esc(d.stage) + "</span>" +
      (assigned ? "<span class=\"chip\">→ " + esc(assigned.contactName) + "</span>" : "") +
      (newer ? "<span class=\"muted\">older version</span>" : "") +
      (d.hiddenFrom.length ? "<span class=\"muted\">hidden from " + esc(names(d.hiddenFrom)) + "</span>" : "") +
      "<span class=\"muted\">" + size(d.fileSize) + " · " + day(d.uploadedUtc) + (d.uploadedByName ? " · " + esc(d.uploadedByName) + (d.byParty ? " (party)" : "") : "") + "</span>" +
      "<button type=\"button\" class=\"btn btn-small\" data-doc=\"" + d.fileAttachmentId + "\">Edit</button></li>";
  }

  function taskHtml(entry, docs) {
    var t = entry.task;
    var mine = docs.filter(function (d) { return d.dealTaskId === t.dealTaskId; });
    var lastDoc = latest(mine.map(function (d) { return d.uploadedUtc; }));
    var k = "task:" + t.dealTaskId, f = isFolded(k);
    var roleNames = entry.roles.map(function (r) { return esc(r.roleName) + (r.canUpload ? " ↑" : ""); }).join(", ");
    // Folded: status (and since when) · documents (and the newest one's day) · the roles in play.
    var summary = statusChip(t.statusName, t.statusColor) + " <span class=\"muted\">since " + esc(day(t.statusUtc)) + "</span> · " +
      plural(mine.length, "doc") + (lastDoc ? " <span class=\"muted\">(last " + esc(day(lastDoc)) + ")</span>" : "") +
      (roleNames ? " · " + roleNames : "");
    return "<div class=\"deal-task" + (f ? " folded" : "") + "\" data-fold=\"" + k + "\" style=\"--c:" + colorOf(t.statusColor) + "\">" +
      "<div class=\"deal-task-head\">" + foldButton(f) + "<strong data-toggle>" + esc(t.name) + "</strong>" +
      "<span class=\"deal-summary\">" + summary + "</span>" +
      "<span class=\"deal-task-tools\"><select class=\"input\" data-task-status=\"" + t.dealTaskId + "\" aria-label=\"Status\">" + lists.taskStatuses.filter(function (s) { return s.isActive || s.id === t.dealTaskStatusId; })
        .map(function (s) { return opt(s.id, s.name, s.id === t.dealTaskStatusId); }).join("") + "</select>" +
      "<button type=\"button\" class=\"btn btn-small\" data-files=\"" + t.dealTaskId + "\">Documents (" + mine.length + ")</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-edit-task=\"" + t.dealTaskId + "\">Edit</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-delete-task=\"" + t.dealTaskId + "\">Delete</button></span></div>" +
      "<div class=\"deal-task-body\">" +
      "<div class=\"deal-chips\">" + entry.roles.map(function (r) { return "<span class=\"chip" + (r.canUpload ? " up" : "") + "\" title=\"" + (r.canUpload ? "Sees it and may upload" : "Sees it") + "\">" + esc(r.roleName) + (r.canUpload ? " ↑" : "") + "</span>"; }).join("") +
        (t.waitingForRoleName ? "<span class=\"muted\">Waiting for: " + esc(t.waitingForRoleName) + "</span>" : "") +
        (t.referenceText ? "<span class=\"muted\">Ref: " + esc(t.referenceText) + "</span>" : "") +
        (entry.hiddenFrom.length ? "<span class=\"muted\">hidden from " + esc(names(entry.hiddenFrom)) + "</span>" : "") + "</div>" +
      "<div class=\"deal-task-dates muted\">" + esc(t.statusName) + " since " + esc(when(t.statusUtc)) +
        (lastDoc ? " · last document " + esc(when(lastDoc)) : " · no documents yet") + " · task updated " + esc(when(t.updatedUtc)) + "</div>" +
      (t.partyNote ? "<div class=\"deal-note\">For the parties: " + esc(t.partyNote) + "</div>" : "") +
      (t.internalNote ? "<div class=\"deal-note\"><span class=\"deal-office\">office only</span> " + esc(t.internalNote) + "</div>" : "") +
      (mine.length ? "<ul class=\"deal-docs\">" + mine.map(function (d) { return docRow(d, docs); }).join("") + "</ul>" : "") +
      "</div></div>";
  }

  function tasksHtml(tasks, docs) {
    var o = orderedTasks();
    var done = tasks.filter(function (e) { return e.task.statusIsClosed; }).length;
    var next = o.list.filter(function (e) { return !e.task.statusIsClosed; })[0];
    var summary = !tasks.length ? "no tasks yet"
      : done + " of " + plural(tasks.length, "task") + " complete" + (next ? " · next: <b>" + esc(next.task.name) + "</b> (" + esc(next.task.statusName) + ")" : " · all done");
    return section("tasks", "Tasks", summary,
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"fold-tasks\" title=\"Fold every task to its summary line\">Fold tasks</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"unfold-tasks\" title=\"Show every task in full\">Unfold tasks</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"templates\">Add from templates</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"free-task\">+ Free task</button>",
      tasks.length ? o.groups.map(function (g) { return "<h3 class=\"deal-group\">" + esc(g) + "</h3>" + o.byGroup[g].map(function (e) { return taskHtml(e, docs); }).join(""); }).join("")
        : "<p class=\"muted\">No tasks yet.</p>");
  }

  function dealDocsHtml(docs) {
    var own = docs.filter(function (d) { return d.dealTaskId === null; });
    var lastDoc = latest(own.map(function (d) { return d.uploadedUtc; }));
    return section("docs", "Deal documents <span class=\"deal-office\">office only</span>",
      plural(own.length, "doc") + (lastDoc ? " <span class=\"muted\">(last " + esc(day(lastDoc)) + ")</span>" : ""),
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"deal-files\">Documents (" + own.length + ")</button>",
      own.length ? "<ul class=\"deal-docs\">" + own.map(function (d) { return docRow(d, docs); }).join("") + "</ul>"
        : "<p class=\"muted\">Documents on the deal itself are never shown to a party. A deleted task's documents land here.</p>");
  }

  function render() {
    var d = view.deal;
    document.title = "GreekPlot — " + d.title;
    $main.html("<div class=\"deal-fold-all\"><button type=\"button\" class=\"btn btn-small\" data-act=\"fold-all\">Fold all</button>" +
      "<button type=\"button\" class=\"btn btn-small\" data-act=\"unfold-all\">Unfold all</button></div>" +
      headerHtml(d) + assetsHtml(view.assets) + partiesHtml(view.parties) + tasksHtml(view.tasks, view.documents) + dealDocsHtml(view.documents));
    $main.find(".deal-add[data-add]").each(function () { // the party pickers (the asset picker is set up below)
      var $add = $(this);
      Nadlan.initializeEntitySelector($add.find(".deal-contact"), {
        source: Nadlan.entitySources.contact, placeholder: "Find a contact…", clearOnSelect: true,
        onSelect: function (c) { addParty($add, c.contactId); }
      });
    });
    Nadlan.initializeEntitySelector($main.find("[data-role=asset-search]"), {
      source: {
        search: function (term) { return Nadlan.api.get("/api/deals/asset-search", { q: term }); },
        id: function (a) { return a.assetId; },
        label: function (a) { return (a.otPlot || (a.kaek ? "KAEK " + a.kaek : "Asset " + a.assetId)); },
        detail: function (a) { return [a.propertyType, a.area, a.kaek && a.otPlot ? "KAEK " + a.kaek : null, a.statusName].filter(Boolean).join(" · "); }
      },
      placeholder: "Add an Asset…", clearOnSelect: true,
      onSelect: function (a) { setAssets(view.assets.map(function (x) { return x.assetId; }).concat([a.assetId])); }
    });
    suggestSellers();
  }

  function setFold($el, isFolded) {
    $el.toggleClass("folded", isFolded);
    $el.find(".deal-toggle").first().attr("aria-expanded", String(!isFolded));
    folded[$el.data("fold")] = isFolded;
  }
  $main.on("click", "[data-toggle]", function () {
    var $el = $(this).closest("[data-fold]");
    setFold($el, !$el.hasClass("folded"));
  });
  $main.on("click", "[data-act=fold-all], [data-act=unfold-all]", function () {
    var fold = $(this).data("act") === "fold-all";
    $main.find("[data-fold]").each(function () { setFold($(this), fold); });
  });
  $main.on("click", "[data-act=fold-tasks], [data-act=unfold-tasks]", function () {
    var fold = $(this).data("act") === "fold-tasks";
    $main.find(".deal-task[data-fold]").each(function () { setFold($(this), fold); });
  });

  function setAssets(ids) { api(Nadlan.api.put("/api/deals/" + dealId + "/assets", { assetIds: ids })); }

  $main.on("click", "[data-asset-move]", function () {
    var parts = String($(this).data("asset-move")).split(","), i = Number(parts[0]), j = i + Number(parts[1]);
    var ids = view.assets.map(function (x) { return x.assetId; });
    var t = ids[i]; ids[i] = ids[j]; ids[j] = t;
    setAssets(ids);
  });

  $main.on("click", "[data-asset-remove]", function () {
    var id = Number($(this).data("asset-remove"));
    Nadlan.dialog.confirm("Remove Asset", "Take Asset " + id + " off this deal? Its tasks and documents stay.", "Remove").then(function (ok) {
      if (ok) { setAssets(view.assets.map(function (x) { return x.assetId; }).filter(function (x) { return x !== id; })); }
    });
  });

  $main.on("change", "[data-sees-assets]", function () {
    api(Nadlan.api.put("/api/deals/" + dealId + "/parties/" + $(this).data("sees-assets") + "/visibility", { canSeeAssets: $(this).prop("checked") }));
  });

  function load() {
    return Nadlan.api.get("/api/deals/" + dealId).then(function (v) { view = v; render(); }, function (err) {
      $main.html("<p class=\"error\">" + esc(err.status === 404 ? "This deal doesn't exist, or it isn't yours." : err.message) + "</p>");
    });
  }

  // ---- parties ----------------------------------------------------------------------------------------------------

  function addParty($add, contactId) {
    var kind = $add.data("add");
    var roleId = kind === "other" ? Number($add.find("[name=role]").val()) : role(kind).id;
    var percent = $add.find("[name=percent]").val();
    api(Nadlan.api.post("/api/deals/" + dealId + "/parties", {
      contactId: contactId, contactRoleId: roleId, ownershipPercent: percent ? Number(String(percent).replace(",", ".")) : null
    }));
  }

  // Sellers: the legal owners of the deal's Parcels, offered - never added silently.
  function suggestSellers() {
    Nadlan.api.get("/api/deals/" + dealId + "/seller-suggestions").then(function (list) {
      if (!list.length) { return; }
      $main.find("[data-role=suggest]").html("<div class=\"deal-suggest\">Legal owners of these Parcels: " + list.map(function (o) {
        return "<label><input type=\"checkbox\" data-owner=\"" + o.contactId + "\" data-percent=\"" + (o.ownershipPercent || "") + "\" checked> " + esc(o.displayName) +
          (o.ownershipPercent ? " (" + Number(o.ownershipPercent) + "%)" : "") + "</label>";
      }).join(" · ") + " <button type=\"button\" class=\"btn btn-small\" data-act=\"add-sellers\">Add as sellers</button></div>");
    });
  }

  $main.on("click", "[data-act=add-sellers]", function () {
    var seller = role("SELLER").id;
    var calls = $main.find("[data-owner]:checked").map(function () {
      return Nadlan.api.post("/api/deals/" + dealId + "/parties", { contactId: Number($(this).data("owner")), contactRoleId: seller,
        ownershipPercent: $(this).data("percent") ? Number($(this).data("percent")) : null });
    }).get();
    api(Promise.all(calls));
  });

  $main.on("click", "[data-new-contact]", function () {
    var $add = $(this).closest(".deal-add");
    Nadlan.contactEditor.open(null, {}).then(function (c) { if (c) { addParty($add, c.contactId); } }, function (err) { Nadlan.dialog.showError("New contact", err); });
  });

  $main.on("click", "[data-remove-party]", function () {
    var p = view.parties.filter(function (x) { return x.dealPartyId === Number($(this).data("remove-party")); }, this)[0];
    Nadlan.dialog.confirm("Remove party", "Remove <b>" + esc(p.contactName) + "</b> (" + esc(p.roleName) + ") from this deal? They lose access at once; files they uploaded stay.", "Remove")
      .then(function (ok) { if (ok) { api(Nadlan.api.del("/api/deals/" + dealId + "/parties/" + p.dealPartyId)); } });
  });

  // A party's contact details, from the deal (owner, 2026-11-30: Admins only for now).
  // TODO(owner, 2026-11-30): before deals go to outside users (lawyers, agencies), limit which Contacts each user may see
  // and edit - by deal, by owner of the Contact or by grant - instead of Admin-or-nothing. Noted in
  // AI/Remarks/Request-DealContactAccess-2026-11-30.md.
  function canEditContacts() { return Nadlan.session.user().isAdmin; }
  function editContact(contactId) {
    return Nadlan.contactEditor.open(contactId, {}).then(function (c) { return c ? load().then(function () { return c; }) : null; },
      function (err) { Nadlan.dialog.showError("Contact", err); return null; });
  }
  $main.on("click", "[data-edit-contact]", function () { editContact(Number($(this).data("edit-contact"))); });

  // Puts an email on the contact as the contact editor would save it: everything else as it is (and its version, so a
  // change made meanwhile by someone else is refused, not overwritten).
  function saveEmail(contactId, email) {
    return Nadlan.api.get("/api/contacts/" + contactId).then(function (c) {
      return Nadlan.api.put("/api/contacts/" + contactId, {
        contactType: c.contactType, displayName: c.displayName, firstName: c.firstName, lastName: c.lastName, companyName: c.companyName,
        email: email, phone: c.phone, cellPhone: c.cellPhone, notes: c.notes, isActive: c.isActive, roleIds: c.roleIds || [], version: c.version
      });
    });
  }

  // The party's "choose your password" link, to send by WhatsApp (no email on the server yet).
  $main.on("click", "[data-portal]", function () { portalLink(Number($(this).data("portal"))); });
  function portalLink(dealPartyId) {
    var p = view.parties.filter(function (x) { return x.dealPartyId === dealPartyId; })[0];
    if (!p) { return; }
    var def = p.roleCode === "BUYER" || p.roleCode === "SELLER" ? "CUSTOMER" : "LAWYER";
    // No email yet (owner, 2026-11-30): an Admin types it here; it is saved on the contact, then the link is made.
    var askEmail = !p.userId && !p.email && canEditContacts();
    var $form = $("<div></div>").html(p.userId
      ? "<p>" + esc(p.contactName) + " has a login (" + esc(p.userRoleName || "") + "). A new link lets them choose a password again.</p>"
      : (p.email ? "<p>A login for <b>" + esc(p.email) + "</b> that opens only the deals portal.</p>"
        : askEmail
          ? "<p>" + esc(p.contactName) + " has no email yet. It becomes their login, and it is saved on their contact.</p>" +
            "<label>Email<input class=\"input\" name=\"newEmail\" type=\"email\" autocomplete=\"off\" required></label>" +
            "<p class=\"muted\">Other details: <button type=\"button\" class=\"btn btn-small\" data-act=\"edit-this-contact\">Edit contact</button></p>"
          : "<p class=\"error\">" + esc(p.contactName) + " has no email yet: it becomes their login. Ask an Admin to add it to the contact.</p>") +
        "<label>Kind of user <select class=\"input\" name=\"securityRoleId\">" +
        lists.portalRoles.map(function (r) { return opt(r.securityRoleId, r.name, r.code === def); }).join("") + "</select></label>");
    // Fill in the email (or anything else) and come back to this dialog with it.
    $form.on("click", "[data-act=edit-this-contact]", function () {
      editContact(p.contactId).then(function (c) { if (c) { d.close(); portalLink(dealPartyId); } });
    });
    var d = Nadlan.dialog.open({
      title: "Portal link · " + p.contactName, content: $form, width: 520,
      buttons: [
        { text: "Make the link", primary: true, click: function () {
          var roleId = $form.find("[name=securityRoleId]").val();
          var $email = $form.find("[name=newEmail]");
          var email = $email.length ? String($email.val() || "").trim() : null;
          if ($email.length && !(email && $email.get(0).checkValidity())) { d.showError("Enter " + p.contactName + "'s email."); $email.trigger("focus"); return; }
          d.busy(true);
          (email ? saveEmail(p.contactId, email) : Promise.resolve()).then(function () {
            return Nadlan.api.post("/api/deals/" + dealId + "/parties/" + p.dealPartyId + "/portal-link", { securityRoleId: roleId ? Number(roleId) : null });
          }).then(function (r) {
            d.busy(false);
            $form.html("<p>Send this link to " + esc(p.contactName) + " (valid " + r.expiresHours + " hours, once). They choose a password, then see this deal in My deals." +
              " Their login: <b>" + esc(r.email) + "</b>.</p><input class=\"input deal-link-box\" readonly value=\"" + esc(r.link) + "\">" +
              "<p><button type=\"button\" class=\"btn btn-primary\" data-copy>Copy</button></p>");
            $form.find("[data-copy]").on("click", function () {
              var $box = $form.find("input").trigger("select");
              (navigator.clipboard ? navigator.clipboard.writeText(r.link) : Promise.reject()).then(function () { $(this).text("Copied ✓"); }.bind(this), function () { $box.trigger("select"); });
            });
            load();
          }, function (err) { d.busy(false); d.showError(err.message); });
        } },
        { text: "Close", click: function () { d.close(); } }
      ]
    });
  }

  // ---- tasks ------------------------------------------------------------------------------------------------------

  $main.on("click", "[data-act=templates]", function () {
    var groups = [], byGroup = {};
    lists.templates.forEach(function (t) { var g = t.groupName || "Other"; if (!byGroup[g]) { byGroup[g] = []; groups.push(g); } byGroup[g].push(t); });
    var have = view.tasks.map(function (e) { return e.task.dealTaskTemplateId; });
    var $c = $("<div class=\"deal-template-list\"></div>").html(groups.map(function (g) {
      return "<h4>" + esc(g) + "</h4>" + byGroup[g].map(function (t) {
        var roleNames = t.roles.map(function (r) { var x = lists.roles.filter(function (y) { return y.id === r.contactRoleId; })[0]; return x ? x.name + (r.canUpload ? "↑" : "") : ""; }).join(", ");
        return "<label><input type=\"checkbox\" value=\"" + t.dealTaskTemplateId + "\"> " + esc(t.name) +
          " <span class=\"muted\">" + esc(roleNames) + (have.indexOf(t.dealTaskTemplateId) >= 0 ? " · already on the deal" : "") + "</span></label>";
      }).join("");
    }).join(""));
    var d = Nadlan.dialog.open({
      title: "Add tasks from templates", content: $c, width: 640,
      buttons: [
        { text: "Add", primary: true, click: function () {
          var ids = $c.find(":checked").map(function () { return Number(this.value); }).get();
          if (!ids.length) { d.showError("Tick at least one task."); return; }
          d.busy(true);
          Nadlan.api.post("/api/deals/" + dealId + "/tasks", { templateIds: ids }).then(function () { d.close(); load(); }, function (err) { d.busy(false); d.showError(err.message); });
        } },
        { text: "Cancel", click: function () { d.close(); } }
      ]
    });
  });

  function taskBody(t, roles, $form) {
    var r = Nadlan.dialog.readForm($form);
    return {
      name: r.name, groupName: r.groupName, description: r.description, sortOrder: r.sortOrder ? Number(r.sortOrder) : (t ? t.sortOrder : null),
      dealTaskStatusId: Number(r.dealTaskStatusId), waitingForRoleId: r.waitingForRoleId ? Number(r.waitingForRoleId) : null,
      referenceText: r.referenceText, partyNote: r.partyNote, internalNote: r.internalNote,
      roles: $form.find("[data-role-in]:checked").map(function () {
        var id = Number($(this).data("role-in"));
        return { contactRoleId: id, canUpload: $form.find("[data-role-up=" + id + "]").prop("checked") };
      }).get()
    };
  }

  function editTask(entry) {
    var t = entry ? entry.task : null;
    var inPlay = {};
    (entry ? entry.roles : [{ contactRoleId: role("OFFICE").id, canUpload: false }]).forEach(function (r) { inPlay[r.contactRoleId] = r; });
    var $form = $("<form class=\"form\"></form>").html(
      "<div class=\"form-row\"><label>Name<input class=\"input\" name=\"name\" maxlength=\"200\" required value=\"" + esc(t ? t.name : "") + "\"></label></div>" +
      "<div class=\"form-row\"><label>Group<input class=\"input\" name=\"groupName\" maxlength=\"100\" value=\"" + esc(t && t.groupName || "") + "\"></label>" +
      "<label>Order<input class=\"input\" name=\"sortOrder\" inputmode=\"numeric\" size=\"5\" value=\"" + (t ? t.sortOrder : "") + "\"></label></div>" +
      "<div class=\"form-row\"><label>Status<select class=\"input\" name=\"dealTaskStatusId\">" + lists.taskStatuses.filter(function (s) { return s.isActive || (t && s.id === t.dealTaskStatusId); })
        .map(function (s) { return opt(s.id, s.name, t ? s.id === t.dealTaskStatusId : false); }).join("") + "</select></label>" +
      "<label>Waiting for<select class=\"input\" name=\"waitingForRoleId\"><option value=\"\">—</option>" + lists.roles.filter(function (x) { return x.isActive; })
        .map(function (x) { return opt(x.id, x.name, t && t.waitingForRoleId === x.id); }).join("") + "</select></label></div>" +
      "<div class=\"form-row\"><label>Reference (e.g. ΚΗΔ number)<input class=\"input\" name=\"referenceText\" maxlength=\"200\" value=\"" + esc(t && t.referenceText || "") + "\"></label></div>" +
      "<div class=\"form-row\"><label>Description<textarea class=\"input\" name=\"description\">" + esc(t && t.description || "") + "</textarea></label></div>" +
      "<div class=\"form-row\"><label>Note for the parties<textarea class=\"input\" name=\"partyNote\">" + esc(t && t.partyNote || "") + "</textarea></label></div>" +
      "<div class=\"form-row\"><label>Internal note (office only)<textarea class=\"input\" name=\"internalNote\">" + esc(t && t.internalNote || "") + "</textarea></label></div>" +
      "<h4>Roles in play <span class=\"muted\">- who sees this task; ↑ = may upload</span></h4><div class=\"deal-roles-edit\">" +
      lists.roles.filter(function (x) { return x.isActive || inPlay[x.id]; }).map(function (x) {
        return "<label><input type=\"checkbox\" data-role-in=\"" + x.id + "\"" + (inPlay[x.id] ? " checked" : "") + "> " + esc(x.name) + "</label>" +
          "<label><input type=\"checkbox\" data-role-up=\"" + x.id + "\"" + (inPlay[x.id] && inPlay[x.id].canUpload ? " checked" : "") + "> may upload</label>";
      }).join("") + "</div>" + hiddenHtml(entry ? entry.hiddenFrom : [], "this task"));
    var d = Nadlan.dialog.open({
      title: t ? "Task · " + t.name : "New task", content: $form, width: 620,
      buttons: [
        { text: "Save", primary: true, click: function () {
          d.busy(true);
          var body = taskBody(t, entry && entry.roles, $form);
          var hidden = hiddenValue($form);
          var call = t ? Nadlan.api.put("/api/deals/" + dealId + "/tasks/" + t.dealTaskId, body).then(function () { return t.dealTaskId; })
            : Nadlan.api.post("/api/deals/" + dealId + "/tasks", body).then(function (r) { return r.dealTaskId; });
          call.then(function (taskId) {
            return Nadlan.api.put("/api/deals/" + dealId + "/tasks/" + taskId + "/hidden", { contactIds: hidden });
          }).then(function () { d.close(); load(); }, function (err) { d.busy(false); d.showError(err.message); load(); });
        } },
        { text: "Cancel", click: function () { d.close(); } }
      ]
    });
  }

  function taskEntry(id) { return view.tasks.filter(function (e) { return e.task.dealTaskId === id; })[0]; }

  $main.on("click", "[data-act=free-task]", function () { editTask(null); });
  $main.on("click", "[data-edit-task]", function () { editTask(taskEntry(Number($(this).data("edit-task")))); });

  // The status select on the task row: the rest of the task as it is.
  $main.on("change", "[data-task-status]", function () {
    var e = taskEntry(Number($(this).data("task-status")));
    var t = e.task;
    api(Nadlan.api.put("/api/deals/" + dealId + "/tasks/" + t.dealTaskId, {
      name: t.name, groupName: t.groupName, description: t.description, sortOrder: t.sortOrder, dealTaskStatusId: Number($(this).val()),
      waitingForRoleId: t.waitingForRoleId, referenceText: t.referenceText, partyNote: t.partyNote, internalNote: t.internalNote,
      roles: e.roles.map(function (r) { return { contactRoleId: r.contactRoleId, canUpload: r.canUpload }; })
    }));
  });

  $main.on("click", "[data-delete-task]", function () {
    var t = taskEntry(Number($(this).data("delete-task"))).task;
    Nadlan.dialog.confirm("Delete task", "Delete <b>" + esc(t.name) + "</b>? Its documents move to the deal's own documents (office only).", "Delete")
      .then(function (ok) { if (ok) { api(Nadlan.api.del("/api/deals/" + dealId + "/tasks/" + t.dealTaskId)); } });
  });

  $main.on("click", "[data-files]", function () {
    var t = taskEntry(Number($(this).data("files"))).task;
    Nadlan.filesDialog.open({ attachedToType: "DealTask", attachedToId: t.dealTaskId, title: "Documents · " + t.name, onChanged: load });
  });

  $main.on("click", "[data-act=deal-files]", function () {
    Nadlan.filesDialog.open({ attachedToType: "Deal", attachedToId: dealId, title: "Deal documents (office only)", onChanged: load });
  });

  // ---- one document: stage, next handler, task, new version of -------------------------------------------------

  $main.on("click", "[data-doc]", function () {
    var doc = view.documents.filter(function (x) { return x.fileAttachmentId === Number($(this).data("doc")); }, this)[0];
    var $form = $("<form class=\"form\"></form>").html(
      "<div class=\"form-row\"><label>Stage<select class=\"input\" name=\"stage\">" + ["Draft", "Final", "Other"].map(function (s) { return opt(s, s, s === doc.stage); }).join("") + "</select></label>" +
      "<label>Next handler<select class=\"input\" name=\"assignedToDealPartyId\"><option value=\"\">The office</option>" +
        view.parties.map(function (p) { return opt(p.dealPartyId, p.contactName + " · " + p.roleName, p.dealPartyId === doc.assignedToDealPartyId); }).join("") + "</select></label></div>" +
      "<div class=\"form-row\"><label>On<select class=\"input\" name=\"dealTaskId\"><option value=\"\">The deal itself (office only)</option>" +
        view.tasks.map(function (e) { return opt(e.task.dealTaskId, e.task.name, e.task.dealTaskId === doc.dealTaskId); }).join("") + "</select></label></div>" +
      "<div class=\"form-row\"><label>A new version of<select class=\"input\" name=\"replacesFileAttachmentId\"><option value=\"\">—</option>" +
        view.documents.filter(function (x) { return x.fileAttachmentId !== doc.fileAttachmentId; })
          .map(function (x) { return opt(x.fileAttachmentId, x.originalFileName + " · " + day(x.uploadedUtc), x.fileAttachmentId === doc.replacesFileAttachmentId); }).join("") + "</select></label></div>" +
      "<p class=\"muted\">The party assigned as next handler sees it under “For you” - when the task is one of theirs.</p>" +
      hiddenHtml(doc.hiddenFrom, "this document"));
    var d = Nadlan.dialog.open({
      title: doc.originalFileName, content: $form, width: 560,
      buttons: [
        { text: "Save", primary: true, click: function () {
          var r = Nadlan.dialog.readForm($form);
          d.busy(true);
          Nadlan.api.put("/api/deals/documents/" + doc.fileAttachmentId, {
            stage: r.stage, assignedToDealPartyId: r.assignedToDealPartyId ? Number(r.assignedToDealPartyId) : null,
            dealTaskId: r.dealTaskId ? Number(r.dealTaskId) : null, replacesFileAttachmentId: r.replacesFileAttachmentId ? Number(r.replacesFileAttachmentId) : null
          }).then(function () {
            return Nadlan.api.put("/api/deals/documents/" + doc.fileAttachmentId + "/hidden", { contactIds: hiddenValue($form) });
          }).then(function () { d.close(); load(); }, function (err) { d.busy(false); d.showError(err.message); });
        } },
        { text: "Cancel", click: function () { d.close(); } }
      ]
    });
  });

  // ---- header -----------------------------------------------------------------------------------------------------

  $main.on("submit", "[data-role=head]", function (e) {
    e.preventDefault();
    var r = Nadlan.dialog.readForm($(this));
    api(Nadlan.api.put("/api/deals/" + dealId, {
      title: r.title, dealStatusId: Number(r.dealStatusId), internalNotes: r.internalNotes, currencyCode: r.currencyCode,
      price: r.price ? Number(String(r.price).replace(/[^\d.,]/g, "").replace(",", ".")) : null
    }));
  });

  $main.on("click", "[data-act=history]", function () {
    Nadlan.historyDialog.open({ entityType: "Deal", entityId: dealId, title: "History · " + view.deal.title });
  });

  Nadlan.clientConfig = {};
  Nadlan.session.ready.then(function () {
    if (!Nadlan.session.can("CREATE_DEALS")) { $main.html("<p class=\"muted\">Your role doesn't include deals.</p>"); return null; }
    return Promise.all([Nadlan.api.get("/api/deals/lists"), Nadlan.api.get("/api/config/client"), Nadlan.reference.load()]).then(function (loaded) {
      lists = loaded[0];
      Nadlan.clientConfig = loaded[1]; // the files dialog: storage on/off, max file size
      var fromAsset = Number(params.get("newFromAsset"));
      if (!dealId && fromAsset > 0) { startFromAsset(fromAsset); return null; }
      if (!dealId) { window.location.replace("/deals.html"); return null; }
      return load();
    });
  }).catch(function (err) { $main.html("<p class=\"error\">" + esc(err.message) + "</p>"); });
})(window, document, jQuery);
