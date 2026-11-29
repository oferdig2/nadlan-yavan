using System.Text.RegularExpressions;

namespace Nadlan.KaekImporter.Cadastre;

// The record page's two extracts (brief V2 §1): the descriptive extract (ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ, "KF") and the spatial
// extract (ΑΠΟΣΠΑΣΜΑ ΧΩΡΙΚΗΣ ΒΑΣΗΣ, the cadastral diagram, "KD"). Both come from the record page's ShowDocs form. What the
// form holds, how the site answers and the PDFs' text layer are NOT verified yet (no extract was ever requested by this
// module): anything unexpected stops the run with the site's own text, and the parsers read only what they recognise - an
// extract whose heading isn't found counts as a scan (NeedsOcr) and is stored anyway.

/// <summary>The body of one extract request, and the form's script hooks that didn't stop it (logged for the reviewer).</summary>
public sealed record ExtractRequestPlan(string Body, IReadOnlyList<string> Notes);

public static partial class ExtractRequest
{
    public const string Descriptive = "ShowKF";
    public const string Spatial = "ShowKD";

    // A hook with any of these is a confirmation or a charging notice: never clicked through (brief V2 §1.1, "probably charged").
    private static readonly string[] StopWords = { "confirm", "alert", "prompt", "χρεω", "χρέω", "charge", "€", "ευρω", "ευρώ", "πληρω", "πληρώ", "κοστ", "κόστ" };

    /// <summary>
    /// The body the record page's own form would post for <paramref name="button"/> (ShowKF or ShowKD) of unit
    /// {KAEK}-{v}-{h}: exactly <c>ShowKF={KAEK}-{v}-{h}</c>, with the form's anti-forgery token when it has one (brief V2 §3).
    /// Null when the page has no such button (nothing to request). Anything else about the form that isn't as expected - another
    /// field, another action or method, an AJAX form, a button for another unit, a confirmation or charging hook - stops the
    /// run: <see cref="CadastreTroubleException"/> with the form as the page has it, and nothing is sent.
    /// </summary>
    public static ExtractRequestPlan? Plan(RecordPageData record, string recordPath, string button, string kaek, int v, int h)
    {
        var form = record.FormWith(button);
        if (form is null) return null;
        var what = button == Descriptive ? "descriptive extract (ShowKF)" : "diagram (ShowKD)";
        var expected = $"{kaek}-{v}-{h}";
        var problems = new List<string>();
        var notes = new List<string>();

        var action = Uri.TryCreate(new Uri(CadastreAllowList.Origin + recordPath.Split('?')[0]), form.Action.Trim(), out var a) ? a : null;
        if (action is null || action.GetLeftPart(UriPartial.Authority) != CadastreAllowList.Origin
            || !string.Equals(action.AbsolutePath, CadastreAllowList.ShowDocsPath, StringComparison.OrdinalIgnoreCase) || action.Query.Length > 0)
        {
            problems.Add($"its action is \"{form.Action}\"");
        }

        if (!string.Equals(form.Method?.Trim(), "post", StringComparison.OrdinalIgnoreCase)) problems.Add($"its method is \"{form.Method ?? "(none: GET)"}\"");
        if (form.Enctype is { Length: > 0 } enc && !string.Equals(enc.Trim(), "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"it is sent as {enc}");
        }

        if (form.Ajax) problems.Add("it posts by AJAX (data-ajax)");
        foreach (var hook in form.Hooks)
        {
            if (StopWords.Any(w => hook.Contains(w, StringComparison.OrdinalIgnoreCase))) problems.Add("it asks first: " + hook);
            else notes.Add(hook);
        }

        var parts = new List<string>();
        var submitter = form.Fields.First(f => f.IsSubmit && f.Name == button);
        if (submitter.Value != expected) problems.Add($"its {button} button is for \"{submitter.Value}\", not {expected}");
        var tokens = 0;
        foreach (var f in form.Fields)
        {
            if (ReferenceEquals(f, submitter))
            {
                parts.Add($"{button}={expected}");
            }
            else if (f.IsSubmit)
            {
                // Another button (e.g. the other extract): a browser sends only the one clicked.
            }
            else if (f.Name == CadastreAllowList.TokenField && f.Tag == "input" && f.Type == "hidden" && TokenValue().IsMatch(f.Value) && ++tokens == 1)
            {
                parts.Add($"{CadastreAllowList.TokenField}={Uri.EscapeDataString(f.Value)}");
            }
            else
            {
                problems.Add($"it has a field {f.Tag}[name={f.Name}{(f.Type.Length > 0 ? ", type=" + f.Type : "")}]");
            }
        }

        if (problems.Count > 0)
        {
            throw new CadastreTroubleException(
                $"The {what} form of {kaek}/{v}/{h} is not as expected - {string.Join("; ", problems)}. Nothing was sent. The form: {Describe(form)}");
        }

        var body = string.Join("&", parts);
        CadastreAllowList.Check("POST", CadastreAllowList.ShowDocsPath, body); // the same guard again, before anything is sent
        return new ExtractRequestPlan(body, notes);
    }

    private static string Describe(ExtractForm form) => CadastreText.Cap(
        $"action={form.Action} method={form.Method ?? "-"} enctype={form.Enctype ?? "-"}{(form.Ajax ? " data-ajax" : "")} fields: " +
        string.Join(", ", form.Fields.Select(f => $"{f.Tag}{(f.Type.Length > 0 ? "/" + f.Type : "")} {f.Name}={CadastreText.Cap(f.Value, 40)}")) +
        (form.Hooks.Count > 0 ? " hooks: " + string.Join(", ", form.Hooks) : ""), 600)!;

    [GeneratedRegex(@"^[A-Za-z0-9+/=_-]{1,400}$")]
    private static partial Regex TokenValue();
}


// ---- the descriptive extract (KF) --------------------------------------------------------------------------------------

/// <summary>A person or body in one of the extract's registrations (ΠΡΟΗΝ ΚΥΡΙΟΣ, ΝΕΟΣ ΚΥΡΙΟΣ, ΔΙΚΑΙΟΥΧΟΣ ...).</summary>
/// <param name="EntityLabel">The block names a body ("Επωνυμία") instead of a person ("Ονοματεπώνυμο Φυσικού Προσώπου").</param>
public sealed record ExtractPerson(string RoleHeading, string Role, string? ShareText, string Name, bool EntityLabel, string? EntityTypeText,
    string? TaxId, string? Address, PersonDetailsDto Details)
{
    public bool NoPersonNames => Details.FatherName is null && Details.MotherName is null && !LegalEntityRule.IsHeirs(Name) && !LegalEntityRule.IsUnknown(Name);
}

/// <summary>
/// An acquisition title an entry's remarks cite (a correction's "ΜΕ ΤΙΤΛΟΥΣ ΚΤΗΣΗΣ ΤΟ ΥΠ. ΑΡΙΘΜ. 1234/21-08-1982 ΣΥΜΒΟΛΑΙΟ ..."):
/// the deed, its kind, the notary and town, and where the old registry transcribed it (volume and number), which the
/// mortgage-registry archive search needs.
/// </summary>
public sealed record TitleCitation(string? DeedNo, DateOnly? DeedDate, string? KindText, string? NotaryName, string? NotaryTown,
    string? RegistryOffice, string? Volume, string? EntryNumber);

/// <summary>One registration of the extract: the right, the registration, the act, the document and its persons.</summary>
public sealed record ExtractEntry(
    string Section, string? RightText, string? RegNo, int? RegYear, DateOnly? RegDate, string? Office, string? RegStatusText,
    string? ActText, string ActTypeCode, string? DocumentText, string? DeedNo, DateOnly? DeedDate, string? IssuerText,
    decimal? Price, decimal? ObjectiveValue, IReadOnlyList<ExtractPerson> Persons)
{
    public bool IsSale => ActTypeCode is ActType.Sale or ActType.Auction;

    /// <summary>"ΤΡΟΠΗ ΣΕ ΟΡΙΣΤΙΚΗ ΤΗΝ 1/2/2003" (or ΕΤΡΑΠΗ): the provisional registration was made final that day.</summary>
    public DateOnly? FinalDate { get; init; }

    /// <summary>The entry's own heading: "ΜΕΤΑΒΟΛΗ : ΠΛΗΡΗΣ (ΑΡΧΙΚΩΝ ΕΓΓΡΑΦΩΝ)", "ΑΙΤΗΣΗ ΑΦΟΡΑ: ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ", "ΑΠΟΦΑΣΗ - ...".</summary>
    public string? HeadingText { get; init; }

    /// <summary>A decision's "Αποτέλεσμα Απόφασης" (e.g. ΔΕΧΕΤΑΙ ΟΛΙΚΩΣ).</summary>
    public string? ResultText { get; init; }

    /// <summary>The entry's own Παρατηρήσεις (never the parcel's remarks).</summary>
    public string? RemarksText { get; init; }

    /// <summary>"Αιτία/-ες Κτήσης" (cause of acquisition), e.g. ΝΟΜΟΣ.</summary>
    public string? CauseText { get; init; }

    public IReadOnlyList<TitleCitation> Citations { get; init; } = Array.Empty<TitleCitation>();
}

/// <summary>A row of ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ (or ΑΝΑΜΟΡΦΩΣΕΙΣ / ΑΛΛΑΓΕΣ): the initial areas, or a correction's or later change's.</summary>
/// <param name="Kind">Initial (ΑΡΧΙΚΗ ΕΓΓΡΑΦΗ) | Correction (ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ) | Later (ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΑΛΛΑΓΕΣ).</param>
public sealed record AreaChange(string Kind, decimal? TitleAreaSqm, decimal? AreaSqm, string? RegNo, DateOnly? RegDate, string? Office,
    string? RegStatusText, DateOnly? FinalDate, string? ActText, string? DocumentText, string? IssuerText, string? RemarksText);

public static class AreaChangeKind
{
    public const string Initial = "Initial";
    public const string Correction = "Correction";
    public const string Later = "Later";
}

/// <summary>What a descriptive extract says. <see cref="Readable"/> false = no text layer, or not the layout we know (NeedsOcr).</summary>
/// <param name="Kaek">"990000000001/0/0" (the extract writes "99 000 00 00 001 / 0 / 0"), or null.</param>
/// <param name="RemarksText">The parcel's own ΠΕΡΙΓΡΑΦΗ or ΠΑΡΑΤΗΡΗΣΕΙΣ (never an entry's).</param>
public sealed record DescriptiveExtractData(
    bool Readable, string? Kaek, string? PropertyKind, decimal? TitleAreaSqm, decimal? MeasuredAreaSqm, string? AddressText,
    string? RemarksText, string? OtText, string? OfficeText, IReadOnlyList<ExtractEntry> Entries)
{
    public static DescriptiveExtractData Unreadable { get; } = new(false, null, null, null, null, null, null, null, null, Array.Empty<ExtractEntry>());

    /// <summary>ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ: the initial areas first, then each correction or later change.</summary>
    public IReadOnlyList<AreaChange> AreaHistory { get; init; } = Array.Empty<AreaChange>();

    /// <summary>ΠΑΡΑΠΟΜΠΕΣ: related parcels, "990000000201/0/0".</summary>
    public IReadOnlyList<string> RelatedKaeks { get; init; } = Array.Empty<string>();

    /// <summary>The footer's ΗΜΕΡΟΜΗΝΙΑ ΕΚΤΥΠΩΣΗΣ.</summary>
    public DateOnly? PrintedDate { get; init; }

    public decimal? InitialAreaSqm => AreaHistory.FirstOrDefault(a => a.Kind == AreaChangeKind.Initial)?.AreaSqm;
    public decimal? InitialTitleAreaSqm => AreaHistory.FirstOrDefault(a => a.Kind == AreaChangeKind.Initial)?.TitleAreaSqm;

    /// <summary>The newest later registration that is a sale or an auction: the one whose summary has the price (§2.4).</summary>
    public ExtractEntry? LastSale => Entries
        .Where(e => e.Section == ExtractSection.Later && e.IsSale && e.RegNo is not null && e.RegYear is not null)
        .OrderByDescending(e => e.RegDate ?? e.DeedDate).ThenByDescending(e => e.RegYear).ThenByDescending(e => long.TryParse(e.RegNo, out var n) ? n : 0)
        .FirstOrDefault();

    /// <summary>
    /// Who holds the ownership by the extract's history (brief Fixes §2.3): the initial holders, then each correction (minus the
    /// Removed, plus the Added), then later transfers in date order (minus the previous owner, plus the new one). The record
    /// page's "Τρέχοντες Κύριοι" wins for who owns; this gives their full details and is the fallback when that list is empty.
    /// </summary>
    public IReadOnlyList<ExtractPerson> CurrentHolders()
    {
        var holders = new List<ExtractPerson>();
        static bool Ownership(ExtractEntry e) => e.RightText is null || CadastreText.Norm(e.RightText).Contains(CadastreText.Norm("ΚΥΡΙΟΤΗΤΑ"), StringComparison.Ordinal)
            || CadastreText.Norm(e.RightText).Contains(CadastreText.Norm("ΠΛΗΡΗΣ"), StringComparison.Ordinal);
        void Remove(ExtractPerson p) => holders.RemoveAll(h => DescriptiveExtractPdf.SamePerson(h, p));
        void Add(ExtractPerson p)
        {
            Remove(p);
            holders.Add(p);
        }

        foreach (var e in Entries.Where(e => e.Section == ExtractSection.Initial && Ownership(e)))
        {
            foreach (var p in e.Persons.Where(p => p.Role == PartyRole.Other)) Add(p);
        }

        foreach (var e in Entries.Where(e => e.Section == ExtractSection.Correction))
        {
            foreach (var p in e.Persons.Where(p => p.Role == PartyRole.Removed)) Remove(p);
            foreach (var p in e.Persons.Where(p => p.Role == PartyRole.Added)) Add(p);
        }

        foreach (var e in Entries.Where(e => e.Section == ExtractSection.Later && Ownership(e)).OrderBy(e => e.RegDate ?? e.DeedDate ?? DateOnly.MinValue))
        {
            foreach (var p in e.Persons.Where(p => p.Role == PartyRole.Transferor)) Remove(p);
            foreach (var p in e.Persons.Where(p => p.Role == PartyRole.Acquirer)) Add(p);
        }

        return holders;
    }
}

/// <summary>
/// Reads a descriptive extract by the position of its text (brief Fixes §2, checked on Alon's real extract of 2026-11-26): the
/// page header and footer, the property (kind, areas, the address table, ΠΕΡΙΓΡΑΦΗ / ΠΑΡΑΤΗΡΗΣΕΙΣ, ΑΡΜΟΔΙΟΤΗΤΑ), ΠΑΡΑΠΟΜΠΕΣ,
/// ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ, then the registrations: ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ, ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ, ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ (with its
/// ΕΓΓΡΑΠΤΕΕΣ ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ), ΔΟΥΛΕΙΕΣ and other burdens. A registration's number, date and office are printed in a left
/// column under "Αριθμός & Ημ/νία Καταχώρισης"; everything else to the right of it.
/// </summary>
public static partial class DescriptiveExtractPdf
{
    private static readonly string Header = CadastreText.Norm("ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ");
    private static readonly string Watermark = CadastreText.Norm("ΕΝΗΜΕΡΩΤΙΚΟ ΥΛΙΚΟ");

