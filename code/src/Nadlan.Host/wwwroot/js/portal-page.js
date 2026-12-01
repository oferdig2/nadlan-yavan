// The deals portal (portal.html): a party's deals (owner, 2026-11-23). ?deal=12 opens one deal: its Assets (and the 2D / 3D
// view, deal-view.html), "For you" (documents assigned to me), and the tasks where one of my roles is in play, with their
// documents and - where the office asked for it - an upload spot. What isn't mine is never sent by the server.
(function (window, document, $) {
  "use strict";

  var Nadlan = window.Nadlan;
  var esc = Nadlan.format.escapeHtml;
  var $main = $("#portal");

  function color(c) { return /^#[0-9a-fA-F]{6}$/.test(c || "") ? c : "#64748b"; }
  function chip(text, c) { return "<span class=\"portal-chip\" style=\"--c:" + color(c) + "\">" + esc(text) + "</span>"; }
  function size(bytes) {
    if (!bytes) { return ""; }
    var units = ["B", "KB", "MB", "GB"], i = 0, v = bytes;
    while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return (i ? v.toFixed(v < 10 ? 1 : 0) : v) + " " + units[i];
  }
  function day(utc) { return utc ? new Date(utc).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" }) : ""; }
  function sqm(v) { return v === null || v === undefined ? null : Number(v).toLocaleString("en-US", { maximumFractionDigits: 0 }) + " m²"; }
  function fail(err) { $main.html("<p class=\"error\">" + esc(err.message || "Something went wrong.") + "</p>"); }

  // ---- my deals -----------------------------------------------------------------------------------------------

  function showList() {
    Nadlan.api.get("/api/portal/deals").then(function (deals) {
      if (deals.length === 1 && !new URLSearchParams(window.location.search).has("all")) {
        window.location.replace("/portal.html?deal=" + deals[0].dealId); // one deal: straight to it
        return;
      }
      if (!deals.length) {
        $main.html("<h1>My deals</h1><p class=\"portal-empty\">No deals here yet. When the office adds you to a deal, it shows here.</p>");
        return;
      }
      $main.html("<h1>My deals</h1>" + deals.map(function (d) {
        return "<a class=\"portal-card\" href=\"/portal.html?deal=" + d.dealId + "\">" +
          "<h3>" + esc(d.title) + "</h3>" +
          "<div>" + chip(d.status, d.statusColor) + (d.assignedToMe ? " <span class=\"portal-chip portal-for-you\">" + d.assignedToMe + " for you</span>" : "") + "</div>" +
          "<p class=\"portal-line\">You: " + esc(d.myRoles.join(", ")) + " · " + d.tasks + " task" + (d.tasks === 1 ? "" : "s") + " · " +
          d.documents + " document" + (d.documents === 1 ? "" : "s") + "</p></a>";
      }).join(""));
    }, fail);
  }

  // ---- one deal -------------------------------------------------------------------------------------------------

  function docItem(d, showTask) {
    return "<li><a class=\"grow\" href=\"/api/portal/files/" + d.fileAttachmentId + "/content\" target=\"_blank\" rel=\"noopener\">" + esc(d.name) + "</a>" +
      "<span class=\"portal-chip light\">" + esc(d.stage) + "</span>" +
      (d.assignedToMe ? "<span class=\"portal-chip portal-for-you\">For you</span>" : "") +
      "<span class=\"portal-line\">" + size(d.size) + " · " + day(d.uploadedUtc) + (showTask ? " · " + esc(showTask) : "") + "</span>" +
      "<a href=\"/api/portal/files/" + d.fileAttachmentId + "/content?download=true\" title=\"Download\">⬇</a>" +
      (d.mine ? "<button type=\"button\" class=\"portal-link-btn\" data-delete=\"" + d.fileAttachmentId + "\" data-name=\"" + esc(d.name) + "\">Delete</button>" : "") +
      "</li>";
  }

  function assetCard(a) {
    var facts = [["Type", a.propertyType], ["Area", a.area], ["Plot", a.otPlot], ["KAEK", a.kaek], ["Plot size", sqm(a.plotSqm)], ["House size", sqm(a.houseSqm)]]
      .filter(function (f) { return f[1]; });
    return "<div class=\"portal-card portal-asset\"><h3>" + esc(a.propertyType || "Property") + (a.area ? " · " + esc(a.area) : "") + "</h3>" +
      "<dl>" + facts.map(function (f) { return "<dt>" + f[0] + "</dt><dd>" + esc(String(f[1])) + "</dd>"; }).join("") + "</dl></div>";
  }

  function taskCard(t) {
    return "<div class=\"portal-card portal-task" + (t.done ? " done" : "") + "\" style=\"--c:" + color(t.statusColor) + "\" data-task=\"" + t.dealTaskId + "\">" +
      "<h3>" + esc(t.name) + "</h3>" +
      "<div>" + chip(t.status, t.statusColor) + (t.waitingFor ? " <span class=\"portal-line\">Waiting for: " + esc(t.waitingFor) + "</span>" : "") + "</div>" +
      (t.description ? "<p class=\"portal-line\">" + esc(t.description) + "</p>" : "") +
      (t.reference ? "<p class=\"portal-line\">Reference: " + esc(t.reference) + "</p>" : "") +
      (t.note ? "<div class=\"portal-note\">" + esc(t.note) + "</div>" : "") +
      (t.documents.length ? "<ul class=\"portal-docs\">" + t.documents.map(function (d) { return docItem(d); }).join("") + "</ul>" : "") +
      (t.canUpload
        ? "<div class=\"portal-upload\"><label class=\"portal-big secondary\">Upload a document<input type=\"file\" multiple data-upload=\"" + t.dealTaskId + "\"></label>" +
          "<div class=\"portal-progress\" data-progress=\"" + t.dealTaskId + "\"></div></div>"
        : "") +
      "</div>";
  }

  function showDeal(dealId) {
    Nadlan.api.get("/api/portal/deals/" + dealId).then(function (d) {
      document.title = "GreekPlot — " + d.title;
      var taskName = {};
      d.tasks.forEach(function (t) { taskName[t.dealTaskId] = t.name; });
      var groups = [], byGroup = {};
      d.tasks.forEach(function (t) {
        var g = t.group || "Tasks";
        if (!byGroup[g]) { byGroup[g] = []; groups.push(g); }
        byGroup[g].push(t);
      });

      $main.html(
        "<a class=\"portal-back\" href=\"/portal.html?all=1\">← My deals</a>" +
        "<h1>" + esc(d.title) + "</h1>" +
        "<div>" + chip(d.status, d.statusColor) + " <span class=\"portal-line\">You: " + esc(d.myRoles.join(", ")) + "</span></div>" +
        (d.assignedToMe.length
          ? "<h2>For you</h2><div class=\"portal-card\"><ul class=\"portal-docs\">" +
            d.assignedToMe.map(function (doc) { return docItem(doc, taskName[doc.dealTaskId]); }).join("") + "</ul></div>"
          : "") +
        // The office may keep the property from a party (V2): then no Assets and no map.
        (d.canSeeAssets && d.assets.length
          ? "<h2>Property</h2>" + d.assets.map(assetCard).join("") +
            "<p><a class=\"portal-big\" href=\"/deal-view.html?deal=" + d.dealId + "\">View on the map (2D / 3D)</a></p>"
          : "") +
        (d.tasks.length
          ? groups.map(function (g) { return "<h2>" + esc(g) + "</h2>" + byGroup[g].map(taskCard).join(""); }).join("")
          : "<h2>Tasks</h2><p class=\"portal-empty\">Nothing for you yet. The office adds what you need to see or send.</p>"));
    }, function (err) {
      if (err.status === 404) {
        $main.html("<a class=\"portal-back\" href=\"/portal.html?all=1\">← My deals</a><p class=\"portal-empty\">This deal isn't there for you.</p>");
      } else { fail(err); }
    });
  }

  // Uploads: the Files flow through the portal's API (file-upload.js), one line of progress per file; then the deal reloads.
  $main.on("change", "input[data-upload]", function () {
    var taskId = Number($(this).data("upload"));
    var files = Array.prototype.slice.call(this.files || []);
    this.value = "";
    var $progress = $main.find("[data-progress=" + taskId + "]");
    var pending = files.length;
    files.forEach(function (file) {
      var $line = $("<div></div>").text(file.name + ": waiting…").appendTo($progress);
      var up = Nadlan.fileUploads.upload(file, {
        attachedToType: "DealTask", attachedToId: taskId,
        startUrl: "/api/portal/tasks/" + taskId + "/uploads", uploadsUrl: "/api/portal/uploads"
      }, {
        onProgress: function (sent, total) { $line.text(file.name + ": " + Math.round(100 * sent / Math.max(1, total)) + "%"); },
        onState: function (state, message) {
          if (state === "failed") { $line.html(esc(file.name) + ": <span class=\"error\">" + esc(message || "failed") + "</span>"); }
          else if (state === "waiting") { $line.text(file.name + ": " + (message || "waiting…")); }
          else if (state === "completing") { $line.text(file.name + ": finishing…"); }
        }
      });
      up.promise.then(function () {
        $line.text(file.name + ": uploaded ✓");
        if (--pending === 0) { showDeal(currentDeal); }
      }, function () { pending--; });
    });
  });

  $main.on("click", "[data-delete]", function () {
    var id = $(this).data("delete");
    if (!window.confirm("Delete " + $(this).data("name") + "? Only you uploaded it; the office will no longer see it.")) { return; }
    Nadlan.api.del("/api/portal/files/" + id).then(function () { showDeal(currentDeal); }, function (err) { window.alert(err.message); });
  });

  var currentDeal = Number(new URLSearchParams(window.location.search).get("deal")) || null;
  Nadlan.session.ready.then(function () {
    if (currentDeal) { showDeal(currentDeal); } else { showList(); }
  }, fail);
})(window, document, jQuery);
