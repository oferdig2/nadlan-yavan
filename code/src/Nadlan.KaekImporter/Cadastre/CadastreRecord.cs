namespace Nadlan.KaekImporter.Cadastre;

// What the importer sends to GreekPlot (POST api/cadastre/records) for one KAEK: its units with their owners and acts. The
// same shape is read by Nadlan.Core.Cadastre.CadastreRecordInput on the server. V2 (owner, 2026-11-26): every field about
// owners and parties is kept - a person's ΑΦΜ, parents, birth, ID card and address too; the fields are all optional.
// The PDFs the run keeps (the two extracts and the last sale's summary) go up separately (POST api/cadastre/documents).

/// <summary>Found = units were read; NotOperating = the search found nothing (the Cadastre isn't operating there);
/// Error = the KAEK could not be read.</summary>
public static class CadastreStatus
{
    public const string Found = "Found";
    public const string NotOperating = "NotOperating";
    public const string NeedsOcr = "NeedsOcr";

    /// <summary>A unit over the run's unit cap: only its row in the search is kept.</summary>
    public const string NotRead = "NotRead";
    public const string Error = "Error";
}

/// <summary>The unit's descriptive extract (KF).</summary>
public static class ExtractStatus
{
    public const string Read = "Read";
    public const string NeedsOcr = "NeedsOcr";
    public const string NotFetched = "NotFetched";
    public const string Error = "Error";
}

/// <summary>Where an act was read: a summary's act line, a summary's previous-title list, the record page's old titles (f
/// items), or (V2) a registration in the descriptive extract.</summary>
public static class ActSource
{
    public const string Summary = "Summary";
    public const string OldTitle = "OldTitle";
    public const string RecordTitle = "RecordTitle";
    public const string Extract = "Extract";
}

/// <summary>The descriptive extract's sections.</summary>
public static class ExtractSection
{
    public const string Initial = "Initial";     // ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ
    public const string Correction = "Correction"; // ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ (a correction of the initial registrations)
    public const string Procedural = "Procedural"; // ΕΓΓΡΑΠΤΕΕΣ ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ (applications, decisions)
    public const string Later = "Later";         // ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ
    public const string Servitude = "Servitude"; // ΔΟΥΛΕΙΕΣ
    public const string Other = "Other";         // any other section of registrations (encumbrances ...)
}

/// <summary>Where an owner's or a party's row came from.</summary>
public static class PersonSource
{
    public const string RecordPage = "RecordPage";
    public const string DescriptiveExtract = "DescriptiveExtract";
    public const string Summary = "Summary";
}

/// <summary>The PDFs kept (cadastre_document.kind).</summary>
public static class DocumentKind
{
    public const string DescriptiveExtract = "DescriptiveExtract";
    public const string SpatialExtract = "SpatialExtract";
    public const string Summary = "Summary";
}

public static class ActType
{
    public const string Sale = "Sale";
    public const string Auction = "Auction";
    public const string Seizure = "Seizure";
    /// <summary>"Άρση κατάσχεσης": lifts the earlier seizures (they are no longer a lead).</summary>
    public const string SeizureLifted = "SeizureLifted";
    public const string ParentalGift = "ParentalGift";
    public const string Inheritance = "Inheritance";
    public const string Other = "Other";
}

public static class PartyRole
{
    public const string Acquirer = "Acquirer";
    public const string Transferor = "Transferor";

    /// <summary>A correction's ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ / ΑΦΑΙΡΟΥΜΕΝΟ: the holder taken off.</summary>
    public const string Removed = "Removed";

    /// <summary>A correction's ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ / ΠΡΟΣΤΙΘΕΜΕΝΟ: the holder put on.</summary>
    public const string Added = "Added";

    /// <summary>A procedural act's ΕΝΑΓΩΝ / ΑΙΤΩΝ / ΑΝΑΚΟΠΤΩΝ / ΠΡΟΣΦΕΥΓΩΝ: the applicant.</summary>
    public const string Applicant = "Applicant";
    public const string Other = "Other";
}

public sealed record CadastreRecordDto(string Kaek, string Status, string? Error, IReadOnlyList<CadastreUnitDto> Units);

/// <param name="Status">Found; NeedsOcr when a summary of this unit is a scan without usable text; NotRead over the unit cap.</param>
public sealed record CadastreUnitDto(
    int UnitV, int UnitH, string Status, string? Error,
    string? FloorText, decimal? TitleAreaSqm, string? TitleNumber, string? PlotShareText, string? Address,
    IReadOnlyList<CadastreOwnerDto> Owners, IReadOnlyList<CadastreActDto> Acts)
{
    /// <summary>ΕΜΒΑΔΟΝ (measured), from the descriptive extract.</summary>
    public decimal? MeasuredAreaSqm { get; init; }
    public string? RemarksText { get; init; }

    /// <summary>The OT number the extract's remarks give ("Ο.Τ. 18" = 18): a suggestion on the card, never applied.</summary>
    public string? OtText { get; init; }
    public string? ExtractStatus { get; init; }
    public string? PropertyKind { get; init; }
    public string? OfficeText { get; init; }
    public string? MapSheet { get; init; }

    /// <summary>The descriptive extract's ΠΑΡΑΠΟΜΠΕΣ (related parcels), "990000000201/0/0 ...", space separated (brief Fixes §2.3;
    /// the diagram's neighbours are not in its text layer, §3).</summary>
    public string? RelatedKaeks { get; init; }

    /// <summary>ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ: the initial registration's areas.</summary>
    public decimal? InitialAreaSqm { get; init; }
    public decimal? InitialTitleAreaSqm { get; init; }

    /// <summary>ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ: each correction or later change of the area.</summary>
    public IReadOnlyList<CadastreAreaChangeDto> AreaChanges { get; init; } = Array.Empty<CadastreAreaChangeDto>();

    /// <summary>The descriptive extract's ΗΜΕΡΟΜΗΝΙΑ ΕΚΤΥΠΩΣΗΣ.</summary>
    public DateOnly? ExtractPrintedDate { get; init; }

    // The diagram (KD), on the unit it was fetched with (once per KAEK).
    public decimal? DiagramAreaSqm { get; init; }
    public string? DiagramScale { get; init; }
    public DateOnly? TransitionDate { get; init; }

    /// <summary>"Ημερομηνία τελευταίας γεωμετρικής μεταβολής": later than our polygon's import = the parcel needs re-checking.</summary>
    public DateOnly? LastGeometryChangeDate { get; init; }
    public DateOnly? DiagramPrintedDate { get; init; }
}