    private enum Part { Preamble, Property, References, AreaHistory, Initial, Correction, Later, Procedural, Servitude, Other }

    private static readonly string[] PropertyKinds =
    {
        "ΓΕΩΤΕΜΑΧΙΟ", "ΟΡΙΖΟΝΤΙΟΣ ΙΔΙΟΚΤΗΣΙΑ", "ΚΑΘΕΤΗ ΙΔΙΟΚΤΗΣΙΑ", "ΑΥΤΟΤΕΛΗΣ ΔΙΗΡΗΜΕΝΗ ΙΔΙΟΚΤΗΣΙΑ", "ΔΙΗΡΗΜΕΝΗ ΙΔΙΟΚΤΗΣΙΑ", "ΕΙΔΙΚΗ ΙΔΙΟΚΤΗΣΙΑ",
    };

    // The sections, as whole lines. ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ is a section only after ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ (in ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ the
    // same words head a row of areas).
    private static readonly (string[] Headings, Part Part)[] Sections =
    {
        (new[] { "ΠΑΡΑΠΟΜΠΕΣ" }, Part.References),
        (new[] { "ΔΙΟΡΘΩΣΕΙΣ/ΑΛΛΑΓΕΣ", "ΑΝΑΜΟΡΦΩΣΕΙΣ/ΑΛΛΑΓΕΣ", "ΑΝΑΜΟΡΦΩΣΕΙΣ", "ΔΙΟΡΘΩΣΕΙΣ ΚΑΙ ΑΛΛΑΓΕΣ", "ΑΛΛΑΓΕΣ" }, Part.AreaHistory),
        (new[] { "ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ" }, Part.Initial),
        (new[] { "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ", "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΩΝ ΕΓΓΡΑΦΩΝ", "ΔΙΟΡΘΩΣΗ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ" }, Part.Correction),
        (new[] { "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ" }, Part.Later),
        (new[] { "ΕΓΓΡΑΠΤΕΕΣ ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ", "ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ" }, Part.Procedural),
        (new[] { "ΔΟΥΛΕΙΕΣ" }, Part.Servitude),
        (new[] { "ΒΑΡΗ", "ΛΟΙΠΑ ΒΑΡΗ", "ΕΜΠΡΑΓΜΑΤΕΣ ΑΣΦΑΛΕΙΕΣ", "ΥΠΟΘΗΚΕΣ", "ΠΡΟΣΗΜΕΙΩΣΕΙΣ", "ΚΑΤΑΣΧΕΣΕΙΣ", "ΣΗΜΕΙΩΣΕΙΣ" }, Part.Other),
    };

    // The rows of ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ.
    private static readonly (string[] Headings, string Kind)[] AreaRows =
    {
        (new[] { "ΑΡΧΙΚΗ ΕΓΓΡΑΦΗ", "ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ" }, AreaChangeKind.Initial),
        (new[] { "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ", "ΔΙΟΡΘΩΣΗ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ", "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΩΝ ΕΓΓΡΑΦΩΝ" }, AreaChangeKind.Correction),
        (new[] { "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΑΛΛΑΓΕΣ", "ΜΕΤΑΓΕΝΕΣΤΕΡΗ ΑΛΛΑΓΗ", "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ" }, AreaChangeKind.Later),
    };

    // A right's heading starts an entry ("ΚΥΡΙΟΤΗΤΑ" over each registration of ownership).
    private static readonly string[] RightHeadings =
    {
        "ΚΥΡΙΟΤΗΤΑ", "ΨΙΛΗ ΚΥΡΙΟΤΗΤΑ", "ΕΠΙΚΑΡΠΙΑ", "ΔΟΥΛΕΙΑ", "ΠΡΑΓΜΑΤΙΚΗ ΔΟΥΛΕΙΑ", "ΠΡΟΣΩΠΙΚΗ ΔΟΥΛΕΙΑ", "ΟΙΚΗΣΗ", "ΥΠΟΘΗΚΗ", "ΠΡΟΣΗΜΕΙΩΣΗ",
        "ΠΡΟΣΗΜΕΙΩΣΗ ΥΠΟΘΗΚΗΣ", "ΚΑΤΑΣΧΕΣΗ", "ΑΝΑΓΚΑΣΤΙΚΗ ΚΑΤΑΣΧΕΣΗ", "ΣΥΝΤΗΡΗΤΙΚΗ ΚΑΤΑΣΧΕΣΗ", "ΔΙΕΚΔΙΚΗΣΗ", "ΑΓΩΓΗ",
    };

