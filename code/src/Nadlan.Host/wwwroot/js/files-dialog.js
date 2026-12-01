// Files dialog for one entity: semantic drop zones on top, the entity's files below, grouped by category.
// Same component for Parcel and Asset; only the zone set differs.
(function (window, $) {
  "use strict";

  var Nadlan = window.Nadlan = window.Nadlan || {};

  // Which drop zones each entity gets, and the initial document type per kind of file.
  // Codes are file_type.code values (migration 004); users can change the type afterwards.
  var ZONES = {
    Parcel: [
      { label: "Images", accept: "image/*", types: { image: "PHOTO", other: "PHOTO" } },
      { label: "Drone", accept: "image/*,video/*", types: { image: "DRONE_PHOTO", video: "DRONE_VIDEO", other: "DRONE_PHOTO" } },
      { label: "Title", types: { other: "TABO" } }, // remark 12: the box says "Title"; the document type stays TABO
      { label: "Legal documents", types: { other: "TITLE" } },
      { label: "Cadastral / plans", types: { other: "CADASTRAL_PLAN" } },
      { label: "Other", types: { other: "OTHER" } }
    ],
    // Scenario 15: e.g. a signed authorisation from an Agent belongs to the Contact, not to one Asset.
    Contact: [
      { label: "Signed permission", types: { other: "SIGNED_PERMISSION" } },
      { label: "ID / documents", types: { other: "DIGITAL_ID" } },
      { label: "Other", types: { other: "OTHER" } }
    ],
    Portfolio: [
      { label: "Images", accept: "image/*", types: { image: "PHOTO", other: "PHOTO" } },
      { label: "Documents", types: { other: "OTHER" } }
    ],
    // A deal's own documents (office only) and a deal task's (its parties see them): one box (migration 031).
    Deal: [{ label: "Deal documents", types: { other: "DEAL_DOC" } }],
    DealTask: [{ label: "Documents for this task", types: { other: "DEAL_DOC" } }],
    Asset: [
      { label: "Images", accept: "image/*", types: { image: "PHOTO", other: "PHOTO" } },
      { label: "Videos", accept: "video/*", types: { video: "VIDEO", other: "VIDEO" } },
      { label: "Drone", accept: "image/*,video/*", types: { image: "DRONE_PHOTO", video: "DRONE_VIDEO", other: "DRONE_PHOTO" } },
      { label: "Legal documents", types: { other: "MANDATE" } },
      { label: "Engineering", types: { other: "FLOOR_PLANS" } },
      { label: "Other", types: { other: "OTHER" } }
    ]
  };

  var CATEGORY_ORDER = ["Marketing", "Legal", "Cadastral", "Engineering", "Permission", "General"];

  // A drone's flight log (DJI_0898.SRT beside DJI_0898.MP4): the video's GPS and height per second - not a picture.
  // Hidden from the grid until asked for (owner, 2026-11-05); later it may place its video on the map.
  function isFlightLog(f) { return /\.srt$/i.test(f.originalFileName || ""); }

  /**
   * @param {{ attachedToType: "Parcel"|"Asset", attachedToId: number, title: string, onChanged?: function(): void }} options
   */
  function open(options) {
    return Promise.all([Nadlan.reference.load(),
      Nadlan.api.get("/api/files/rights", { attachedToType: options.attachedToType, attachedToId: options.attachedToId })]).then(function (loaded) {
      var ref = loaded[0];
      var rights = loaded[1]; // { canUpload, categories } - the server filters and checks anyway
      var config = Nadlan.clientConfig || {};
      var $body = $("<div class=\"files-dialog\"></div>");
      var changed = false;

      var d = Nadlan.dialog.open({
        title: options.title,
        content: $body,
        width: Math.min(900, window.innerWidth - 40),
        modal: false,
        buttons: [{ text: "Close", click: function () { d.close(); } }],
        onClose: function () { if (changed && options.onChanged) { options.onChanged(); } }
      });

      if (!config.storageConfigured) {
        $body.html("<div class=\"form-error\">File storage is not configured yet. Set Nadlan:Storage:Bucket " +
          "(<code>.\\config.ps1 set ms:host Nadlan:Storage:Bucket &lt;bucket&gt;</code>) and restart.</div>");
        return d;
      }

      var $zones = $("<div class=\"zones\"></div>").appendTo($body);
      var $gallery = $("<div class=\"gallery\" data-view-set><div class=\"muted\">Loading…</div></div>").appendTo($body);
      var files = [];
      var showLogs = false;

      // Drop zones only where the user may add files, and only for document kinds they may see.
      var categoryOf = {};
      ref.fileTypes.forEach(function (t) { categoryOf[t.code] = t.category; });
      var zones = rights.canUpload ? (ZONES[options.attachedToType] || ZONES.Asset).filter(function (zone) {
        return rights.categories.indexOf(categoryOf[zone.types.other]) >= 0;
      }) : [];
      $zones.prop("hidden", zones.length === 0);
      zones.forEach(function (zone) {
        Nadlan.initializeFileUploadZone($("<div></div>").appendTo($zones), {
          attachedToType: options.attachedToType,
          attachedToId: options.attachedToId,
          zone: zone,
          fileTypes: ref.fileTypes.filter(function (t) { return rights.categories.indexOf(t.category) >= 0; }),
          maxFileSizeBytes: config.maxFileSizeBytes,
          onUploaded: function () { changed = true; loadSoon(); }
        });
      });

      // Many files finishing close together (multi-file drop) cause one reload, not one per file.
      var loadTimer = null;
      function loadSoon() {
        clearTimeout(loadTimer);
        loadTimer = setTimeout(load, 700);
      }

      function load() {
        Nadlan.api.get("/api/files", { attachedToType: options.attachedToType, attachedToId: options.attachedToId })
          .then(function (list) { files = list; render(); recenter(); },
                function (err) { $gallery.html("<div class=\"error\">" + Nadlan.format.escapeHtml(err.message) + "</div>"); });
      }

      // Opened while still loading (small): centred again once the files are in, so it stays inside the window.
      function recenter() {
        try { d.$el.dialog("option", "position", { my: "center", at: "center", of: window }); } catch (e) { /* closed meanwhile */ }
      }

      function render() {
        if (!files.length) { $gallery.html("<div class=\"muted\">" + (rights.canUpload ? "No files yet - drop some above." : "No files you can see here.") + "</div>"); return; }
        var esc = Nadlan.format.escapeHtml;
        var logs = files.filter(isFlightLog).length;
        var byCategory = {};
        files.forEach(function (f) {
          if (!showLogs && isFlightLog(f)) { return; }
          (byCategory[f.category] = byCategory[f.category] || []).push(f);
        });
        $gallery.html(CATEGORY_ORDER.filter(function (c) { return byCategory[c]; }).map(function (c) {
          return "<section class=\"gallery-group\"><h4>" + esc(c) + " <span class=\"muted\">(" + byCategory[c].length + ")</span></h4>" +
            "<div class=\"file-grid\">" + byCategory[c].map(function (f) { return Nadlan.renderFileCard(f, { openLink: true }); }).join("") + "</div></section>";
        }).join("") +
          (logs ? "<div class=\"muted flight-logs\">" + logs + " drone flight log" + (logs === 1 ? "" : "s") + " (.SRT) " +
            (showLogs ? "shown. <a href=\"#\" data-act=\"toggle-logs\">Hide</a>" : "hidden. <a href=\"#\" data-act=\"toggle-logs\">Show</a>") + "</div>" : ""));
      }

      $gallery.on("click", "[data-act=toggle-logs]", function (e) { e.preventDefault(); showLogs = !showLogs; render(); });

      function openFile(id) { window.open("/api/files/" + id + "/content", "_blank", "noopener"); }

      // Click = the file's details; double-click = open the file (owner, 2026-11-30). The details wait a moment so a
      // double-click doesn't open them first. The hover "Open" link is a plain link and opens the file on its own.
      var detailsTimer = null;
      $gallery.on("click", ".file-card", function (e) {
        if ($(e.target).closest(".file-open-link").length) { return; }
        var id = Number($(this).data("fileId"));
        var file = files.filter(function (f) { return f.fileAttachmentId === id; })[0];
        if (!file) { return; }
        if (!rights.canUpload) { openFile(id); return; } // view only: a click opens it
        window.clearTimeout(detailsTimer);
        detailsTimer = window.setTimeout(function () {
          Nadlan.fileMetadataEditor.open(file, ref.fileTypes.filter(function (t) { return rights.categories.indexOf(t.category) >= 0; })).then(function (result) {
            if (result) { changed = true; load(); }
          });
        }, 250);
      });
      $gallery.on("dblclick", ".file-card", function (e) {
        if ($(e.target).closest(".file-open-link").length || !rights.canUpload) { return; } // view only: the click opened it already
        window.clearTimeout(detailsTimer);
        openFile(Number($(this).data("fileId")));
      });

      load();
      return d;
    });
  }

  Nadlan.filesDialog = { open: open };
})(window, jQuery);
