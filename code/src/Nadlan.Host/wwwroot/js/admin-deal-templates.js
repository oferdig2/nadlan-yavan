// Admin > Task templates (migration 031): the tasks a deal can copy - name, group, description, order, active, and the
// roles in play (who sees the task in the portal; ↑ = may upload). A deal's task is a copy: editing a template changes no deal.
(function (window, $) {
  "use strict";

  var Nadlan = window.Nadlan = window.Nadlan || {};
  var esc = Nadlan.format.escapeHtml;

  function initializeDealTemplates($root) {
    var data = { templates: [], roles: [] };
    $root.html("<div class=\"meta-toolbar\"><h2>Deal task templates</h2><button type=\"button\" class=\"btn btn-primary\" data-act=\"add\">+ Add a template</button></div>" +
      "<p class=\"meta-note muted\">A deal copies the templates it needs; its tasks can then be changed on that deal. The roles decide who sees the task in the portal.</p>" +
      "<div class=\"form-error\" hidden></div><table class=\"meta-table\"><thead><tr><th>Group</th><th>Task</th><th>Roles in play</th><th>Order</th><th>Active</th><th></th></tr></thead><tbody></tbody></table>");

    function showError(message) { $root.find(".form-error").text(message || "").prop("hidden", !message); }
    function roleName(id) { var r = data.roles.filter(function (x) { return x.id === id; })[0]; return r ? r.name : "#" + id; }

    function render() {
      $root.find("tbody").html(data.templates.map(function (t) {
        return "<tr class=\"" + (t.isActive ? "" : "inactive") + "\"><td>" + esc(t.groupName || "") + "</td><td>" + esc(t.name) + "</td>" +
          "<td>" + esc(t.roles.map(function (r) { return roleName(r.contactRoleId) + (r.canUpload ? " ↑" : ""); }).join(", ")) + "</td>" +
          "<td>" + t.sortOrder + "</td><td>" + (t.isActive ? "Yes" : "<span class=\"muted\">No</span>") + "</td>" +
          "<td><button type=\"button\" class=\"btn btn-small\" data-edit=\"" + t.dealTaskTemplateId + "\">Edit</button></td></tr>";
      }).join("") || "<tr><td colspan=\"6\" class=\"muted\">No templates yet.</td></tr>");
    }

    function load() {
      Nadlan.api.get("/api/admin/deal-templates").then(function (d) { data = d; showError(""); render(); }, function (err) { showError(err.message); });
    }

    function open(t) {
      var inPlay = {};
      (t ? t.roles : []).forEach(function (r) { inPlay[r.contactRoleId] = r; });
      var $form = $("<form class=\"form\"></form>").html(
        "<label>Name<input class=\"input\" name=\"name\" maxlength=\"200\" value=\"" + esc(t ? t.name : "") + "\"></label>" +
        "<label>Group<input class=\"input\" name=\"groupName\" maxlength=\"100\" value=\"" + esc(t && t.groupName || "") + "\"></label>" +
        "<label>Description<textarea class=\"input\" name=\"description\">" + esc(t && t.description || "") + "</textarea></label>" +
        "<label>Sort order<input class=\"input\" name=\"sortOrder\" data-type=\"number\" value=\"" + (t ? t.sortOrder : (data.templates.length + 1) * 10) + "\"></label>" +
        "<label class=\"check\"><input type=\"checkbox\" name=\"isActive\"" + (!t || t.isActive ? " checked" : "") + "> Active (offered on deals)</label>" +
        "<h4>Roles in play</h4><div class=\"deal-roles-edit\" style=\"display:grid;grid-template-columns:1fr auto;gap:4px 16px\">" +
        data.roles.filter(function (r) { return r.isActive || inPlay[r.id]; }).map(function (r) {
          return "<label><input type=\"checkbox\" data-role-in=\"" + r.id + "\"" + (inPlay[r.id] ? " checked" : "") + "> " + esc(r.name) + "</label>" +
            "<label><input type=\"checkbox\" data-role-up=\"" + r.id + "\"" + (inPlay[r.id] && inPlay[r.id].canUpload ? " checked" : "") + "> may upload</label>";
        }).join("") + "</div>");
      var d = Nadlan.dialog.open({
        title: t ? "Edit task template" : "New task template", content: $form, width: 560,
        buttons: [
          { text: "Save", primary: true, click: function () {
            var r = Nadlan.dialog.readForm($form);
            var body = {
              name: r.name, groupName: r.groupName, description: r.description, sortOrder: r.sortOrder || 0, isActive: r.isActive,
              roles: $form.find("[data-role-in]:checked").map(function () {
                var id = Number($(this).data("role-in"));
                return { contactRoleId: id, canUpload: $form.find("[data-role-up=" + id + "]").prop("checked") };
              }).get()
            };
            d.busy(true);
            (t ? Nadlan.api.put("/api/admin/deal-templates/" + t.dealTaskTemplateId, body) : Nadlan.api.post("/api/admin/deal-templates", body))
              .then(function () { d.close(); load(); }, function (err) { d.busy(false); d.showError(err.message); });
          } },
          { text: "Cancel", click: function () { d.close(); } }
        ]
      });
    }

    $root.on("click", "[data-act=add]", function () { open(null); });
    $root.on("click", "[data-edit]", function () {
      var id = Number($(this).data("edit"));
      open(data.templates.filter(function (t) { return t.dealTaskTemplateId === id; })[0]);
    });
    load();
  }

  Nadlan.initializeDealTemplates = initializeDealTemplates;
})(window, jQuery);