    // ---- labels ---------------------------------------------------------------------------------------------------------

    private const string LTitleArea = "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ";
    private const string LArea = "ΕΜΒΑΔΟΝ";
    private static readonly string[] RemarksLabels = { "ΠΑΡΑΤΗΡΗΣΕΙΣ", "ΠΕΡΙΓΡΑΦΗ" };
    private const string LOffice = "ΑΡΜΟΔΙΟΤΗΤΑ";
    private static readonly string[] AddressHeads = { "ΔΙΕΥΘΥΝΣΗ", "ΘΕΣΗ", "ΤΚ", "Τ.Κ.", "ΔΗΜΟΣ/ΚΟΙΝΟΤΗΤΑ", "ΔΗΜΟΤΙΚΗ ΚΟΙΝΟΤΗΤΑ", "ΔΗΜΟΣ", "ΚΟΙΝΟΤΗΤΑ" };
    private static readonly string[] PropertyLabels =
        new[] { LTitleArea, LArea, LOffice, "ΙΣΤΟΡΙΚΗ ΑΡΜΟΔΙΟΤΗΤΑ", "ΟΡΟΦΟΣ", "ΠΟΣΟΣΤΟ ΣΥΝΙΔΙΟΚΤΗΣΙΑΣ" }.Concat(RemarksLabels).Concat(AddressHeads).ToArray();

    private static readonly string[] RegLabels = { "Αριθμός & Ημ/νία Καταχώρισης", "Αρ. & Ημ/νία Καταχώρισης", "Αριθμός και Ημ/νία Καταχώρισης", "Αριθμός Καταχώρισης" };
    private const string LActs = "Πράξη/εις";
    private const string LDocument = "Έγγραφο";
    private const string LRemarks = "Παρατηρήσεις";
    private const string LResult = "Αποτέλεσμα Απόφασης";
    private const string LCause = "Αιτία/-ες Κτήσης";
    private const string LChange = "ΜΕΤΑΒΟΛΗ";
    private const string LConcerns = "ΑΦΟΡΑ";

    /// <summary>The entry's own labels; a person block ends at any of the first six.</summary>
    private static readonly string[] EntryLevel = { LActs, "Πράξεις", LDocument, LRemarks, LResult, LCause, "Αιτία Κτήσης", "Αιτίες Κτήσης" };
    private static readonly string[] EntryLabels = EntryLevel.Concat(new[]
    {
        "Συντάκτης", "Εκδούσα Αρχή", "Τίμημα", "Αξία Συναλλαγής", "Αντικειμενική Αξία", LChange, LTitleArea, LArea,
    }).ToArray();

    private const string LPersonName = "Ονοματεπώνυμο Φυσικού Προσώπου";
    private const string LFather = "Ονοματεπώνυμο Πατέρα";
    private const string LMother = "Ονοματεπώνυμο Μητέρας";
    private const string LEntityName = "Επωνυμία Νομικού Προσώπου";
    private static readonly string[] PersonLabels =
    {
        LPersonName, LFather, LMother, "Ημερομηνία & Τόπος Γέννησης", "Ημ/νία & Τόπος Γέννησης", "Ημερομηνία Γέννησης", "Α.Φ.Μ.", "ΑΦΜ", "Διεύθυνση",
        "Α.Δ.Τ.", "ΑΔΤ", LEntityName, "Επωνυμία", "Έδρα", "Νομική Μορφή", "Είδος Νομικού Προσώπου", "Ονοματεπώνυμο",
        "Πράξη Σύστασης & Ημ/νία Δημοσίευσης",
    };

    // The role headings of a registration's persons: "ΝΕΟΣ ΚΥΡΙΟΣ (ΠΟΣΟΣΤΟ: 100/100)" ...
    private static readonly (string Heading, string Role)[] RoleHeadings =
    {
        ("ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ/ΑΦΑΙΡΟΥΜΕΝΟ", PartyRole.Removed), ("ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ/ΠΡΟΣΤΙΘΕΜΕΝΟ", PartyRole.Added),
        ("ΑΦΑΙΡΟΥΜΕΝΟ", PartyRole.Removed), ("ΠΡΟΣΤΙΘΕΜΕΝΟ", PartyRole.Added),
        ("ΕΝΑΓΩΝ/ΑΙΤΩΝ/ΑΝΑΚΟΠΤΩΝ/ΠΡΟΣΦΕΥΓΩΝ", PartyRole.Applicant), ("ΕΝΑΓΩΝ/ΑΙΤΩΝ", PartyRole.Applicant), ("ΑΙΤΩΝ", PartyRole.Applicant),
        ("ΕΝΑΓΩΝ", PartyRole.Applicant),
        ("ΠΡΟΗΝ ΚΥΡΙΟΣ", PartyRole.Transferor), ("ΠΡΟΗΝ ΔΙΚΑΙΟΥΧΟΣ", PartyRole.Transferor), ("ΠΡΟΗΝ ΕΠΙΚΑΡΠΩΤΗΣ", PartyRole.Transferor),
        ("ΝΕΟΣ ΚΥΡΙΟΣ", PartyRole.Acquirer), ("ΝΕΟΣ ΔΙΚΑΙΟΥΧΟΣ", PartyRole.Acquirer), ("ΝΕΟΣ ΕΠΙΚΑΡΠΩΤΗΣ", PartyRole.Acquirer),
        ("ΑΡΧΙΚΟΣ ΚΥΡΙΟΣ", PartyRole.Other), ("ΚΥΡΙΟΣ", PartyRole.Other), ("ΚΥΡΙΟΙ", PartyRole.Other), ("ΣΥΓΚΥΡΙΟΣ", PartyRole.Other),
        ("ΨΙΛΟΚΥΡΙΟΣ", PartyRole.Other), ("ΔΙΚΑΙΟΥΧΟΣ", PartyRole.Other), ("ΕΠΙΚΑΡΠΩΤΗΣ", PartyRole.Other), ("ΥΠΟΧΡΕΟΣ", PartyRole.Other),
        ("ΔΑΝΕΙΣΤΗΣ", PartyRole.Other), ("ΟΦΕΙΛΕΤΗΣ", PartyRole.Other), ("ΕΝΑΓΟΜΕΝΟΣ", PartyRole.Other), ("ΚΑΘ' ΟΥ", PartyRole.Other),
    };

    // "ΑΙΤΩΝ ΟΝΟΜΑ ΕΠΩΝΥΜΟ" above an applicant's block: a summary line, never the document's issuer.
    private static readonly string[] RoleWords = { "ΑΙΤΩΝ", "ΕΝΑΓΩΝ", "ΑΝΑΚΟΠΤΩΝ", "ΠΡΟΣΦΕΥΓΩΝ", "ΕΝΑΓΟΜΕΝΟΣ", "ΚΥΡΙΟΣ", "ΔΙΚΑΙΟΥΧΟΣ" };

    private static readonly string[] Statuses = { "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", "ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ" };
    private static readonly string[] MadeFinal = { "ΤΡΟΠΗ ΣΕ ΟΡΙΣΤΙΚΗ", "ΕΤΡΑΠΗ ΣΕ ΟΡΙΣΤΙΚΗ" };

    /// <summary>Reads the PDF; a file that can't be opened counts as unreadable (NeedsOcr), like a scan.</summary>
    public static DescriptiveExtractData Read(byte[] pdf) => PdfLayout.TryReadSegments(pdf) is { } s ? Parse(s) : DescriptiveExtractData.Unreadable;