/// <param name="Kind">Correction (ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ) | Later (ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΑΛΛΑΓΕΣ).</param>
public sealed record CadastreAreaChangeDto(string Kind, decimal? AreaSqm, decimal? TitleAreaSqm, string? RegNo, DateOnly? RegDate, string? Office,
    string? RegStatusText, DateOnly? FinalDate, string? ActText, string? DocumentText, string? RemarksText);

/// <summary>An acquisition title an entry cites (brief Fixes §2.2): what the mortgage-registry archive search needs.</summary>
public sealed record CadastreCitationDto(string? DeedNo, DateOnly? DeedDate, string? KindText, string? NotaryName, string? NotaryTown,
    string? RegistryOffice, string? Volume, string? EntryNumber);

/// <summary>Everything else about a person or a body (owner, 2026-11-26: keep it all). Every field optional.</summary>
public sealed record PersonDetailsDto(
    string? FatherName = null, string? MotherName = null, DateOnly? BirthDate = null, string? BirthPlace = null,
    string? IdCardNumber = null, DateOnly? IdCardDate = null, string? IdCardAuthority = null, string? RightType = null, string? Source = null)
{
    public static PersonDetailsDto None { get; } = new();

    /// <summary>This one's fields, the gaps filled from <paramref name="other"/> (Source stays this one's).</summary>
    public PersonDetailsDto Fill(PersonDetailsDto? other) => other is null ? this : new(
        FatherName ?? other.FatherName, MotherName ?? other.MotherName, BirthDate ?? other.BirthDate, BirthPlace ?? other.BirthPlace,
        IdCardNumber ?? other.IdCardNumber, IdCardDate ?? other.IdCardDate, IdCardAuthority ?? other.IdCardAuthority, RightType ?? other.RightType,
        Source);
}

/// <param name="Kind">Person | LegalEntity | Unknown (see <see cref="PartyKind"/>): a classification, never a reason to drop data.</param>
/// <param name="TaxId">ΑΦΜ of a person or an entity.</param>
/// <param name="Address">From the descriptive extract or a summary that names this owner.</param>
public sealed record CadastreOwnerDto(string Name, string? ShareText, string Kind, string? TaxId, string? EntityTypeText, string? Address,
    PersonDetailsDto Details);

/// <param name="CoversUnits">The units the summary lists (e.g. "050097508005/0/1 050097508005/0/14"); a price per m² is only
/// meaningful when it lists exactly this one unit.</param>
public sealed record CadastreActDto(
    string Source, string? RegNo, int? RegYear, string? Office, string ActTypeCode, string? ActTypeText, DateOnly? ActDate,
    string? DeedNo, decimal? TransactionValue, decimal? ObjectiveValue, string? CoversUnits, IReadOnlyList<CadastrePartyDto> Parties)
{
    public DateOnly? RegDate { get; init; }
    public string? Section { get; init; }
    public string? RightText { get; init; }
    public string? DocumentText { get; init; }
    public string? IssuerText { get; init; }
    public string? RegStatusText { get; init; }

    // Fixes of 2026-11-29 (brief §2.3): a correction's or a decision's own details.
    public DateOnly? FinalDate { get; init; }
    public string? HeadingText { get; init; }
    public string? ResultText { get; init; }
    public string? RemarksText { get; init; }
    public string? CauseText { get; init; }
    public IReadOnlyList<CadastreCitationDto> Citations { get; init; } = Array.Empty<CadastreCitationDto>();
}

public sealed record CadastrePartyDto(
    string Role, string? RoleText, string? CommentText, string Name, string? RightText, string? ShareText,
    string Kind, string? TaxId, string? EntityTypeText, string? Address, PersonDetailsDto Details);

/// <summary>A PDF the run keeps, in memory until it is uploaded to GreekPlot (never written to disk).</summary>
public sealed record FetchedDocument(int UnitV, int UnitH, string Kind, string? RegNo, int? RegYear, bool TextReadable, byte[] Bytes)
{
    public string Label => Kind switch
    {
        DocumentKind.DescriptiveExtract => "descriptive extract",
        DocumentKind.SpatialExtract => "diagram",
        _ => $"summary {RegNo}/{RegYear}",
    };
}

/// <summary>One KAEK as read: the record GreekPlot keeps and the PDFs to store with it.</summary>
public sealed record KaekFetch(CadastreRecordDto Record, IReadOnlyList<FetchedDocument> Documents);
