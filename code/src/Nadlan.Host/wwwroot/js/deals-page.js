// The office's deals list (deals.html): open / closed / status / text; a row opens deal.html?id=.
(function (window, $) {
  "use strict";

  var Nadlan = window.Nadlan;
  var esc = Nadlan.format.escapeHtml;
  var $list = $("#deals-list"), $open = $("[data-role=open]"), $status = $("[data-role=status]"), $q = $("[data-role=q]");
  var timer = null;

  function day(utc) { return utc ? new Date(utc).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" }) : ""; }

  function load() {
    var open = $open.val();
    Nadlan.api.get("/api/deals", { closed: open === "" ? null : open === "closed", statusId: $status.val() || null, q: $q.val() || null }).then(function (rows) {
      if (!rows.length) { $list.html("<p class=\"muted\">No deals here.</p>"); return; }
      $list.html("<table class=\"meta-table deals-table\"><thead><tr><th>Deal</th><th>Status</th><th>Assets</th><th>Buyers</th><th>Sellers</th>" +
        "<th>Open tasks</th><th>Last change</th></tr></thead><tbody>" + rows.map(function (d) {
          return "<tr><td><a href=\"/deal.html?id=" + d.dealId + "\">" + esc(d.title) + "</a>" +
            (Nadlan.session.user().isAdmin && d.createdByName ? "<div class=\"muted\">" + esc(d.createdByName) + "</div>" : "") + "</td>" +
            "<td>" + Nadlan.format.statusBadge(d.statusName, d.statusColor) + "</td><td>" + d.assetCount + "</td>" +
            "<td>" + Nadlan.format.text(d.buyers) + "</td><td>" + Nadlan.format.text(d.sellers) + "</td>" +
            "<td>" + d.openTasks + "</td><td class=\"nowrap\">" + day(d.updatedUtc) + "</td></tr>";
        }).join("") + "</tbody></table>");
    }, function (err) { $list.html("<p class=\"error\">" + esc(err.message) + "</p>"); });
  }

  $open.add($status).on("change", load);
  $q.on("input", function () { clearTimeout(timer); timer = setTimeout(load, 300); });

  Nadlan.session.ready.then(function () {
    if (!Nadlan.session.can("CREATE_DEALS")) { $list.html("<p class=\"muted\">Your role doesn't include deals.</p>"); return null; }
    return Nadlan.api.get("/api/deals/lists").then(function (lists) {
      $status.append(lists.statuses.map(function (s) { return "<option value=\"" + s.id + "\">" + esc(s.name) + "</option>"; }).join(""));
      load();
    });
  }).catch(function (err) { $list.html("<p class=\"error\">" + esc(err.message) + "</p>"); });
})(window, jQuery);