    /// <summary>Parses the extract's segments (<see cref="PdfLayout.ReadSegments"/>, or made by hand in tests).</summary>
    public static DescriptiveExtractData Parse(IReadOnlyList<PdfTextLine> all)
    {
        var segs = all.Where(s => CadastreText.Norm(s.Text) != Watermark && s.Text.Trim().Length > 0).ToList();
        if (!segs.Any(s => CadastreText.Norm(s.Text).Contains(Header, StringComparison.Ordinal))) return DescriptiveExtractData.Unreadable;

        // The page header (the office, then "ΚΑΕΚ" with the code under it), repeated on every page, and the footer.
        var (kaek, kaekSeg) = KaekOf(segs);
        var office = segs.Select(s => CadastreText.AfterLabel(s.Text, "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ")).FirstOrDefault(v => v is { Length: > 0 });
        if (office is not null && PdfLayout.Find(office, "ΚΑΕΚ") is { } k) office = CadastreText.Clean(office[..k.Start]);
        DateOnly? printed = null;
        var body = new List<PdfTextLine>();
        foreach (var s in segs)
        {
            if (kaekSeg is not null && s.Y >= kaekSeg.Y - 1) continue; // the header of each page
            if (PageFooter().IsMatch(CadastreText.Clean(s.Text))) continue;
            if (PdfLayout.StartsWith(s.Text, "ΗΜΕΡΟΜΗΝΙΑ ΕΚΤΥΠΩΣΗΣ") is int pe)
            {
                printed ??= PdfLayout.FirstDate(s.Text[pe..]);
                continue;
            }

            body.Add(s);
        }

        var lines = PdfLayout.Lines(body);

        // The parts, in their order on the pages.
        var parts = new List<(Part Part, int At)>();
        foreach (var (line, i) in lines.Select((l, i) => (l, i)))
        {
            var current = parts.Count > 0 ? parts[^1].Part : Part.Preamble;
            if (current == Part.Preamble && PdfLayout.IsExactly(line.Text, PropertyKinds))
            {
                parts.Add((Part.Property, i));
                continue;
            }

            foreach (var (headings, part) in Sections)
            {
                if (!PdfLayout.IsExactly(Marker().Replace(line.Text, ""), headings)) continue;
                if (part == Part.Correction && current is Part.AreaHistory or Part.Preamble or Part.Property or Part.References) break;
                if (part == Part.AreaHistory && current is Part.AreaHistory) break;
                parts.Add((part, i));
                break;
            }
        }

        List<LayoutLine> Range(int p) => lines.GetRange(parts[p].At + 1, (p + 1 < parts.Count ? parts[p + 1].At : lines.Count) - parts[p].At - 1);

        string? kind = null, addressText = null, remarks = null, ot = null;
        decimal? titleArea = null, measured = null;
        var related = new List<string>();
        var areaHistory = new List<AreaChange>();
        var entries = new List<ExtractEntry>();
        for (var p = 0; p < parts.Count; p++)
        {
            var range = Range(p);
            switch (parts[p].Part)
            {
                case Part.Property:
                    kind = PropertyKinds.First(k => PdfLayout.IsExactly(lines[parts[p].At].Text, k));
                    (titleArea, measured, addressText, remarks, var propertyOffice) = Property(range);
                    office = propertyOffice ?? office;
                    ot = OtOf(remarks);
                    break;
                case Part.References:
                    foreach (var l in range)
                    {
                        foreach (Match m in AnyKaek().Matches(l.Text))
                        {
                            var r = KaekValue(m.Value);
                            if (r is not null && r.Split('/')[0] != kaek?.Split('/')[0] && !related.Contains(r)) related.Add(r);
                        }
                    }

                    break;
                case Part.AreaHistory:
                    areaHistory.AddRange(AreaRowsOf(range));
                    break;
                default:
                    entries.AddRange(EntriesOf(range, parts[p].Part));
                    break;
            }
        }

        // The measured area: the property's, else the newest change's.
        measured ??= areaHistory.LastOrDefault(a => a.AreaSqm is not null)?.AreaSqm;

        // Not the layout we know (the heading alone is no proof): treated like a scan - stored, NeedsOcr - and the run falls
        // back to the summaries.
        if (kaek is null && kind is null && entries.Count == 0) return DescriptiveExtractData.Unreadable;

        return new DescriptiveExtractData(true, kaek, kind, titleArea, measured, CadastreText.Cap(addressText, 300), CadastreText.Cap(remarks, 1000),
            CadastreText.Cap(ot, 30), CadastreText.Cap(office, 200), entries)
        {
            AreaHistory = areaHistory,
            RelatedKaeks = related.Take(150).ToList(),
            PrintedDate = printed,
        };
    }

    /// <summary>The KAEK: "ΚΑΕΚ" with the code on the line under it (as printed), or on the same line ("ΚΑΕΚ 99 000 ... / 0 / 0").</summary>
    private static (string? Kaek, PdfTextLine? Segment) KaekOf(IReadOnlyList<PdfTextLine> segs)
    {
        foreach (var label in segs.Where(s => s.Page == segs[0].Page && PdfLayout.Find(s.Text, "ΚΑΕΚ") is not null))
        {
            var below = segs.Where(s => s.Page == label.Page && s.Y < label.Y && label.Y - s.Y <= 30 && KaekValue(s.Text) is not null)
                .OrderByDescending(s => s.Y).FirstOrDefault();
            if (below is not null && PdfLayout.Find(label.Text, "ΚΑΕΚ") is { } at && CadastreText.Clean(label.Text[at.End..]).Trim(':', ' ').Length == 0)
            {
                return (KaekValue(below.Text), below);
            }
        }

        return (PdfText.KaekOf(PdfLayout.Lines(segs).Select(l => l.Text)), null);
    }

    /// <summary>"99 000 00 00 201 / 0 / 0" or "990000000201/0/0" as "990000000201/0/0"; 12 digits alone as themselves.</summary>
    private static string? KaekValue(string text)
    {
        var m = WholeKaek().Match(text.Trim());
        if (!m.Success) return null;
        var digits = new string(m.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 12) return null;
        return m.Groups[2].Success ? $"{digits}/{int.Parse(m.Groups[2].Value)}/{int.Parse(m.Groups[3].Value)}" : digits;
    }

    // ---- the property ---------------------------------------------------------------------------------------------------

    private static (decimal? TitleArea, decimal? Measured, string? Address, string? Remarks, string? Office) Property(List<LayoutLine> lines)
    {
        // The address table: a line of headers (ΔΙΕΥΘΥΝΣΗ, ΘΕΣΗ, TK, ΔΗΜΟΣ/ΚΟΙΝΟΤΗΤΑ), its values on the line under it - each value
        // under the header nearest by x. An empty column is simply missing.
        var address = new Dictionary<string, string>();
        var used = new HashSet<LayoutLine>();
        for (var i = 0; i < lines.Count; i++)
        {
            var heads = lines[i].Segments.Select(s => (Seg: s, Head: AddressHeads.FirstOrDefault(h => PdfLayout.IsExactly(s.Text, h)))).ToList();
            if (heads.Count < 2 || heads.Any(h => h.Head is null)) continue;
            used.Add(lines[i]);
            var next = i + 1 < lines.Count ? lines[i + 1] : null;
            if (next is null || next.Page != lines[i].Page || lines[i].Y - next.Y > 20
                || PdfLayout.LabelsAt(next.Text, PropertyLabels, next.Starts).Count > 0) continue;
            used.Add(next);
            foreach (var v in next.Segments)
            {
                var head = heads.OrderBy(h => Math.Abs(h.Seg.X - v.X)).First().Head!;
                address[Norm(head)] = address.TryGetValue(Norm(head), out var was) ? was + " " + v.Text : v.Text;
            }
        }

        var rest = lines.Where(l => !used.Contains(l)).ToList();
        var fields = LayoutFields.Read(rest, PropertyLabels, RemarksLabels, IsStructural);
        string? A(params string[] heads) => heads.Select(h => address.GetValueOrDefault(Norm(h)) ?? fields.Get(h)).FirstOrDefault(v => v is { Length: > 0 });
        var text = string.Join(", ", new[] { A("ΔΙΕΥΘΥΝΣΗ"), A("ΘΕΣΗ"), A("ΤΚ", "Τ.Κ."), A("ΔΗΜΟΣ/ΚΟΙΝΟΤΗΤΑ", "ΔΗΜΟΤΙΚΗ ΚΟΙΝΟΤΗΤΑ", "ΔΗΜΟΣ", "ΚΟΙΝΟΤΗΤΑ") }
            .Where(s => s is { Length: > 0 }));

        // ΑΡΜΟΔΙΟΤΗΤΑ ΚΓ ΔΟΚΙΜΩΝ ΑΠΟ: 01/02/2020 - the office in charge now (ΙΣΤΟΡΙΚΗ ΑΡΜΟΔΙΟΤΗΤΑ: the ones before).
        var office = fields.Get(LOffice);
        if (office is not null && PdfLayout.Find(office, "ΑΠΟ") is { } from) office = CadastreText.Clean(office[..from.Start]);

        var remarks = string.Join(" ", fields.All(RemarksLabels)).Trim();
        return (CadastreText.Number(PdfText.FirstNumber(fields.Get(LTitleArea))), CadastreText.Number(PdfText.FirstNumber(fields.Get(LArea))),
            text.Length > 0 ? text : null, remarks.Length > 0 ? remarks : null, office is { Length: > 0 } ? office : null);
    }

    private static string Norm(string s) => PdfLayout.Key(s);

    /// <summary>"Ο.Τ. 18" (also "ΟΤ 18", "Ο.Τ.: 18Α") in the remarks: the number of the town block.</summary>
    public static string? OtOf(string? remarks) => remarks is not null && OtPattern().Match(remarks) is { Success: true } m ? m.Groups[1].Value : null;

    // ---- ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ ----------------------------------------------------------------------------------------------

    private static IEnumerable<AreaChange> AreaRowsOf(List<LayoutLine> lines)
    {
        var starts = new List<(int At, string Kind)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var row = AreaRows.FirstOrDefault(r => PdfLayout.IsExactly(lines[i].Text, r.Headings));
            if (row.Headings is not null) starts.Add((i, row.Kind));
        }

        if (starts.Count == 0 && lines.Count > 0) starts.Add((-1, AreaChangeKind.Later)); // rows without a heading
        for (var r = 0; r < starts.Count; r++)
        {
            var from = starts[r].At + 1;
            var to = r + 1 < starts.Count ? starts[r + 1].At : lines.Count;
            var block = lines.GetRange(from, to - from);
            var e = Entry(block.SelectMany(l => l.Segments).ToList(), ExtractSection.Other, out var fields);
            var title = CadastreText.Number(PdfText.FirstNumber(fields.Get(LTitleArea)));
            var area = CadastreText.Number(PdfText.FirstNumber(fields.Get(LArea)));
            if (title is null && area is null && e.RegNo is null) continue;
            yield return new AreaChange(starts[r].Kind, title, area, e.RegNo, e.RegDate, e.Office, e.RegStatusText, e.FinalDate,
                e.ActText, e.DocumentText, e.IssuerText, e.RemarksText);
        }
    }

    // ---- the registrations ----------------------------------------------------------------------------------------------

    private static string SectionOf(Part part) => part switch
    {
        Part.Initial => ExtractSection.Initial,
        Part.Correction => ExtractSection.Correction,
        Part.Later => ExtractSection.Later,
        Part.Procedural => ExtractSection.Procedural,
        Part.Servitude => ExtractSection.Servitude,
        _ => ExtractSection.Other,
    };

    /// <summary>A line that opens a registration: a right's heading, "ΜΕΤΑΒΟΛΗ :", "... ΑΦΟΡΑ: ...", "ΑΠΟΦΑΣΗ - ...".</summary>
    private static bool IsOpener(LayoutLine l) =>
        IsRightHeading(l) || PdfLayout.StartsWith(l.Text, LChange) is not null || IsConcerns(l) || IsDecisionHeading(l);

    private static bool IsRightHeading(LayoutLine l) => PdfLayout.IsExactly(Marker().Replace(l.Text, ""), RightHeadings);

    private static bool IsConcerns(LayoutLine l) => PdfLayout.FindAll(l.Text, LConcerns).Any(at => l.Text[at.End..].TrimStart().StartsWith(':'));

    private static bool IsDecisionHeading(LayoutLine l) => PdfLayout.StartsWith(l.Text, "ΑΠΟΦΑΣΗ -") is not null;

    private static bool IsStructural(LayoutLine l) =>
        IsOpener(l) || RoleOf(l.Text) is not null || PdfLayout.IsExactly(l.Text, PropertyKinds) || Sections.Any(s => PdfLayout.IsExactly(l.Text, s.Headings))
        || AreaRows.Any(r => PdfLayout.IsExactly(l.Text, r.Headings)) || RegLabels.Any(r => PdfLayout.StartsWith(l.Text, r) is not null);

    /// <summary>The registrations of one section: each starts at an opener (or, without one, at its registration's label).</summary>
    private static IEnumerable<ExtractEntry> EntriesOf(List<LayoutLine> lines, Part part)
    {
        var groups = new List<List<LayoutLine>>();
        var current = new List<LayoutLine>();
        bool HasBody(List<LayoutLine> g) => g.Any(l => RegLabels.Any(r => PdfLayout.Find(l.Text, r) is not null) || RoleOf(l.Text) is not null
                                                     || PdfLayout.LabelsAt(l.Text, EntryLevel, l.Starts).Count > 0);

        // The section's preamble (ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ: the law's text, ΗΜΕΡΟΜΗΝΙΑ ΔΗΜΟΣΙΕΥΣΗΣ, ΠΡΟΘΕΣΜΙΑ ΔΙΟΡΘΩΣΗΣ) up to the first entry.
        var first = lines.FindIndex(l => IsOpener(l) || RoleOf(l.Text) is not null || RegLabels.Any(r => PdfLayout.Find(l.Text, r) is not null));
        if (first < 0) first = lines.Count;
        DateOnly? published = null;
        foreach (var l in lines.Take(first))
        {
            if (PdfLayout.StartsWith(l.Text, "ΗΜΕΡΟΜΗΝΙΑ ΔΗΜΟΣΙΕΥΣΗΣ") is int pe) published ??= PdfLayout.FirstDate(l.Text[pe..]);
        }

        foreach (var l in lines.Skip(first))
        {
            var reg = RegLabels.Any(r => PdfLayout.Find(l.Text, r) is not null);
            if ((IsOpener(l) && HasBody(current)) || (reg && current.Any(c => RegLabels.Any(r => PdfLayout.Find(c.Text, r) is not null))))
            {
                // Without an opener, the right written just above the registration goes with it.
                var carried = new List<LayoutLine>();
                if (!IsOpener(l))
                {
                    while (current.Count > 0 && IsRightLine(current[^1])) { carried.Insert(0, current[^1]); current.RemoveAt(current.Count - 1); }
                }

                groups.Add(current);
                current = carried;
            }

            current.Add(l);
        }

        groups.Add(current);
        var section = SectionOf(part);
        foreach (var g in groups.Where(HasBody))
        {
            var e = Entry(g.SelectMany(l => l.Segments).ToList(), section, out _);
            // A transfer of ownership under the procedural acts' heading is a later registration all the same.
            if (e.Section == ExtractSection.Procedural && e.Persons.Any(p => p.Role is PartyRole.Acquirer or PartyRole.Transferor)) e = e with { Section = ExtractSection.Later };
            // The initial registrations date from their publication (ΗΜΕΡΟΜΗΝΙΑ ΔΗΜΟΣΙΕΥΣΗΣ); they carry no number of their own.
            if (part == Part.Initial && e.RegDate is null && published is not null) e = e with { RegDate = published };
            yield return e;
        }
    }

    /// <summary>A short line of words naming a right ("ΠΛΗΡΗΣ", "ΨΙΛΗ"): no digits, no label, not a role or a status.</summary>
    private static bool IsRightLine(LayoutLine l)
    {
        var t = CadastreText.Clean(l.Text);
        return t.Length is > 0 and <= 60 && !t.Any(char.IsDigit) && t.Split(' ').Length <= 5 && !t.Contains(':')
               && PdfLayout.LabelsAt(t, PersonLabels.Concat(EntryLabels).ToArray()).Count == 0 && RoleOf(t) is null
               && !Statuses.Concat(MadeFinal).Any(s => PdfLayout.Find(t, s) is not null) && !PdfLayout.IsExactly(t, "ΠΟΣΟΣΤΟ");
    }

    /// <summary>One registration, from its segments.</summary>
    private static ExtractEntry Entry(List<PdfTextLine> segs, string section, out List<LayoutField> fields)
    {
        var rest = segs.ToList();
        string? regNo = null, office = null, status = null;
        DateOnly? regDate = null, final = null;

        // 1. The registration: "Αριθμός & Ημ/νία Καταχώρισης" with its number and date on the same segment, or (as printed)
        //    under it in its column: "77 03/03/2021" or "77-3/3/2021", then the office, "ΚΓ ΔΟΚΙΜΩΝ".
        var regSeg = rest.FirstOrDefault(s => RegLabels.Any(r => PdfLayout.StartsWith(s.Text, r) is not null));
        if (regSeg is not null)
        {
            rest.Remove(regSeg);
            var end = RegLabels.Select(r => PdfLayout.StartsWith(regSeg.Text, r)).First(e => e is not null)!.Value;
            var inline = PdfLayout.Value(regSeg.Text[end..]);
            if (inline.Length > 0 && RegValue().Match(inline) is { Success: true } rm)
            {
                (regNo, regDate) = (rm.Groups[1].Value.Replace(".", ""), CadastreText.Date(rm.Groups[2].Value));
                var tail = rm.Groups[3].Value;
                (tail, status) = Cut(tail, Statuses);
                (tail, var finalText) = Cut(tail, MadeFinal);
                if (finalText is not null) final = PdfLayout.FirstDate(tail);
                tail = DateOut().Replace(tail, finalText is null ? "$0" : "");
                office = CadastreText.Clean(tail.Trim(',', '-', ' ')) is { Length: > 0 } o ? o : null;
            }
            else
            {
                var column = rest.Where(s => s.Page == regSeg.Page && s.Y < regSeg.Y - 1 && regSeg.Y - s.Y <= 32 && s.X < regSeg.X + 100).ToList();
                var rows = PdfLayout.Lines(column);
                if (rows.Count > 0 && NumberAndDate().Match(rows[0].Text) is { Success: true } nd)
                {
                    (regNo, regDate) = (nd.Groups[1].Value.Replace(".", ""), CadastreText.Date(nd.Groups[2].Value));
                    foreach (var s in rows[0].Segments) rest.Remove(s);
                    var after = CadastreText.Clean(nd.Groups[3].Value);
                    if (after.Length > 0) office = after;
                    else if (rows.Count > 1 && !rows[1].Text.Any(char.IsDigit) && PdfLayout.LabelsAt(rows[1].Text, EntryLabels).Count == 0)
                    {
                        office = CadastreText.Clean(rows[1].Text);
                        foreach (var s in rows[1].Segments) rest.Remove(s);
                    }
                }
            }
        }

        // 2. The status ("ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ") and when it was made final ("ΤΡΟΠΗ ΣΕ ΟΡΙΣΤΙΚΗ ΤΗΝ 1/2/2003", the date maybe a
        //    line lower).
        for (var i = 0; i < rest.Count; i++)
        {
            var s = rest[i];
            var (text, st) = Cut(s.Text, Statuses);
            status ??= st;
            (text, var made) = Cut(text, MadeFinal);
            if (made is not null)
            {
                text = Regex.Replace(text, @"^\s*(ΤΗΝ|την)\b", "");
                var date = PdfLayout.DateToken().Match(text);
                if (date.Success)
                {
                    final ??= CadastreText.Date(date.Value);
                    text = text.Remove(date.Index, date.Length);
                }
                else
                {
                    var under = rest.Where(u => u.Page == s.Page && u.Y < s.Y && s.Y - u.Y <= 14 && Math.Abs(u.X - s.X) <= 6 && PdfText.IsDate(u.Text))
                        .OrderByDescending(u => u.Y).FirstOrDefault();
                    if (under is not null)
                    {
                        final ??= CadastreText.Date(under.Text);
                        var gone = rest.IndexOf(under);
                        rest.RemoveAt(gone);
                        if (gone < i) i--;
                    }
                }

                text = Regex.Replace(text, @"^\s*(ΤΗΝ|την)\b", "");
            }

            if (st is null && made is null) continue;
            text = CadastreText.Clean(text);
            if (text.Length == 0) rest.RemoveAt(i--);
            else rest[i] = s with { Text = text };
        }

        // 3. What is left, line by line: the heading lines, the entry's labelled lines and the persons' blocks.
        var lines = PdfLayout.Lines(rest);
        var roleAt = lines.Select((l, i) => (l, i)).Where(x => RoleOf(x.l.Text) is not null).Select(x => x.i).ToList();
        var firstContent = lines.FindIndex(l => RoleOf(l.Text) is not null || PdfLayout.LabelsAt(l.Text, EntryLabels.Where(x => x != LChange).ToArray(), l.Starts).Count > 0);
        if (firstContent < 0) firstContent = lines.Count;
        var head = lines.Take(firstContent).ToList();

        var rightHeading = head.FirstOrDefault(IsRightHeading);
        var rightWords = head.Where(l => l != rightHeading && IsRightLine(l) && !IsOpener(l)).Select(l => CadastreText.Clean(l.Text)).ToList();
        var right = string.Join(" ", new[] { rightHeading is null ? null : CadastreText.Clean(Marker().Replace(rightHeading.Text, "")) }.Concat(rightWords).Where(s => s is { Length: > 0 }));
        var heading = head.Where(l => !IsRightHeading(l) && (IsOpener(l))).Select(l => CadastreText.Clean(l.Text)).FirstOrDefault();

        // The persons' blocks: from a role heading to the next one, or to the entry's own labels (Παρατηρήσεις, Αιτία Κτήσης ...).
        var inBlock = new HashSet<LayoutLine>();
        var persons = new List<ExtractPerson>();
        foreach (var at in roleAt)
        {
            var block = new List<LayoutLine>();
            for (var j = at + 1; j < lines.Count && RoleOf(lines[j].Text) is null; j++)
            {
                if (PdfLayout.LabelsAt(lines[j].Text, EntryLevel, lines[j].Starts) is { Count: > 0 } lab
                    && PdfLayout.LabelsAt(lines[j].Text, PersonLabels, lines[j].Starts) is var pl && (pl.Count == 0 || Norm(pl[0].Label).Length < Norm(lab[0].Label).Length))
                {
                    break;
                }

                block.Add(lines[j]);
            }

            inBlock.Add(lines[at]);
            foreach (var l in block) inBlock.Add(l);
            if (Person(lines[at].Text, block) is { } p) persons.Add(p);
        }

        var main = lines.Skip(firstContent).Where(l => !inBlock.Contains(l)).ToList();
        var used = new HashSet<LayoutLine>();
        fields = LayoutFields.Read(main, EntryLabels, new[] { LRemarks, LDocument, LActs }, l => IsStructural(l), used);
        var f = fields;
        string? F(params string[] labels) => f.Get(labels);

        var acts = F(LActs, "Πράξεις");
        var document = F(LDocument);
        var issuer = F("Συντάκτης", "Εκδούσα Αρχή");
        var docLine = fields.FirstOrDefault(x => Norm(x.Label) == Norm(LDocument))?.Line;
        bool Plain(LayoutLine l) => !used.Contains(l) && PdfLayout.LabelsAt(l.Text, EntryLabels, l.Starts).Count == 0 && !IsStructural(l)
                                    && !RoleWords.Any(w => PdfLayout.StartsWith(l.Text, w) is not null) && !PdfLayout.IsExactly(l.Text, "ΠΟΣΟΣΤΟ");
        if (docLine is not null)
        {
            // The notary or authority: the first plain line under the document.
            issuer ??= main.Skip(main.IndexOf(docLine) + 1).TakeWhile(l => PdfLayout.LabelsAt(l.Text, EntryLevel, l.Starts).Count == 0 || l == docLine)
                .Where(Plain).Select(l => CadastreText.Clean(l.Text)).FirstOrDefault();
        }
        else
        {
            // A row of ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ prints its document without a label ("ΑΠΟΦΑΣΗ ..., 7 - 3/3/2021"), the issuer under it.
            var plain = lines.Where(l => !inBlock.Contains(l) && Plain(l) && !head.Contains(l)).ToList();
            var doc = plain.FirstOrDefault(l => PdfLayout.DateToken().IsMatch(l.Text));
            if (doc is not null)
            {
                document = CadastreText.Clean(doc.Text);
                issuer ??= plain.Skip(plain.IndexOf(doc) + 1).Select(l => CadastreText.Clean(l.Text)).FirstOrDefault();
            }
        }

        string? deedNo = null;
        DateOnly? deedDate = null;
        if (document is not null)
        {
            if (DeedPattern().Matches(document) is { Count: > 0 } dm)
            {
                deedNo = dm[^1].Groups[1].Value;
                deedDate = CadastreText.Date(dm[^1].Groups[2].Value);
            }
            else
            {
                deedDate = PdfLayout.FirstDate(document);
            }
        }

        var remarks = string.Join("\n", fields.All(LRemarks));
        var result = F(LResult);
        if (result is null && heading is not null && PdfLayout.StartsWith(heading, "ΑΠΟΦΑΣΗ -") is not null)
        {
            var afterDash = heading[(heading.IndexOf('-') + 1)..];
            result = CadastreText.Clean(afterDash.Split(':')[0]) is { Length: > 0 } r ? r : null;
        }

        var rightText = right.Length > 0 ? right : null;
        persons = persons.Select(p => p with { Details = p.Details with { RightType = CadastreText.RightType(rightText) ?? p.Details.RightType } }).ToList();
        return new ExtractEntry(section, CadastreText.Cap(rightText, 100), CadastreText.Cap(regNo, 20), regDate?.Year, regDate, CadastreText.Cap(office, 100),
            status, CadastreText.Cap(acts, 200), ActCode(acts), CadastreText.Cap(document, 300), CadastreText.Cap(deedNo, 30), deedDate,
            CadastreText.Cap(issuer, 300), CadastreText.Number(PdfText.FirstNumber(F("Τίμημα", "Αξία Συναλλαγής"))),
            CadastreText.Number(PdfText.FirstNumber(F("Αντικειμενική Αξία"))), persons)
        {
            FinalDate = final,
            HeadingText = CadastreText.Cap(heading, 200),
            ResultText = CadastreText.Cap(result, 100),
            RemarksText = CadastreText.Cap(remarks, 2000),
            CauseText = CadastreText.Cap(F(LCause, "Αιτία Κτήσης", "Αιτίες Κτήσης"), 200),
            Citations = Citations(remarks),
        };
    }

    /// <summary>The text without the first of <paramref name="phrases"/> it contains, and that phrase as written (or null).</summary>
    private static (string Text, string? Found) Cut(string text, string[] phrases)
    {
        foreach (var p in phrases)
        {
            if (CadastreText.IndexOfNorm(text, p) is { } at) return (text[..at.Start] + " " + text[at.End..], CadastreText.Clean(text[at.Start..at.End]));
        }

        return (text, null);
    }

    /// <summary>The act's code: a sale or an auction when any of the listed acts is one (e.g. "ΠΩΛΗΣΗ ΔΙΑ ΠΛΕΙΣΤΗΡΙΑΣΜΟΥ").</summary>
    public static string ActCode(string? acts)
    {
        if (acts is null) return ActType.Other;
        var codes = acts.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(SummaryPdf.ActTypeCode).ToList();
        return codes.FirstOrDefault(c => c is ActType.Auction) ?? codes.FirstOrDefault(c => c is ActType.Sale)
            ?? codes.FirstOrDefault(c => c != ActType.Other) ?? ActType.Other;
    }

    /// <summary>A role heading: the whole line is the heading, perhaps with its share "(ΠΟΣΟΣΤΟ: 100/100)".</summary>
    private static (string Heading, string Role)? RoleOf(string line)
    {
        foreach (var r in RoleHeadings.OrderByDescending(r => Norm(r.Heading).Length))
        {
            if (PdfLayout.StartsWith(line, r.Heading) is not int end) continue;
            var rest = PdfLayout.Key(line[end..]);
            if (rest.Length == 0 || rest.StartsWith('(') || rest.StartsWith(Norm("ΠΟΣΟΣΤΟ"), StringComparison.Ordinal)) return r;
        }

        return null;
    }

    private static ExtractPerson? Person(string headingLine, List<LayoutLine> lines)
    {
        var (heading, role) = RoleOf(headingLine)!.Value;
        var share = SharePattern().Match(headingLine) is { Success: true } sm ? CadastreText.Clean(Regex.Replace(sm.Groups[1].Value, @"\s+", "")) : null;
        var f = LayoutFields.Read(lines, PersonLabels, new[] { "Διεύθυνση" }, l => RoleOf(l.Text) is not null);
        string? F(params string[] labels) => f.Get(labels);

        var personName = F(LPersonName, "Ονοματεπώνυμο");
        var entityName = F(LEntityName, "Επωνυμία");
        var name = personName ?? entityName;
        if (name is null) return null;

        DateOnly? birth = null;
        string? place = null;
        if (F("Ημερομηνία & Τόπος Γέννησης", "Ημ/νία & Τόπος Γέννησης", "Ημερομηνία Γέννησης") is { } b)
        {
            (birth, place) = PdfText.DateAndRest(b);
        }

        string? idNo = null, idAuthority = null;
        DateOnly? idDate = null;
        if (F("Α.Δ.Τ.", "ΑΔΤ") is { } id)
        {
            var first = id.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (first is not null && first.Any(char.IsDigit) && !PdfText.IsDate(first)) idNo = first;
            var (d, rest) = PdfText.DateAndRest(idNo is null ? id : id[(id.IndexOf(idNo, StringComparison.Ordinal) + idNo.Length)..]);
            idDate = d;
            idAuthority = rest;
        }

        var details = new PersonDetailsDto(
            CadastreText.Cap(F(LFather), 200), CadastreText.Cap(F(LMother), 200), birth, CadastreText.Cap(place ?? F("Έδρα"), 200),
            CadastreText.Cap(idNo, 30), idDate, CadastreText.Cap(idAuthority, 200), null, PersonSource.DescriptiveExtract);
        return new ExtractPerson(heading, role, CadastreText.Cap(share, 20), CadastreText.Cap(name, 300)!, personName is null,
            CadastreText.Cap(F("Είδος Νομικού Προσώπου", "Νομική Μορφή"), 100), CadastreText.TaxDigits(F("Α.Φ.Μ.", "ΑΦΜ")),
            CadastreText.Cap(F("Διεύθυνση"), 300), details);
    }

    /// <summary>The same person or body: by ΑΦΜ when both have one, else by name (any word order).</summary>
    public static bool SamePerson(ExtractPerson a, ExtractPerson b) =>
        a.TaxId is not null && b.TaxId is not null ? a.TaxId == b.TaxId : NameKey(a.Name) == NameKey(b.Name);

    public static string NameKey(string name) => string.Join(' ', LegalEntityRule.Tokens(name).Order(StringComparer.Ordinal));

    // ---- the titles a correction cites ------------------------------------------------------------------------------------

    /// <summary>
    /// The acquisition titles cited in free text: each "ΥΠ. ΑΡΙΘΜ. 1234/21-08-1982" with its kind ("ΣΥΜΒΟΛΑΙΟ ΠΩΛΗΣΗΣ ..."), the
    /// notary and town ("ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΥ ΤΟΠΟΣ ΟΝΟΜΑ ΕΠΩΝΥΜΟ"; "ΤΟΥ ΙΔΙΟΥ" = the previous one's), the old registry
    /// ("ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΤΟΠΟΣ") and its volume and number ("ΣΕ ΤΟΜΟ 12 ΚΑΙ ΑΡΙΘΜΟ 345").
    /// </summary>
    public static IReadOnlyList<TitleCitation> Citations(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<TitleCitation>();
        var t = CadastreText.Clean(Regex.Replace(Regex.Replace(text, @"\s+([.,/'΄’])", "$1"), @"(?<=\d)\s*([/-])\s*(?=\d)", "$1"));
        var starts = CitationStart().Matches(t).ToList();
        var list = new List<TitleCitation>();
        string? lastName = null, lastTown = null;
        for (var k = 0; k < starts.Count; k++)
        {
            var m = starts[k];
            var chunk = t[(m.Index + m.Length)..(k + 1 < starts.Count ? starts[k + 1].Index : t.Length)];
            var kind = CitationKind().Match(chunk) is { Success: true } km ? CadastreText.Clean(km.Groups[1].Value) : null;
            string? name = null, town = null;
            if (SameNotary().IsMatch(chunk))
            {
                (name, town) = (lastName, lastTown);
            }
            else if (Notary().Match(chunk) is { Success: true } nm)
            {
                var words = CadastreText.Clean(nm.Groups[1].Value).Split(' ');
                (town, name) = words.Length >= 3 ? (words[0], string.Join(' ', words.Skip(1))) : (null, string.Join(' ', words));
            }

            (lastName, lastTown) = (name, town);
            var registry = Registry().Match(chunk) is { Success: true } rg ? CadastreText.Clean(rg.Value) : null;
            var volume = Volume().Match(chunk);
            var entry = volume.Success ? EntryNumber().Match(chunk, volume.Index + volume.Length) : EntryNumber().Match(chunk);
            list.Add(new TitleCitation(CadastreText.Cap(m.Groups[1].Value, 30), CadastreText.Date(m.Groups[2].Value), CadastreText.Cap(kind, 200),
                CadastreText.Cap(name, 200), CadastreText.Cap(town, 100), CadastreText.Cap(registry, 100),
                volume.Success ? CadastreText.Cap(volume.Groups[1].Value, 20) : null, entry.Success ? CadastreText.Cap(entry.Groups[1].Value, 20) : null));
        }

        return list;
    }

    [GeneratedRegex(@"ΥΠ['΄’]?\.?\s*ΑΡΙΘ(?:Μ|ΜΟ|ΜΟΣ)?\.?\s*(\d{1,7})/(\d{1,2}[-./]\d{1,2}[-./]\d{4})")]
    private static partial Regex CitationStart();

    [GeneratedRegex(@"^\s*(.+?)\s+(?:ΤΟΥ|ΤΗΣ)\s+(?:(?:ΤΟΤΕ|ΙΔΙΟΥ|ΙΔΙΑΣ|ΑΝΩ|ΑΥΤΟΥ)\s+)*ΣΥΜΒΟΛΑΙΟΓΡΑΦ")]
    private static partial Regex CitationKind();

    [GeneratedRegex(@"(?:ΤΟΥ|ΤΗΣ)\s+(?:ΙΔΙΟΥ|ΙΔΙΑΣ|ΑΥΤΟΥ)\s+(?:ΑΝΩ\s+)?ΣΥΜΒΟΛΑΙΟΓΡΑΦ")]
    private static partial Regex SameNotary();

    [GeneratedRegex(@"ΣΥΜΒΟΛΑΙΟΓΡΑΦ(?:ΟΥ|ΟΣ|Ο)\s+(?!ΤΟ\s)((?:[^\s,.]+\s+){0,5}?[^\s,.]+)(?=\s+(?:ΤΟ|ΠΟΥ|ΚΑΙ|ΜΕ|ΣΤΑ|ΣΤΟ|ΣΕ|ΜΕΤΑΓΡΑΦ\S*)\s|\s*[,.]|\s*$)")]
    private static partial Regex Notary();

    [GeneratedRegex(@"(?:ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ|ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ|ΚΤΗΜΑΤΟΛΟΓΙΟΥ)\s+[^\s,.]+")]
    private static partial Regex Registry();

    [GeneratedRegex(@"ΤΟΜ(?:Ο|ΟΣ|ΟΥ)?\.?\s*(\d{1,6}[Α-Ω]?)(?!\d)")]
    private static partial Regex Volume();

    [GeneratedRegex(@"(?:ΑΡΙΘΜ(?:Ο|ΟΣ|ΟΥ)?|ΑΡ)\.?\s*(\d{1,7})(?![\d/])")]
    private static partial Regex EntryNumber();

    // ---- patterns -------------------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^\s*(?:\d{1,2}|[A-ZΑ-Ω])[.)]\s+")]
    private static partial Regex Marker();

    [GeneratedRegex(@"^\s*Σελίδα\s*\d+\s*/\s*\d+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PageFooter();

    // Ο.Τ. 18 / ΟΤ 18 / Ο.Τ.: 18Α (Greek or Latin O and T); never inside a word ("ΚΟΤ", "ΟΤΙ").
    [GeneratedRegex(@"(?<!\p{L})[ΟOοo]\s*\.?\s*[ΤTτt]\s*\.?\s*(?:ΑΡ\.?|αρ\.?|:|#)?\s*(\d{1,5}(?:[Α-ΩA-Z](?!\p{L}))?)(?!\d)")]
    private static partial Regex OtPattern();

    // "9.101 18/07/2024 ΚΓ ΔΟΚΙΜΩΝ ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ": number (dots as thousands), date, the rest.
    [GeneratedRegex(@"^\s*(\d[\d.]*)\s*[,/-]?\s*(\d{1,2}/\d{1,2}/\d{4})(.*)$")]
    private static partial Regex RegValue();

    // The column under the registration's label: "77 03/03/2021" or "77-3/3/2021", maybe the office after it.
    [GeneratedRegex(@"^\s*(\d[\d.]*)\s*(?:-|\s)\s*(\d{1,2}/\d{1,2}/\d{4})(.*)$")]
    private static partial Regex NumberAndDate();

    [GeneratedRegex(@"\d{1,2}/\d{1,2}/\d{4}")]
    private static partial Regex DateOut();

    // "ΣΥΜΒΟΛΑΙΟΓΡΑΦΙΚΟ ΕΓΓΡΑΦΟ, 9103 - 10/7/2024": the deed's number and date.
    [GeneratedRegex(@"(\S*\d\S*)\s*-\s*(\d{1,2}/\d{1,2}/\d{4})")]
    private static partial Regex DeedPattern();

    [GeneratedRegex(@"ΠΟΣΟΣΤΟ\s*:?\s*([\d.,]+\s*/\s*[\d.,]+|[\d.,]+\s*%)", RegexOptions.IgnoreCase)]
    private static partial Regex SharePattern();

    // A KAEK in ΠΑΡΑΠΟΜΠΕΣ: "990000000201/0/0", "99 000 00 00 201 / 0 / 0" or 12 digits.
    [GeneratedRegex(@"(?<!\d)(?:\d{12}|\d{2} \d{3} \d{2} \d{2} \d{3})(?:\s*/\s*\d+\s*/\s*\d+)?(?!\d)")]
    private static partial Regex AnyKaek();

    [GeneratedRegex(@"^((?:\d\s*){12})(?:/\s*(\d+)\s*/\s*(\d+))?$")]
    private static partial Regex WholeKaek();
}

// ---- the spatial extract (KD, the cadastral diagram) -------------------------------------------------------------------

/// <param name="MapSheet">ΦΥΛΛΟ ΧΑΡΤΙΟΥ / ΦΥΛΛΟ ΧΑΡΤΟΥ, e.g. "1:5000 6411-12345 / 1:1000 6411-12346".</param>
public sealed record SpatialExtractData(bool Readable, string? Kaek, string? OfficeText, string? Prefecture, string? Municipality, string? MapSheet)
{
    public static SpatialExtractData Unreadable { get; } = new(false, null, null, null, null, null);

    /// <summary>"Εμβαδόν γεωτεμαχίου: 1198 τ.μ."</summary>
    public decimal? AreaSqm { get; init; }

    /// <summary>"ΚΛΙΜΑΚΑ 1 : 2500" as "1:2500" (it varies).</summary>
    public string? Scale { get; init; }

    /// <summary>ΗΜΕΡΟΜΗΝΙΑ ΜΕΤΑΠΤΩΣΗΣ.</summary>
    public DateOnly? TransitionDate { get; init; }

    /// <summary>"Ημερομηνία τελευταίας γεωμετρικής μεταβολής": a change later than our parcel's import = re-check the polygon.</summary>
    public DateOnly? LastGeometryChangeDate { get; init; }

    /// <summary>"Ημερομηνία Εκτύπωσης".</summary>
    public DateOnly? PrintedDate { get; init; }
}

/// <summary>
/// Reads the diagram's text (brief Fixes §3, checked on Alon's real diagram of 2026-11-26 and a 2024 one): the office, ΝΟΜΟΣ,
/// ΟΤΑ, ΦΥΛΛΟ ΧΑΡΤΙΟΥ (or ΧΑΡΤΟΥ), ΚΩΔΙΚΟΣ ΑΡΙΘΜΟΣ ΕΘΝΙΚΟΥ ΚΤΗΜΑΤΟΛΟΓΙΟΥ (or ΚΑΕΚ), the scale, the parcel's area and the dates.
/// The neighbours' KAEKs on the drawing are not in the text layer (only the parcel's own): related parcels come from the
/// descriptive extract's ΠΑΡΑΠΟΜΠΕΣ instead. A drawing without text is stored all the same.
/// </summary>
public static partial class SpatialExtractPdf
{
    private static readonly string[] Headers =
        { "ΑΠΟΣΠΑΣΜΑ ΧΩΡΙΚΗΣ ΒΑΣΗΣ", "ΑΠΟΣΠΑΣΜΑ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΔΙΑΓΡΑΜΜΑΤΟΣ", "ΚΤΗΜΑΤΟΓΡΑΦΙΚΟ ΔΙΑΓΡΑΜΜΑ", "ΚΤΗΜΑΤΟΓΡΑΦΙΚΟ ΑΠΟΣΠΑΣΜΑ" };

    private const string LOffice = "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ";
    private const string LPrefecture = "ΝΟΜΟΣ";
    private static readonly string[] LMunicipality = { "ΟΤΑ", "Ο.Τ.Α." };
    private static readonly string[] LSheet = { "ΦΥΛΛΟ ΧΑΡΤΙΟΥ", "ΦΥΛΛΟ ΧΑΡΤΟΥ" };
    private static readonly string[] LKaek = { "ΚΩΔΙΚΟΣ ΑΡΙΘΜΟΣ ΕΘΝΙΚΟΥ ΚΤΗΜΑΤΟΛΟΓΙΟΥ", "ΚΑΕΚ" };
    private const string LScale = "ΚΛΙΜΑΚΑ";
    private const string LArea = "Εμβαδόν γεωτεμαχίου";
    private const string LTransition = "ΗΜΕΡΟΜΗΝΙΑ ΜΕΤΑΠΤΩΣΗΣ";
    private const string LLastChange = "Ημερομηνία τελευταίας γεωμετρικής μεταβολής";
    private const string LPrinted = "Ημερομηνία Εκτύπωσης";

    private static readonly string[] Labels = new[] { LOffice, LPrefecture, LScale, LArea, LTransition, LLastChange, LPrinted }
        .Concat(LMunicipality).Concat(LSheet).Concat(LKaek).ToArray();

    public static SpatialExtractData Read(byte[] pdf) => PdfLayout.TryReadSegments(pdf) is { } s ? Parse(s) : SpatialExtractData.Unreadable;

    public static SpatialExtractData Parse(IReadOnlyList<PdfTextLine> segs)
    {
        if (!segs.Any(s => Headers.Any(h => CadastreText.Norm(s.Text).Contains(CadastreText.Norm(h), StringComparison.Ordinal)))) return SpatialExtractData.Unreadable;

        // Each label's value: the rest of its segment up to the next label (a label set apart on the right - the area - takes the
        // segment after it on its line). The disclaimer on the right of the header is a segment of its own and never read.
        var values = new Dictionary<string, string>();
        foreach (var line in PdfLayout.Lines(segs))
        {
            for (var k = 0; k < line.Segments.Count; k++)
            {
                var text = line.Segments[k].Text;
                var found = Labels.SelectMany(l => PdfLayout.FindAll(text, l).Select(at => (Label: l, at.Start, at.End)))
                    .OrderBy(x => x.Start).ThenByDescending(x => x.End - x.Start).ToList();
                var kept = new List<(string Label, int Start, int End)>();
                foreach (var x in found)
                {
                    if (kept.Count == 0 || x.Start >= kept[^1].End) kept.Add(x);
                }

                for (var i = 0; i < kept.Count; i++)
                {
                    var v = PdfLayout.Value(text[kept[i].End..(i + 1 < kept.Count ? kept[i + 1].Start : text.Length)]);
                    if (v.Length == 0 && i + 1 == kept.Count && k + 1 < line.Segments.Count
                        && !Labels.Any(l => PdfLayout.Find(line.Segments[k + 1].Text, l) is not null))
                    {
                        v = PdfLayout.Value(line.Segments[k + 1].Text);
                    }

                    if (v.Length > 0) values.TryAdd(PdfLayout.Key(kept[i].Label), v);
                }
            }
        }

        string? V(params string[] labels) => labels.Select(l => values.GetValueOrDefault(PdfLayout.Key(l))).FirstOrDefault(v => v is not null);
        var kaek = V(LKaek) is { } kv && KaekLike().Match(kv) is { Success: true } km
            ? new string(km.Groups[1].Value.Where(char.IsAsciiDigit).ToArray()) + (km.Groups[2].Success ? $"/{int.Parse(km.Groups[2].Value)}/{int.Parse(km.Groups[3].Value)}" : "")
            : null;
        if (kaek is not null && kaek.Split('/')[0].Length != 12) kaek = null;
        var scale = V(LScale) is { } sc && ScaleValue().Match(sc) is { Success: true } sm ? $"{sm.Groups[1].Value}:{sm.Groups[2].Value}" : null;
        return new SpatialExtractData(true, kaek, CadastreText.Cap(V(LOffice), 200), CadastreText.Cap(V(LPrefecture), 100),
            CadastreText.Cap(V(LMunicipality), 100), CadastreText.Cap(V(LSheet), 60))
        {
            AreaSqm = CadastreText.Number(PdfText.FirstNumber(V(LArea))),
            Scale = scale,
            TransitionDate = PdfLayout.FirstDate(V(LTransition)),
            LastGeometryChangeDate = PdfLayout.FirstDate(V(LLastChange)),
            PrintedDate = PdfLayout.FirstDate(V(LPrinted)),
        };
    }

    [GeneratedRegex(@"^((?:\d\s*){12})(?:/\s*(\d+)\s*/\s*(\d+))?")]
    private static partial Regex KaekLike();

    [GeneratedRegex(@"^\s*(\d+)\s*:\s*(\d+)")]
    private static partial Regex ScaleValue();
}

/// <summary>Shared helpers for the PDFs' text.</summary>
public static partial class PdfText
{
    /// <summary>The KAEK the document is about, "460990208019/0/0", from "ΚΑΕΚ 46 099 02 08 019 / 0 / 0" (or 12 digits together).</summary>
    public static string? KaekOf(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var m = KaekLine().Match(CadastreText.Norm(line));
            if (!m.Success) continue;
            var digits = new string(m.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length != 12) continue;
            return m.Groups[2].Success ? $"{digits}/{int.Parse(m.Groups[2].Value)}/{int.Parse(m.Groups[3].Value)}" : digits;
        }

        return null;
    }

    public static string? FirstNumber(string? value) => value is null ? null : NumberToken().Match(value) is { Success: true } m ? m.Value : null;

    /// <summary>The whole value is a date as written (d/m/yyyy), the site's 01/01/0001 included.</summary>
    public static bool IsDate(string value) => WholeDate().IsMatch(value.Trim());

    /// <summary>"01/01/1970 ΑΘΗΝΑ" = (1970-01-01, "ΑΘΗΝΑ"); the site's 01/01/0001 is no date.</summary>
    public static (DateOnly? Date, string? Remainder) DateAndRest(string value)
    {
        var m = DateToken().Match(value);
        if (!m.Success) return (null, CadastreText.Clean(value.Trim(',', ' ')) is { Length: > 0 } r ? r : null);
        var rest = CadastreText.Clean((value[..m.Index] + " " + value[(m.Index + m.Length)..]).Trim(',', ' ', '-'));
        return (CadastreText.Date(m.Value), rest.Length > 0 ? rest.Trim(',', ' ') : null);
    }

    // After Norm the Greek ΚΑΕΚ reads KAEK: up to 12 digits with spaces, then optionally "/ v / h".
    [GeneratedRegex(@"KAEK\s*:?\s*((?:\d\s*){12})(?:/\s*(\d+)\s*/\s*(\d+))?")]
    private static partial Regex KaekLine();

    [GeneratedRegex(@"\d[\d.]*(?:,\d+)?")]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"\d{1,2}/\d{1,2}/\d{4}")]
    private static partial Regex DateToken();

    [GeneratedRegex(@"^\d{1,2}/\d{1,2}/\d{4}$")]
    private static partial Regex WholeDate();
}
