using System.Text;
using Nadlan.KaekImporter.Cadastre;

namespace Nadlan.Core.Tests;

/// <summary>
/// V2 of the importer's owners &amp; sales module (brief AI/Remarks/CodingAgent-KtimaRecordsV2-2026-11-26.md): the two extracts,
/// every owner field, the last sale's summary, the unit cap. Every fixture is written by hand from the labels the brief lists
/// (§1.2, §1.3): names, KAEKs, tax numbers, dates and places are all made up. Nothing here talks to the real site.
/// </summary>
public class CadastreRecordsV2ImporterTests
{
    private const string Kaek = "990000000001";
    private const string PersonTax = "100000001";   // made up
    private const string CompanyTax = "090000009";  // made up
    private const string ShowDocs = "/Professionals/Inquiry/Main/ShowDocs";

    // ---- made-up fixtures ----------------------------------------------------------------------------------------------

    private static string Estates(params int[] units) =>
        "<table class=\"Grid\"><tr class=\"HeaderRow\"><th>ΚΑΕΚ</th></tr>" +
        string.Concat(units.Select(h =>
            $"<tr class=\"NormalRow\"><td>{Kaek}/0/ {h}</td><td>{(h == 0 ? "" : h.ToString())}</td><td>{(h == 0 ? "1.200,50" : "85,20")}</td><td>Α{h}</td>" +
            $"<td>{(h == 0 ? "" : "9/1000")}</td><td>ΟΔΟΣ ΔΟΚΙΜΗΣ</td><td>12</td><td>10000</td><td>ΔΟΚΙΜΑΣΤΙΚΗ ΘΕΣΗ</td><td>ΔΗΜΟΣ ΔΟΚΙΜΩΝ</td>" +
            $"<td class=\"RowCommands\"><a class=\"Icon IconMore\" href=\"/Professionals/Inquiry/Main/viewResults/{Kaek}-0-{h}?p=1\"></a></td></tr>")) +
        "</table>";

    private static string Owner(string afm, string surname, string name, string father, string share) =>
        $"<tr class=\"NormalRow\"><td>{afm}</td><td>{surname}</td><td>{name}</td><td>{father}</td><td>{share}</td></tr>";

    private static string Doc(string label, string item, int h) =>
        $"<tr class=\"NormalRow\"><td>{label}</td><td><a class=\"Icon IconMore\" title=\"Επιλέξτε\" " +
        $"href=\"/Professionals/Inquiry/Main/showScans?KAEK={Kaek}-0-{h}&amp;item={item}&amp;pid=77001\"></a></td></tr>";

    private static string Scans(string item, int h) => $"/Professionals/Inquiry/Main/showScans?KAEK={Kaek}-0-{h}&item={item}&pid=77001";

    /// <summary>The extracts' form as brief V1 §2.3 describes it (the real one may carry a token: see the token tests).</summary>
    private static string ExtractForm(int h, string extra = "", string formAttributes = "method=\"post\"") =>
        $"<form action=\"{ShowDocs}\" {formAttributes}>{extra}" +
        $"<button type=\"submit\" name=\"ShowKF\" value=\"{Kaek}-0-{h}\">Απόσπασμα περιγραφικής βάσης</button>" +
        $"<button type=\"submit\" name=\"ShowKD\" value=\"{Kaek}-0-{h}\">Απόσπασμα χωρικής βάσης</button></form>";

    private static string RecordPage(string owners, string docs, string? form) =>
        "<html><head><title>Αναζήτηση</title></head><body>" +
        "<a href=\"/Professionals/Account/UserProfile\">ΔΟΚΙΜΑΣΤΗΣ (Δικηγόρος)</a> <a href=\"/Professionals/Account/Logout\">Αποσύνδεση</a>" +
        "<table class=\"MasterGrid\"><tr><th colspan=\"5\">Τρέχοντες Κύριοι</th></tr>" +
        "<tr class=\"HeaderRow\"><th>ΑΦΜ</th><th>Επώνυμο</th><th>Όνομα</th><th>Όνομα Πατρός</th><th>Ποσοστό</th></tr>" + owners + "</table>" +
        "<table class=\"MasterGrid\"><tr><th>Έγγραφα</th><th></th></tr>" + docs + "</table>" + (form ?? "") + "</body></html>";

    private static List<PdfTextLine> Lines(params string[] texts)
    {
        var y = 800.0;
        return texts.Select(t => new PdfTextLine(1, y -= 16, 40, t)).ToList();
    }

    /// <summary>
    /// An extract laid out the way the Cadastre prints it (positions as in Alon's real files, brief Fixes §2.1; every value made
    /// up): each page starts with the header (the office, "ΚΑΕΚ" with the code under it) and ends with the footer; a registration's
    /// number, date and office sit in a left column under "Αριθμός &amp; Ημ/νία Καταχώρισης", everything else to the right.
    /// </summary>
    private sealed class Printed(string? kaek)
    {
        public readonly List<PdfTextLine> Segments = new();
        private int _page;
        private double _y;

        public Printed Page()
        {
            _page++;
            _y = 803;
            if (kaek is not null)
            {
                At(24, "ΕΛΛΗΝΙΚΗ ΔΗΜΟΚΡΑΤΙΑ");
                _y = 767;
                At(24, "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ ΔΟΚΙΜΩΝ").At(372, "ΚΑΕΚ");
                _y = 749.8;
                At(372, kaek);
            }

            _y = 732;
            return this;
        }

        /// <summary>A new line, 12 pt under the last.</summary>
        public Printed Line(double x, string text, double dy = 0)
        {
            _y -= 12;
            return At(x, text, dy);
        }

        /// <summary>Another segment on the current line, <paramref name="dy"/> pt off its baseline (the PDFs' columns don't align exactly).</summary>
        public Printed At(double x, string text, double dy = 0)
        {
            Segments.Add(new PdfTextLine(_page, Math.Round(_y + dy, 1), x, text));
            return this;
        }

        public Printed Footer(int pages)
        {
            Segments.Add(new PdfTextLine(_page, 36.5, 22.5, $"Σελίδα {_page} / {pages}"));
            Segments.Add(new PdfTextLine(_page, 33.7, 387.2, "ΗΜΕΡΟΜΗΝΙΑ ΕΚΤΥΠΩΣΗΣ: 15/11/2026"));
            return this;
        }
    }

    /// <summary>
    /// A plot's extract in the layout of the other extract the briefs describe (brief V2 §1.2, Fixes §2.2): the OT in the parcel's remarks, ΑΝΑΜΟΡΦΩΣΕΙΣ /
    /// ΑΛΛΑΓΕΣ, an initial owner, the auction 9101/2024 of bare ownership, a usufruct. Labels written with the spaces some text
    /// layers insert ("Α . Φ . Μ .:", "Ημ / νία", "τ . μ .").
    /// </summary>
    private static List<PdfTextLine> PlotExtract() => new Printed("99 000 00 00 001 / 0 / 0")
        .Page()
        .Line(207, "ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ")
        .Line(20, "Το παρόν αποτελεί ενημερωτικό υλικό και δεν έχει αποδεικτική ισχύ.")
        .Line(150, "ΕΝΗΜΕΡΩΤΙΚΟ ΥΛΙΚΟ")
        .Line(247, "ΓΕΩΤΕΜΑΧΙΟ")
        .Line(24, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ :").At(150, "1.200,50 τ . μ .").At(336, "ΕΜΒΑΔΟΝ :").At(480, "1.198,20 τ . μ .")
        .Line(24, "ΔΙΕΥΘΥΝΣΗ").At(239.8, "ΘΕΣΗ").At(348.6, "TK").At(423.6, "ΔΗΜΟΣ / ΚΟΙΝΟΤΗΤΑ")
        .Line(24, "ΟΔΟΣ ΔΟΚΙΜΗΣ 12").At(240, "ΚΑΤΩ ΔΟΚΙΜΑΣΤΙΚΗ ΘΕΣΗ", -0.3).At(348, "10000").At(426, "ΔΟΚΙΜΩΝ")
        .Line(22.2, "ΠΑΡΑΤΗΡΗΣΕΙΣ :").At(100, "Ο.Τ. 18")
        .Line(24, "ΑΡΜΟΔΙΟΤΗΤΑ")
        .Line(24, "ΑΡΜΟΔΙΟΤΗΤΑ ΚΓ ΔΟΚΙΜΩΝ ΑΠΟ: 01/01/2020")
        .Line(264, "ΑΝΑΜΟΡΦΩΣΕΙΣ / ΑΛΛΑΓΕΣ")
        .Line(28.5, "ΑΡΧΙΚΗ ΕΓΓΡΑΦΗ")
        .Line(28.5, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ :").At(385, "ΕΜΒΑΔΟΝ :").At(499, "1.200,00 τ . μ .")
        .Line(28.5, "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΑΛΛΑΓΕΣ")
        .Line(28.5, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ :").At(385, "ΕΜΒΑΔΟΝ :").At(499, "1.198,20 τ . μ .")
        .Line(274.5, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ, 12 - 5/5/2015").At(140.5, "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", -2.3)
            .At(26.5, "Αριθμός & Ημ / νία Καταχώρισης", -2.5)
        .Line(274.5, "ΠΡΟΪΣΤΑΜΕΝΟΣ ΚΓ ΔΟΚΙΜΩΝ").At(58.1, "40-5/5/2015", -2.9)
        .Line(54.5, "ΚΓ ΔΟΚΙΜΩΝ")
        .Line(142.2, "Πράξη / εις :").At(191, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ")
        .Line(142.5, "ΠΑΡΑΤΗΡΗΣΕΙΣ :").At(232.5, "Ο.Τ. 18")
        .Line(236, "ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(26, "Οι αρχικές εγγραφές (κείμενο δοκιμής) καθίστανται οριστικές μετά την προθεσμία.")
        .Line(24.8, "ΗΜΕΡΟΜΗΝΙΑ ΔΗΜΟΣΙΕΥΣΗΣ : 01/02/2010")
        .Footer(3)
        .Page()
        .Line(253, "ΚΥΡΙΟΤΗΤΑ")
        .Line(23.8, "ΠΛΗΡΗΣ")
        .Line(258.7, "ΚΥΡΙΟΣ").At(490, "(ΠΟΣΟΣΤΟ:100/100 )")
        .Line(26.2, "Ονοματεπώνυμο Φυσικού Προσώπου :").At(167, "ΠΑΛΑΙΟΠΟΥΛΟΣ ΑΝΔΡΕΑΣ")
        .Line(26.2, "Ημερομηνία & Τόπος Γέννησης :").At(454, "Α . Φ . Μ .: 100000005")
        .Line(24, "Αιτία / - ες Κτήσης :").At(90, "ΑΝΑΔΑΣΜΟΣ")
        .Line(203, "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(266, "ΚΥΡΙΟΤΗΤΑ")
        .Line(149, "ΨΙΛΗ")
        .Line(36.9, "Αριθμός & Ημ / νία Καταχώρισης").At(147.5, "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", -2.2)
        .Line(49, "9.101").At(96.3, "18/07/2024")
        .Line(56.8, "ΚΓ ΔΟΚΙΜΩΝ")
        .Line(148.2, "Πράξη / εις :").At(200, "ΠΩΛΗΣΗ ΔΙΑ ΠΛΕΙΣΤΗΡΙΑΣΜΟΥ", 1.1)
        .Line(147.5, "Έγγραφο :").At(193, "ΣΥΜΒΟΛΑΙΟΓΡΑΦΙΚΟ ΕΓΓΡΑΦΟ, 9103 - 10/7/2024", 0.3)
        .Line(146, "ΔΟΚΙΜΑΣΤΗΣ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΣ, ΔΟΚΙΜΙ")
        .Line(173.6, "ΠΡΟΗΝ ΚΥΡΙΟΣ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100 )")
        .Line(230.8, "ΠΟΣΟΣΤΟ")
        .Line(146, "Ονοματεπώνυμο Φυσικού Προσώπου :").At(290, "ΠΑΛΑΙΟΠΟΥΛΟΣ ΑΝΔΡΕΑΣ")
        .Line(146, "Ονοματεπώνυμο Πατέρα :").At(290, "ΠΑΛΑΙΟΠΟΥΛΟΣ ΓΕΩΡΓΙΟΣ")
        .Line(146, "Ημερομηνία & Τόπος Γέννησης :").At(446, "Α . Φ . Μ .: 100000005")
        .Line(172, "ΝΕΟΣ ΚΥΡΙΟΣ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100 )")
        .Line(230.8, "ΠΟΣΟΣΤΟ")
        .Line(146, "Ονοματεπώνυμο Φυσικού Προσώπου : ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ ΕΛΕΝΗ")
        .Line(146, "Ονοματεπώνυμο Πατέρα : ΑΓΟΡΑΣΤΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ")
        .Line(146, "Ονοματεπώνυμο Μητέρας : ΔΟΚΙΜΗ ΜΑΡΙΑ")
        .Line(146, "Ημερομηνία & Τόπος Γέννησης : 01/01/1970 ΑΘΗΝΑ Α . Φ . Μ .: " + PersonTax)
        .Line(146, "Διεύθυνση : ΟΔΟΣ ΔΟΚΙΜΗΣ 5, 10000 ΑΘΗΝΑ")
        .Line(147.2, "Α . Δ . Τ .: ΧΧ000000 02/03/2001 Τ.Α. ΔΟΚΙΜΩΝ")
        .Footer(3)
        .Page()
        .Line(250, "ΔΟΥΛΕΙΕΣ")
        .Line(260, "ΕΠΙΚΑΡΠΙΑ")
        .Line(36.9, "Αριθμός & Ημ / νία Καταχώρισης").At(147.5, "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", -2.2)
        .Line(49, "9.102").At(96.3, "18/07/2024")
        .Line(56.8, "ΚΓ ΔΟΚΙΜΩΝ")
        .Line(148.2, "Πράξη / εις :").At(200, "ΣΥΣΤΑΣΗ ΕΠΙΚΑΡΠΙΑΣ")
        .Line(172, "ΔΙΚΑΙΟΥΧΟΣ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100 )")
        .Line(146, "Ονοματεπώνυμο Φυσικού Προσώπου : ΔΟΚΙΜΟΠΟΥΛΟΣ ΠΕΤΡΟΣ")
        .Line(146, "Α . Φ . Μ .: 100000006")
        .Footer(3)
        .Segments;

    /// <summary>A flat's extract: the areas as a small table, a remark that is no OT, a later change with its own remarks, a company.</summary>
    private static List<PdfTextLine> FlatExtract(int h) => new Printed("99 000 00 00 001 / 0 / " + h)
        .Page()
        .Line(207, "ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ")
        .Line(200, "ΟΡΙΖΟΝΤΙΟΣ ΙΔΙΟΚΤΗΣΙΑ")
        .Line(24, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ").At(200, "ΕΜΒΑΔΟΝ")
        .Line(24, "85,20").At(200, "84,90")
        .Line(24, "ΟΡΟΦΟΣ :").At(100, "1")
        .Line(22.2, "ΠΑΡΑΤΗΡΗΣΕΙΣ :").At(100, "ΔΙΑΜΕΡΙΣΜΑ Α1")
        .Line(264, "ΑΝΑΜΟΡΦΩΣΕΙΣ / ΑΛΛΑΓΕΣ")
        .Line(28.5, "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΑΛΛΑΓΕΣ")
        .Line(142.5, "ΠΑΡΑΤΗΡΗΣΕΙΣ :").At(232.5, "Ο.Τ. 18Α")
        .Line(203, "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(266, "ΚΥΡΙΟΤΗΤΑ")
        .Line(149, "ΠΛΗΡΗΣ")
        .Line(36.9, "Αριθμός & Ημ/νία Καταχώρισης")
        .Line(49, "31").At(96.3, "02/04/2024")
        .Line(56.8, "ΚΓ ΔΟΚΙΜΩΝ")
        .Line(148.2, "Πράξη/εις:").At(200, "ΑΓΟΡΑΠΩΛΗΣΙΑ")
        .Line(147.5, "Έγγραφο:").At(193, "ΣΥΜΒΟΛΑΙΟΓΡΑΦΙΚΟ ΕΓΓΡΑΦΟ, 4321 - 28/3/2024")
        .Line(173.6, "ΠΡΟΗΝ ΚΥΡΙΟΣ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100 )")
        .Line(146, "Ονοματεπώνυμο Φυσικού Προσώπου:").At(290, "ΠΩΛΗΤΟΠΟΥΛΟΣ ΓΕΩΡΓΙΟΣ")
        .Line(172, "ΝΕΟΣ ΚΥΡΙΟΣ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100 )")
        .Line(146, "Επωνυμία Νομικού Προσώπου:").At(290, "ΔΟΚΙΜΑΣΤΙΚΗ ΑΝΩΝΥΜΗ ΕΤΑΙΡΕΙΑ")
        .Line(146, "Είδος Νομικού Προσώπου:").At(290, "ΑΝΩΝΥΜΗ ΕΤΑΙΡΕΙΑ")
        .Line(146, "Έδρα: ΑΘΗΝΑ").At(446, "Α.Φ.Μ.: " + CompanyTax)
        .Footer(1)
        .Segments;

    /// <summary>
    /// An extract with a correction of the initial registration, a procedural application and its decision - the layout of Alon's
    /// real extract of 26 Nov (brief Fixes §2.2), with made-up names, numbers, dates and places.
    /// </summary>
    private static List<PdfTextLine> CorrectionExtract() => new Printed("99 000 00 00 001 / 0 / 0")
        .Page()
        .Line(207, "ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ")
        .Line(20, "Τα παραγόμενα αρχεία των αποσπασμάτων (κείμενο δοκιμής) δεν επέχουν θέση πιστοποιητικού.")
        .Line(247.2, "ΓΕΩΤΕΜΑΧΙΟ")
        .Line(24, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ:").At(336, "ΕΜΒΑΔΟΝ:").At(503.6, "1.234", 0.3).At(528.5, "τ.μ.")
        .Line(24, "ΔΙΕΥΘΥΝΣΗ").At(239.8, "ΘΕΣΗ").At(348.6, "TK").At(423.6, "ΔΗΜΟΣ/ΚΟΙΝΟΤΗΤΑ")
        .Line(348, "10000").At(426, "ΔΟΚΙΜΩΝ").At(240, "ΔΟΚΙΜΑΣΤΙΚΗ ΘΕΣΗ", -0.3)
        .Line(22.2, "ΠΕΡΙΓΡΑΦΗ:")
        .Line(24, "ΑΡΜΟΔΙΟΤΗΤΑ")
        .Line(24, "ΑΡΜΟΔΙΟΤΗΤΑ ΚΓ ΔΟΚΙΜΩΝ ΑΠΟ: 01/02/2020")
        .Line(23.9, "ΙΣΤΟΡΙΚΗ ΑΡΜΟΔΙΟΤΗΤΑ ΚΓ ΠΑΛΑΙΩΝ ΑΠΟ: 01/01/2005 ΕΩΣ: 01/02/2020")
        .Line(265.2, "ΠΑΡΑΠΟΜΠΕΣ")
        .Line(22.5, "ΓΕΩΤΕΜΑΧΙΟ : 990000000201/0/0")
        .Line(22.5, "ΓΕΩΤΕΜΑΧΙΟ : 990000000202/0/0")
        .Line(264.4, "ΔΙΟΡΘΩΣΕΙΣ/ΑΛΛΑΓΕΣ")
        .Line(28.5, "ΑΡΧΙΚΗ ΕΓΓΡΑΦΗ")
        .Line(28.5, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ:").At(385.2, "ΕΜΒΑΔΟΝ:").At(499.1, "1.300", 0.2).At(528.5, "τ.μ.")
        .Line(28.5, "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ")
        .Line(28.5, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ:").At(385.2, "ΕΜΒΑΔΟΝ:").At(499.1, "1.234", 0.2).At(528.5, "τ.μ.")
        .Line(274.5, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ, 7 - 3/3/2021").At(140.5, "ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ", -2.3)
            .At(26.5, "Αριθμός & Ημ/νία Καταχώρισης", -2.5)
        .Line(274.5, "ΠΡΟΪΣΤΑΜΕΝΟΣ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ ΔΟΚΙΜΟΣ ΥΠΑΛΛΗΛΟΣ").At(58.1, "77-3/3/2021", -2.9).At(141, "ΤΡΟΠΗ ΣΕ ΟΡΙΣΤΙΚΗ ΤΗΝ", -3.1)
        .Line(141, "20/7/2021").At(54.5, "ΚΓ ΔΟΚΙΜΩΝ", -0.6)
        .Line(191.2, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ ΑΡΘΡΟΥ 19§2").At(142.2, "Πράξη/εις:", -0.3)
        .Line(142.5, "ΠΑΡΑΤΗΡΗΣΕΙΣ:").At(232.5, "ΑΝΑΠΛΗΡΩΜΑΤΙΚΗ ΣΗΜΕΙΩΣΗ ΔΟΚΙΜΗΣ ΓΙΑ ΤΟΝ")
        .Line(232.5, "ΣΥΝΤΑΚΤΗ ΤΟΥ ΕΓΓΡΑΦΟΥ.")
        .Line(236.4, "ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(26.2, "Οι αρχικές εγγραφές (κείμενο δοκιμής) καθίστανται οριστικές μετά την προθεσμία του νόμου.")
        .Line(24.8, "ΗΜΕΡΟΜΗΝΙΑ ΔΗΜΟΣΙΕΥΣΗΣ: 1/2/2005")
        .Footer(4)
        .Page()
        .Line(24, "ΠΡΟΘΕΣΜΙΑ ΔΙΟΡΘΩΣΗΣ: βλ. νόμο (κείμενο δοκιμής)")
        .Line(253.6, "ΚΥΡΙΟΤΗΤΑ")
        .Line(23.8, "ΠΛΗΡΗΣ")
        .Line(258.7, "ΚΥΡΙΟΣ").At(490.1, "(ΠΟΣΟΣΤΟ:100/100", -0.2).At(555.5, ")", -0.2)
        .Line(26.2, "Επωνυμία Νομικού Προσώπου:", -0.2).At(167, "ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ")
        .Line(26.2, "Είδος Νομικού Προσώπου:", -0.2).At(167, "ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ")
        .Line(26.2, "Έδρα:").At(454.5, "Α.Φ.Μ.:")
        .Line(26.2, "Πράξη Σύστασης & Ημ/νία Δημοσίευσης")
        .Line(24, "Αιτία/-ες Κτήσης:", -0.2).At(90, "ΝΟΜΟΣ")
        .Footer(4)
        .Page()
        .Line(189, "ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ")
        .Line(266.1, "ΚΥΡΙΟΤΗΤΑ")
        .Line(26, "ΜΕΤΑΒΟΛΗ : ΠΛΗΡΗΣ (ΑΡΧΙΚΩΝ ΕΓΓΡΑΦΩΝ)")
        .Line(149, "ΠΛΗΡΗΣ")
        .Line(36.9, "Αριθμός & Ημ/νία Καταχώρισης").At(147.5, "ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ", -2.2).At(376.4, "ΕΤΡΑΠΗ ΣΕ ΟΡΙΣΤΙΚΗ ΤΗΝ 20/7/2021", -2.2)
        .Line(49, "77", 3.4).At(96.3, "03/03/2021", 3.4)
        .Line(56.8, "ΚΓ ΔΟΚΙΜΩΝ", 6.1)
        .Line(200, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ ΑΡΘΡΟΥ 19§2").At(148.2, "Πράξη/εις:", -1.1)
        .Line(193.2, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ, 7 - 3/3/2021").At(147.5, "Έγγραφο:", -0.3)
        .Line(146, "ΠΡΟΪΣΤΑΜΕΝΟΣ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ ΔΟΚΙΜΟΣ ΥΠΑΛΛΗΛΟΣ")
        .Line(147.5, "Παρατηρήσεις:").At(205.8, "ΑΝΑΠΛΗΡΩΜΑΤΙΚΗ ΣΗΜΕΙΩΣΗ ΔΟΚΙΜΗΣ ΓΙΑ ΤΟΝ")
        .Line(205.8, "ΣΥΝΤΑΚΤΗ ΤΟΥ ΕΓΓΡΑΦΟΥ.")
        .Line(173.6, "ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ/ΑΦΑΙΡΟΥΜΕΝΟ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100").At(549.5, ")")
        .Line(230.8, "ΠΟΣΟΣΤΟ")
        .Line(146, "Επωνυμία Νομικού Προσώπου:", -0.2).At(290, "ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ")
        .Line(146, "Είδος Νομικού Προσώπου:", -0.3).At(290, "ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ")
        .Line(146, "Έδρα:").At(446, "Α.Φ.Μ.:")
        .Line(146, "Πράξη Σύστασης & Ημ/νία Δημοσίευσης::")
        .Line(172, "ΔΙΟΡΘΩΤΙΚΗ ΕΓΓΡΑΦΗ/ΠΡΟΣΤΙΘΕΜΕΝΟ").At(481.6, "(ΠΟΣΟΣΤΟ: 100/100").At(549.5, ")")
        .Line(230.8, "ΠΟΣΟΣΤΟ")
        .Line(146, "Ονοματεπώνυμο Φυσικού Προσώπου: ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ")
        .Line(146, "Ονοματεπώνυμο Πατέρα: ΔΟΚΙΜΟΠΟΥΛΟΣ ΠΕΤΡΟΣ")
        .Line(146, "Ονοματεπώνυμο Μητέρας: ΠΑΡΑΔΕΙΓΜΑΤΟΣ ΜΑΡΙΑ")
        .Line(146, "Ημερομηνία & Τόπος Γέννησης: 02/03/1950 Α.Φ.Μ.: " + PersonTax)
        .Line(146, "Διεύθυνση: ΟΔΟΣ ΔΟΚΙΜΗΣ 5 ΔΟΚΙΜΙΟ, Νομός: ΑΤΤΙΚΗΣ")
        .Line(147.2, "Α.Δ.Τ.: ΧΧ000001 04/05/1970 Α.Τ. ΔΟΚΙΜΩΝ")
        .Line(148.2, "ΠΑΡΑΤΗΡΗΣΕΙΣ: ΑΠΟΔΙΔΕΤΑΙ ΠΟΣΟΣΤΟ 100 ΤΟΙΣ ΕΚΑΤΟ -ΠΛΗΡΗ ΚΥΡΙΟΤΗΤΑ- ΣΤΟΝ")
        .Line(228.8, "ΔΟΚΙΜΟΠΟΥΛΟ ΝΙΚΟΛΑΟ ΜΕ ΤΙΤΛΟΥΣ ΚΤΗΣΗΣ ΤΟ ΥΠ . ΑΡΙΘΜ .")
        .Line(228.8, "1111/10-01-1980 ΣΥΜΒΟΛΑΙΟ ΠΩΛΗΣΗΣ ΑΓΡΟΤΙΚΟΥ ΑΚΙΝΗΤΟΥ ΤΟΥ")
        .Line(228.8, "ΤΟΤΕ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΥ ΔΟΚΙΜΙΟΥ ΑΝΔΡΕΑ ΠΑΡΑΔΕΙΓΜΑ ΤΟ")
        .Line(228.8, "ΟΠΟΙΟ ΕΧΕΙ ΝΟΜΙΜΑ ΜΕΤΑΓΡΑΦΕΙ ΣΤΑ ΒΙΒΛΙΑ ΜΕΤΑΓΡΑΦΩΝ ΤΟΥ")
        .Line(228.8, "ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΔΟΚΙΜΙΟΥ ΣΕ ΤΟΜΟ 12 ΚΑΙ ΑΡΙΘΜΟ 34 ΚΑΙ ΤΟ")
        .Line(228.8, "ΥΠ . ΑΡΙΘΜ . 2222/5-6-1981 ΣΥΜΒΟΛΑΙΟ ΓΟΝΙΚΗΣ ΠΑΡΟΧΗΣ ΤΟΥ ΙΔΙΟΥ")
        .Line(228.8, "ΑΝΩ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΥ ΤΟ ΟΠΟΙΟ ΕΧΕΙ ΝΟΜΙΜΑ ΜΕΤΑΓΡΑΦΕΙ ΣΤΑ")
        .Line(228.8, "ΒΙΒΛΙΑ ΜΕΤΑΓΡΑΦΩΝ ΤΟΥ ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΔΟΚΙΜΙΟΥ ΣΕ ΤΟΜΟ 13 ΚΑΙ ΑΡΙΘΜΟ 56.")
        .Line(203, "ΜΕΤΑΓΕΝΕΣΤΕΡΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(188.7, "ΕΓΓΡΑΠΤΕΕΣ ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ")
        .Line(148.5, "ΑΙΤΗΣΗ").At(395.2, "ΑΦΟΡΑ: ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ")
        .Line(34.6, "Αριθμός & Ημ/νία Καταχώρισης").At(145.5, "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", -3.4)
        .Line(49.1, "555", 2.9).At(96.8, "10/10/2018", 2.9)
        .Line(54.8, "ΚΓ ΔΟΚΙΜΩΝ", 3.2)
        .Line(198, "ΑΙΤΗΣΗ ΑΡΘΡΟΥ 19 ΠΑΡ.2").At(146.2, "Πράξη/εις:", -1.2)
        .Line(191.2, "ΑΙΤΗΣΗ - 10/10/2018").At(145.5, "Έγγραφο:", -0.2)
        .Line(144, "ΑΙΤΩΝ ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ")
        .Line(190.3, "ΕΝΑΓΩΝ/ΑΙΤΩΝ/ΑΝΑΚΟΠΤΩΝ/ΠΡΟΣΦΕΥΓΩΝ")
        .Line(144, "Ονοματεπώνυμο Φυσικού Προσώπου: ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ")
        .Line(144, "Ονοματεπώνυμο Πατέρα: ΔΟΚΙΜΟΠΟΥΛΟΣ ΠΕΤΡΟΣ")
        .Line(144, "Ημερομηνία & Τόπος Γέννησης: 02/03/1950 Α.Φ.Μ.: " + PersonTax)
        .Line(144, "Διεύθυνση: ΟΔΟΣ ΔΟΚΙΜΗΣ 5, TK: 10000 ΔΟΚΙΜΙΟ, Νομός: ΑΤΤΙΚΗΣ")
        .Footer(4)
        .Page()
        .Line(146.2, "ΠΑΡΑΤΗΡΗΣΕΙΣ: ΑΙΤΗΣΗ ΔΟΚΙΜΗΣ ΓΙΑ ΤΑ ΟΡΙΑ.")
        .Line(24, "ΑΠΟΦΑΣΗ - ΔΕΧΕΤΑΙ ΟΛΙΚΩΣ : ΑΙΤΗΣΗ 1")
        .Line(34.6, "Αριθμός & Ημ/νία Καταχώρισης").At(145.5, "ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ", -3.4).At(376.1, "ΤΡΟΠΗ ΣΕ ΟΡΙΣΤΙΚΗ ΤΗΝ 20/7/2021", -3.4)
        .Line(49.1, "77", 2.9).At(96.8, "03/03/2021", 2.9)
        .Line(54.8, "ΚΓ ΔΟΚΙΜΩΝ", 2.8)
        .Line(198, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ ΑΡΘΡΟΥ 19§2").At(146.2, "Πράξη/εις:", -1.2)
        .Line(191.2, "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ, 7 - 3/3/2021").At(145.5, "Έγγραφο:", -0.2)
        .Line(144, "ΠΡΟΪΣΤΑΜΕΝΟΣ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ ΔΟΚΙΜΟΣ ΥΠΑΛΛΗΛΟΣ")
        .Line(238.5, "ΔΕΧΕΤΑΙ ΟΛΙΚΩΣ").At(146.2, "Αποτέλεσμα Απόφασης:", -0.5)
        .Line(145.5, "Παρατηρήσεις:").At(203.8, "ΑΝΑΠΛΗΡΩΜΑΤΙΚΗ ΣΗΜΕΙΩΣΗ ΔΟΚΙΜΗΣ.")
        .Footer(4)
        .Segments;

    /// <summary>The diagram (KD) as printed (Alon's real one of 26 Nov, made-up values): the header left, a disclaimer right.</summary>
    private static List<PdfTextLine> Diagram() => new Printed(null)
        .Page()
        .Line(22.8, "ΕΛΛΗΝΙΚΟ ΚΤΗΜΑΤΟΛΟΓΙΟ")
        .Line(22.8, "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ ΔΟΚΙΜΩΝ").At(363.8, "Τα παραγόμενα αρχεία των αποσπασμάτων", -8.4)
        .Line(22.8, "ΝΟΜΟΣ: ΔΟΚΙΜΩΝ OTA: ΔΗΜΟΣ ΔΟΚΙΜΩΝ").At(363.8, "(περιγραφικής και χωρικής) δεν επέχουν θέση", -3.5)
        .Line(22.8, "ΦΥΛΛΟ ΧΑΡΤΙΟΥ: 1:5000 6411-12345 / 1:1000 6411-12346").At(363.8, "οποιαδήποτε νόμιμη χρήση, ούτε αποτελούν", 1.5)
        .Line(22.8, "ΚΩΔΙΚΟΣ ΑΡΙΘΜΟΣ ΕΘΝΙΚΟΥ ΚΤΗΜΑΤΟΛΟΓΙΟΥ: " + Kaek + " / 0 / 0").At(363.8, "αριθμ. (κείμενο δοκιμής) Απόφαση", -0.6)
        .Line(219.4, "ΑΠΟΣΠΑΣΜΑ ΧΩΡΙΚΗΣ ΒΑΣΗΣ")
        .Line(300, Kaek)
        .Line(250, "ΟΔΟΣ 38")
        .Line(13.7, "ΥΠΟΜΝΗΜΑ").At(491.7, "ΚΛΙΜΑΚΑ 1 : 2500", 1)
        .Line(90, "Όριο γεωτεμαχίου")
        .Line(18, "Εμβαδόν γεωτεμαχίου:").At(160.6, "1198 τ.μ.", -0.4)
        .Line(18, "Ελληνικό Γεωδαιτικό Σύστημα Αναφοράς ΕΓΣΑ '87")
        .Line(18, "ΗΜΕΡΟΜΗΝΙΑ ΜΕΤΑΠΤΩΣΗΣ: 01/09/2016 (ΥΑ. δοκιμής):")
        .Line(18, "Ημερομηνία τελευταίας γεωμετρικής μεταβολής: 20/7/2021")
        .Line(18, "Ημερομηνία Εκτύπωσης: 15/11/2026")
        .Segments;

    /// <summary>The summary of 9101/2024 (V1's layout, brief V1 §2.5): the auction with its price.</summary>
    private static readonly string[] AuctionSummary =
    {
        "ΠΕΡΙΛΗΨΗ ΚΑΤΑΧΩΡΙΣΗΣ ΕΓΓΡΑΠΤΕΑΣ ΠΡΑΞΗΣ",
        "1) ΣΤΟΙΧΕΙΑ ΕΓΓΡΑΦΟΥ",
        "ΑΡΙΘΜΟΣ ΕΓΓΡΑΦΟΥ: 9103 ΕΚΔΟΥΣΑ ΑΡΧΗ/ΔΙΚΑΣΤΗΡΙΟ: ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΣ",
        "ΗΜΕΡΟΜΗΝΙΑ: 10/07/2024 ΟΝΟΜ/ΜΟ: ΔΟΚΙΜΑΣΤΗΣ / ΔΟΚΙΜΙ",
        "2) ΕΙΔΟΣ ΕΓΓΡΑΠΤΕΑΣ ΠΡΑΞΗΣ / ΑΝΤΙΚΕΙΜΕΝΙΚΗ ΑΞΙΑ / ΑΞΙΑ ΣΥΝΑΛΛΑΓΗΣ",
        "1) Περίληψη κατακυρωτικής έκθεσης / 300.000,00 / 318000",
        "ΧΩΡΙΚΗ ΜΕΤΑΒΟΛΗ",
        "ΚΑΕΚ 990000000001 / 0 / 0",
        "ΣΤΟΙΧΕΙΑ ΠΡΟΣΩΠΩΝ",
        "ΦΥΣΙΚΟ ΠΡΟΣΩΠΟ ΝΟΜΙΚΟ ΠΡΟΣΩΠΟ",
        "Όνομα / Είδος Νομικού Προσώπου ΕΛΕΝΗ",
        "Επώνυμο / Επωνυμία ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ",
        "Όνομα Πατρός ΝΙΚΟΛΑΟΣ",
        "ΑΦΜ-ΔΟΥ " + PersonTax,
        "Διεύθυνση (Οδός, Αριθμός, ΤΚ, Πόλη) ΟΔΟΣ ΔΟΚΙΜΗΣ, 5, 10000, ΑΘΗΝΑ",
        "Είδος Δικαιώματος ΚΥΡΙΟΤΗΤΑ-ΨΙΛΗ Ποσοστό Δικαιώματος 100 / 100",
        "Ιδιότητα στην Εγγραπτέα Πράξη ΑΠΟΚΤΩΝ",
        "Παρατηρήσεις / Σχόλια ΥΠΕΡΘΕΜΑΤΙΣΤΡΙΑ",
    };

    // ---- the allow-list: the two extracts, exactly ----------------------------------------------------------------------

    [Theory]
    [InlineData("ShowKF=990000000001-0-0")]
    [InlineData("ShowKD=990000000001-0-3")]
    [InlineData("__RequestVerificationToken=CfDJ8Abc_def-123%2B%3D&ShowKF=990000000001-0-0")]
    [InlineData("ShowKD=990000000001-0-0&__RequestVerificationToken=CfDJ8Abc")]
    public void The_extracts_are_allowed_with_exactly_their_forms_body(string body)
    {
        CadastreAllowList.Check("POST", ShowDocs, body);
    }

    [Theory]
    [InlineData("POST", ShowDocs, "")]
    [InlineData("POST", ShowDocs, "ShowKF=99000000000-0-0")]                         // 11 digits
    [InlineData("POST", ShowDocs, "ShowKF=990000000001-0-0&x=1")]                    // another field
    [InlineData("POST", ShowDocs, "ShowKX=990000000001-0-0")]
    [InlineData("POST", ShowDocs, "ShowKF=990000000001-0-0&ShowKD=990000000001-0-0")] // both buttons
    [InlineData("POST", ShowDocs, "__RequestVerificationToken=a&ShowKF=990000000001-0-0&__RequestVerificationToken=b")]
    [InlineData("POST", ShowDocs, "ShowKF=990000000001-0-0&")]
    [InlineData("POST", ShowDocs + "?x=1", "ShowKF=990000000001-0-0")]
    [InlineData("GET", ShowDocs + "?ShowKF=990000000001-0-0", null)]
    [InlineData("POST", "/Professionals/Inquiry/Main/FetchEstates", "ShowKF=990000000001-0-0")]
    [InlineData("POST", "/Professionals/Contracts/Main/ShowDocs", "ShowKF=990000000001-0-0")]
    [InlineData("GET", "/Professionals/Inquiry/Main/SearchByPerson", null)]            // person search: still never
    [InlineData("POST", "/Professionals/Inquiry/Main/FetchPersons", "ShowKF=990000000001-0-0")]
    [InlineData("GET", "/Professionals/Inquiry/Main/SearchByAct", null)]               // act search: still never
    [InlineData("POST", "/Professionals/Inquiry/Main/FetchActs", "ShowKF=990000000001-0-0")]
    public void Anything_else_about_the_extracts_is_refused(string method, string path, string? body)
    {
        Assert.Throws<CadastreBlockedException>(() => CadastreAllowList.Check(method, path, body));
    }

    [Fact]
    public void The_page_script_allows_the_extracts_only_as_their_form_posts_them()
    {
        var script = CadastreAllowList.RequestScript;
        Assert.Contains("/professionals/inquiry/main/showdocs", script);
        Assert.Contains("__RequestVerificationToken=", script);
        Assert.Contains("Show(?:KF|KD)", script);
        Assert.Contains("an extract only as its own form posts it", script);
        Assert.Contains("redirect: 'manual'", script);
        Assert.True(script.IndexOf("if (!ok) blocked", StringComparison.Ordinal) < script.IndexOf("await fetch(", StringComparison.Ordinal));
        Assert.Contains("new TextDecoder('utf-8')", script); // not a PDF: the site's own words come back
    }

    [Fact]
    public void A_document_reply_that_is_not_a_PDF_stops_with_the_sites_own_words()
    {
        var reply = new SiteResponse(200, "https://ktimatologio.gov.gr" + ShowDocs, false, "text/html",
            "<html><body><p>Η υπηρεσία θα χρεωθεί. Συνέχεια;</p></body></html>", null);
        var ex = Assert.Throws<CadastreTroubleException>(() => CadastreReplyCheck.ThrowOnTrouble("POST", ShowDocs, true, reply));
        Assert.Contains("Η υπηρεσία θα χρεωθεί", ex.Message);
    }

    // ---- the extract's form ---------------------------------------------------------------------------------------------

    private static RecordPageData Page(string form) => CadastrePages.ParseRecord(RecordPage("", "", form));
    private static readonly string RecordPath = $"/Professionals/Inquiry/Main/viewResults/{Kaek}-0-0?p=1";

    [Fact]
    public void The_extracts_body_is_what_the_form_itself_would_post()
    {
        Assert.Equal("ShowKF=990000000001-0-0", ExtractRequest.Plan(Page(ExtractForm(0)), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0)!.Body);
        Assert.Equal("ShowKD=990000000001-0-0", ExtractRequest.Plan(Page(ExtractForm(0)), RecordPath, ExtractRequest.Spatial, Kaek, 0, 0)!.Body);

        // An anti-forgery token (unverified, brief V2 §1.1): sent with the button, in the form's order.
        var token = ExtractForm(0, "<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"CfDJ8Made+Up/Token=\">");
        Assert.Equal("__RequestVerificationToken=CfDJ8Made%2BUp%2FToken%3D&ShowKF=990000000001-0-0",
            ExtractRequest.Plan(Page(token), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0)!.Body);

        // No button on the page: nothing to request.
        Assert.Null(ExtractRequest.Plan(Page(""), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0));

        // A harmless script hook is noted for the log, not a reason to stop.
        var hooked = ExtractForm(0, formAttributes: "method=\"post\" onsubmit=\"showLoading()\"");
        Assert.Contains("showLoading", Assert.Single(ExtractRequest.Plan(Page(hooked), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0)!.Notes));
    }

    [Theory]
    [InlineData("<input type=\"hidden\" name=\"ProfileId\" value=\"7\">", "method=\"post\"", "ProfileId")]              // a field we don't know
    [InlineData("<input type=\"text\" name=\"__RequestVerificationToken\" value=\"x\">", "method=\"post\"", "__RequestVerificationToken")] // not hidden
    [InlineData("", "", "method")]                                                                                         // GET
    [InlineData("", "method=\"post\" data-ajax=\"true\"", "AJAX")]
    [InlineData("", "method=\"post\" enctype=\"multipart/form-data\"", "multipart")]
    [InlineData("", "method=\"post\" onsubmit=\"return confirm('Η αναζήτηση χρεώνεται 2 €')\"", "χρεώνεται")]        // a charging notice
    [InlineData("", "method=\"post\" data-confirm=\"Θα χρεωθείτε\"", "χρεωθείτε")]
    public void Anything_unexpected_on_the_form_stops_before_anything_is_sent(string extra, string attributes, string shown)
    {
        var ex = Assert.Throws<CadastreTroubleException>(() =>
            ExtractRequest.Plan(Page(ExtractForm(0, extra, attributes)), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0));
        Assert.Contains(shown, ex.Message);
        Assert.Contains("Nothing was sent", ex.Message);
    }

    [Fact]
    public void A_button_for_another_unit_or_another_action_stops_too()
    {
        Assert.Throws<CadastreTroubleException>(() =>
            ExtractRequest.Plan(Page(ExtractForm(1)), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0)); // the button says /0/1
        var elsewhere = ExtractForm(0).Replace(ShowDocs, "/Professionals/Contracts/Main/ShowDocs");
        Assert.Throws<CadastreTroubleException>(() =>
            ExtractRequest.Plan(Page(elsewhere), RecordPath, ExtractRequest.Descriptive, Kaek, 0, 0));
    }

    // ---- the descriptive extract (KF), read by position --------------------------------------------------------------------

    [Fact]
    public void A_correction_extract_gives_the_property_its_history_and_every_registration()
    {
        // The layout of Alon's real extract of 26 Nov (brief Fixes §2.4), made-up values.
        var x = DescriptiveExtractPdf.Parse(CorrectionExtract());

        Assert.True(x.Readable);
        Assert.Equal(("990000000001/0/0", "ΓΕΩΤΕΜΑΧΙΟ", new DateOnly(2026, 11, 15)), (x.Kaek, x.PropertyKind, x.PrintedDate!.Value));
        Assert.Equal((1234m, (decimal?)null), (x.MeasuredAreaSqm!.Value, x.TitleAreaSqm));
        Assert.Equal("ΔΟΚΙΜΑΣΤΙΚΗ ΘΕΣΗ, 10000, ΔΟΚΙΜΩΝ", x.AddressText); // each value under its header: no street here
        Assert.Equal("ΚΓ ΔΟΚΙΜΩΝ", x.OfficeText);
        Assert.Null(x.RemarksText); // ΠΕΡΙΓΡΑΦΗ is empty; the notary's note of the correction is not the parcel's remarks
        Assert.Null(x.OtText);
        Assert.Equal(new[] { "990000000201/0/0", "990000000202/0/0" }, x.RelatedKaeks); // ΠΑΡΑΠΟΜΠΕΣ

        // ΔΙΟΡΘΩΣΕΙΣ / ΑΛΛΑΓΕΣ: initial 1.300 → corrected 1.234, with the correction's registration and act.
        Assert.Equal((1300m, (decimal?)null), (x.InitialAreaSqm!.Value, x.InitialTitleAreaSqm));
        var change = x.AreaHistory[1];
        Assert.Equal((AreaChangeKind.Correction, 1234m, "77", new DateOnly(2021, 3, 3), "ΚΓ ΔΟΚΙΜΩΝ"),
            (change.Kind, change.AreaSqm!.Value, change.RegNo, change.RegDate!.Value, change.Office));
        Assert.Equal(("ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ", new DateOnly(2021, 7, 20), "ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ ΑΡΘΡΟΥ 19§2"),
            (change.RegStatusText, change.FinalDate!.Value, change.ActText));
        Assert.Equal("ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ, 7 - 3/3/2021", change.DocumentText);
        Assert.Equal("ΑΝΑΠΛΗΡΩΜΑΤΙΚΗ ΣΗΜΕΙΩΣΗ ΔΟΚΙΜΗΣ ΓΙΑ ΤΟΝ ΣΥΝΤΑΚΤΗ ΤΟΥ ΕΓΓΡΑΦΟΥ.", change.RemarksText);

        Assert.Equal(new[] { ExtractSection.Initial, ExtractSection.Correction, ExtractSection.Procedural, ExtractSection.Procedural },
            x.Entries.Select(e => e.Section));

        // ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ: the State, a legal entity, by law; dated by the publication.
        var initial = x.Entries[0];
        Assert.Equal(("ΚΥΡΙΟΤΗΤΑ ΠΛΗΡΗΣ", "ΝΟΜΟΣ", new DateOnly(2005, 2, 1)), (initial.RightText, initial.CauseText, initial.RegDate!.Value));
        var state = Assert.Single(initial.Persons);
        Assert.Equal(("ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ", true, "ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ", "100/100", PartyRole.Other),
            (state.Name, state.EntityLabel, state.EntityTypeText, state.ShareText, state.Role));

        // ΔΙΟΡΘΩΣΕΙΣ ΑΡΧΙΚΗΣ ΕΓΓΡΑΦΗΣ: 77 / 03-03-2021, made final 20-07-2021; the State removed, a person added with every detail.
        var correction = x.Entries[1];
        Assert.Equal(("77", new DateOnly(2021, 3, 3), "ΚΓ ΔΟΚΙΜΩΝ", "ΠΡΟΣΩΡΙΝΗ ΚΑΤΑΧΩΡΙΣΗ", new DateOnly(2021, 7, 20)),
            (correction.RegNo, correction.RegDate!.Value, correction.Office, correction.RegStatusText, correction.FinalDate!.Value));
        Assert.Equal(("ΚΥΡΙΟΤΗΤΑ ΠΛΗΡΗΣ", "ΜΕΤΑΒΟΛΗ : ΠΛΗΡΗΣ (ΑΡΧΙΚΩΝ ΕΓΓΡΑΦΩΝ)"), (correction.RightText, correction.HeadingText));
        Assert.Equal(("ΑΠΟΦΑΣΗ ΠΡΟΪΣΤΑΜΕΝΟΥ ΚΓ ΑΡΘΡΟΥ 19§2", "7", new DateOnly(2021, 3, 3)), (correction.ActText, correction.DeedNo, correction.DeedDate!.Value));
        Assert.Equal("ΠΡΟΪΣΤΑΜΕΝΟΣ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΓΡΑΦΕΙΟΥ ΔΟΚΙΜΟΣ ΥΠΑΛΛΗΛΟΣ", correction.IssuerText);
        Assert.Equal(new[] { PartyRole.Removed, PartyRole.Added }, correction.Persons.Select(p => p.Role));
        Assert.Equal(("ΕΛΛΗΝΙΚΟ ΔΗΜΟΣΙΟ", true), (correction.Persons[0].Name, correction.Persons[0].EntityLabel));
        var added = correction.Persons[1];
        Assert.Equal(("ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ", "100/100", PersonTax, false), (added.Name, added.ShareText, added.TaxId, added.EntityLabel));
        Assert.Equal(("ΔΟΚΙΜΟΠΟΥΛΟΣ ΠΕΤΡΟΣ", "ΠΑΡΑΔΕΙΓΜΑΤΟΣ ΜΑΡΙΑ", new DateOnly(1950, 3, 2)),
            (added.Details.FatherName, added.Details.MotherName, added.Details.BirthDate!.Value));
        Assert.Equal(("ΧΧ000001", new DateOnly(1970, 5, 4), "Α.Τ. ΔΟΚΙΜΩΝ"), (added.Details.IdCardNumber, added.Details.IdCardDate!.Value, added.Details.IdCardAuthority));
        Assert.Equal("ΟΔΟΣ ΔΟΚΙΜΗΣ 5 ΔΟΚΙΜΙΟ, Νομός: ΑΤΤΙΚΗΣ", added.Address);
        Assert.Equal("ΠΛΗΡΗΣ", added.Details.RightType);

        // The two acquisition titles the correction cites, with the old registry's volume and number.
        Assert.Equal(new[]
        {
            new TitleCitation("1111", new DateOnly(1980, 1, 10), "ΣΥΜΒΟΛΑΙΟ ΠΩΛΗΣΗΣ ΑΓΡΟΤΙΚΟΥ ΑΚΙΝΗΤΟΥ", "ΑΝΔΡΕΑ ΠΑΡΑΔΕΙΓΜΑ", "ΔΟΚΙΜΙΟΥ",
                "ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΔΟΚΙΜΙΟΥ", "12", "34"),
            new TitleCitation("2222", new DateOnly(1981, 6, 5), "ΣΥΜΒΟΛΑΙΟ ΓΟΝΙΚΗΣ ΠΑΡΟΧΗΣ", "ΑΝΔΡΕΑ ΠΑΡΑΔΕΙΓΜΑ", "ΔΟΚΙΜΙΟΥ",
                "ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΔΟΚΙΜΙΟΥ", "13", "56"),
        }, correction.Citations);
        Assert.Contains("ΑΝΑΠΛΗΡΩΜΑΤΙΚΗ ΣΗΜΕΙΩΣΗ", correction.RemarksText); // both of the entry's remarks are the entry's
        Assert.Contains("ΣΕ ΤΟΜΟ 13 ΚΑΙ ΑΡΙΘΜΟ 56.", correction.RemarksText);

        // ΕΓΓΡΑΠΤΕΕΣ ΔΙΑΔΙΚΑΣΤΙΚΕΣ ΠΡΑΞΕΙΣ: the application, its applicant; then the decision, accepted in full.
        var application = x.Entries[2];
        Assert.Equal(("555", new DateOnly(2018, 10, 10), "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ", "ΑΙΤΗΣΗ ΑΡΘΡΟΥ 19 ΠΑΡ.2", "ΑΙΤΗΣΗ ΑΦΟΡΑ: ΑΡΧΙΚΕΣ ΕΓΓΡΑΦΕΣ"),
            (application.RegNo, application.RegDate!.Value, application.RegStatusText, application.ActText, application.HeadingText));
        Assert.Null(application.IssuerText); // "ΑΙΤΩΝ <name>" above the block is no issuer
        var applicant = Assert.Single(application.Persons);
        Assert.Equal((PartyRole.Applicant, "ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ", PersonTax), (applicant.Role, applicant.Name, applicant.TaxId));
        Assert.Equal("ΑΙΤΗΣΗ ΔΟΚΙΜΗΣ ΓΙΑ ΤΑ ΟΡΙΑ.", application.RemarksText); // continued on the next page

        var decision = x.Entries[3];
        Assert.Equal(("77", "ΔΕΧΕΤΑΙ ΟΛΙΚΩΣ", "ΑΠΟΦΑΣΗ - ΔΕΧΕΤΑΙ ΟΛΙΚΩΣ : ΑΙΤΗΣΗ 1", new DateOnly(2021, 7, 20)),
            (decision.RegNo, decision.ResultText, decision.HeadingText, decision.FinalDate!.Value));
        Assert.Empty(decision.Persons);

        // No price and no sale anywhere.
        Assert.Null(x.LastSale);
        Assert.DoesNotContain(x.Entries, e => e.IsSale || e.Price is not null);
    }

    [Fact]
    public void The_current_owner_by_the_extracts_history_is_the_added_person_not_the_removed_State()
    {
        var holders = DescriptiveExtractPdf.Parse(CorrectionExtract()).CurrentHolders();

        var owner = Assert.Single(holders);
        Assert.Equal(("ΔΟΚΙΜΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ", "100/100", PartyRole.Added, PersonTax), (owner.Name, owner.ShareText, owner.Role, owner.TaxId));

        // A sale: the buyer instead of the seller.
        var sale = DescriptiveExtractPdf.Parse(PlotExtract()).CurrentHolders();
        Assert.Equal("ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ ΕΛΕΝΗ", Assert.Single(sale).Name);
    }

    [Fact]
    public void A_plots_descriptive_extract_gives_the_property_the_OT_and_every_registration()
    {
        // The layout the V2 brief describes (made up), its labels written with the spaces some text layers insert.
        var x = DescriptiveExtractPdf.Parse(PlotExtract());

        Assert.True(x.Readable);
        Assert.Equal(("990000000001/0/0", "ΓΕΩΤΕΜΑΧΙΟ"), (x.Kaek, x.PropertyKind));
        Assert.Equal((1200.50m, 1198.20m), (x.TitleAreaSqm!.Value, x.MeasuredAreaSqm!.Value));
        Assert.Equal(("Ο.Τ. 18", "18"), (x.RemarksText, x.OtText));
        Assert.Equal("ΚΓ ΔΟΚΙΜΩΝ", x.OfficeText);
        Assert.Equal("ΟΔΟΣ ΔΟΚΙΜΗΣ 12, ΚΑΤΩ ΔΟΚΙΜΑΣΤΙΚΗ ΘΕΣΗ, 10000, ΔΟΚΙΜΩΝ", x.AddressText);
        Assert.Equal((1200.00m, AreaChangeKind.Later, 1198.20m, "40", "Ο.Τ. 18"),
            (x.InitialAreaSqm!.Value, x.AreaHistory[1].Kind, x.AreaHistory[1].AreaSqm!.Value, x.AreaHistory[1].RegNo, x.AreaHistory[1].RemarksText));
        Assert.Equal(new[] { ExtractSection.Initial, ExtractSection.Later, ExtractSection.Servitude }, x.Entries.Select(e => e.Section));
        Assert.Equal(("ΑΝΑΔΑΣΜΟΣ", new DateOnly(2010, 2, 1), "100000005"), (x.Entries[0].CauseText, x.Entries[0].RegDate!.Value, x.Entries[0].Persons[0].TaxId));

        var auction = x.Entries[1];
        Assert.Equal(("ΚΥΡΙΟΤΗΤΑ ΨΙΛΗ", "9101", 2024, new DateOnly(2024, 7, 18)), (auction.RightText, auction.RegNo, auction.RegYear!.Value, auction.RegDate!.Value));
        Assert.Equal(("ΚΓ ΔΟΚΙΜΩΝ", "ΟΡΙΣΤΙΚΗ ΚΑΤΑΧΩΡΙΣΗ"), (auction.Office, auction.RegStatusText));
        Assert.Equal(("ΠΩΛΗΣΗ ΔΙΑ ΠΛΕΙΣΤΗΡΙΑΣΜΟΥ", ActType.Auction), (auction.ActText, auction.ActTypeCode));
        Assert.Equal(("9103", new DateOnly(2024, 7, 10)), (auction.DeedNo, auction.DeedDate!.Value));
        Assert.Equal("ΔΟΚΙΜΑΣΤΗΣ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΣ, ΔΟΚΙΜΙ", auction.IssuerText);
        Assert.Null(auction.Price); // no price on the extract (brief §1.2): it comes from the summary

        Assert.Equal(2, auction.Persons.Count);
        var before = auction.Persons[0];
        Assert.Equal((PartyRole.Transferor, "ΠΑΛΑΙΟΠΟΥΛΟΣ ΑΝΔΡΕΑΣ", "100000005", "ΠΑΛΑΙΟΠΟΥΛΟΣ ΓΕΩΡΓΙΟΣ"),
            (before.Role, before.Name, before.TaxId, before.Details.FatherName));
        var buyer = auction.Persons[1];
        Assert.Equal((PartyRole.Acquirer, "100/100", "ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ ΕΛΕΝΗ", PersonTax), (buyer.Role, buyer.ShareText, buyer.Name, buyer.TaxId));
        Assert.Equal(("ΑΓΟΡΑΣΤΟΠΟΥΛΟΣ ΝΙΚΟΛΑΟΣ", "ΔΟΚΙΜΗ ΜΑΡΙΑ"), (buyer.Details.FatherName, buyer.Details.MotherName));
        Assert.Equal((new DateOnly(1970, 1, 1), "ΑΘΗΝΑ"), (buyer.Details.BirthDate!.Value, buyer.Details.BirthPlace));
        Assert.Equal(("ΧΧ000000", new DateOnly(2001, 3, 2), "Τ.Α. ΔΟΚΙΜΩΝ"), (buyer.Details.IdCardNumber, buyer.Details.IdCardDate!.Value, buyer.Details.IdCardAuthority));
        Assert.Equal("ΟΔΟΣ ΔΟΚΙΜΗΣ 5, 10000 ΑΘΗΝΑ", buyer.Address);
        Assert.False(buyer.EntityLabel);

        var usufruct = x.Entries[2];
        Assert.Equal(("ΕΠΙΚΑΡΠΙΑ", "9102"), (usufruct.RightText, usufruct.RegNo));
        Assert.Equal((PartyRole.Other, "ΔΟΚΙΜΟΠΟΥΛΟΣ ΠΕΤΡΟΣ", "100000006"), (usufruct.Persons[0].Role, usufruct.Persons[0].Name, usufruct.Persons[0].TaxId));

        // The summary to read: the newest later registration that is a sale or an auction.
        Assert.Same(auction, x.LastSale);
    }

    [Fact]
    public void A_flats_extract_reads_the_areas_from_a_table_and_never_takes_an_OT_from_a_change()
    {
        var x = DescriptiveExtractPdf.Parse(FlatExtract(1));

        Assert.Equal(("990000000001/0/1", "ΟΡΙΖΟΝΤΙΟΣ ΙΔΙΟΚΤΗΣΙΑ"), (x.Kaek, x.PropertyKind));
        Assert.Equal((85.20m, 84.90m), (x.TitleAreaSqm!.Value, x.MeasuredAreaSqm!.Value));
        Assert.Equal("ΔΙΑΜΕΡΙΣΜΑ Α1", x.RemarksText);
        Assert.Null(x.OtText); // "Ο.Τ. 18Α" is a change's own remark (brief Fixes §2.1: never an entry's)
        var sale = Assert.Single(x.Entries);
        Assert.Equal((ActType.Sale, "31", new DateOnly(2024, 3, 28)), (sale.ActTypeCode, sale.RegNo, sale.DeedDate!.Value));
        var company = sale.Persons[1];
        Assert.Equal(("ΔΟΚΙΜΑΣΤΙΚΗ ΑΝΩΝΥΜΗ ΕΤΑΙΡΕΙΑ", true, CompanyTax, "ΑΘΗΝΑ", "ΑΝΩΝΥΜΗ ΕΤΑΙΡΕΙΑ"),
            (company.Name, company.EntityLabel, company.TaxId, company.Details.BirthPlace, company.EntityTypeText));
    }

    [Fact]
    public void An_extract_whose_layout_is_not_the_known_one_counts_as_a_scan()
    {
        Assert.False(DescriptiveExtractPdf.Parse(Lines("ΑΙΙΟΣΙΙΑΣΜΑ ΙΙΕΡΙΓΡΑΦΙΚΗΣ", "KAEK 9 9 0 0")).Readable); // no heading (a scan's OCR-less text)
        Assert.False(DescriptiveExtractPdf.Parse(Lines("ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ", "κάτι άλλο")).Readable);   // the heading, nothing we know
        Assert.False(DescriptiveExtractPdf.Read(Encoding.ASCII.GetBytes("%PDF-1.4 not really a pdf")).Readable);
    }

    [Theory]
    [InlineData("ΜΕ ΤΙΤΛΟ ΚΤΗΣΗΣ ΤΟ ΥΠ . ΑΡΙΘΜ . 123 / 1-2-1975 ΣΥΜΒΟΛΑΙΟ ΑΓΟΡΑΠΩΛΗΣΙΑΣ ΤΗΣ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΥ ΔΟΚΙΜΙΟΥ ΕΛΕΝΗΣ ΔΟΚΙΜΗ " +
                "ΠΟΥ ΜΕΤΑΓΡΑΦΗΚΕ ΣΤΟ ΥΠΟΘΗΚΟΦΥΛΑΚΕΙΟΥ ΔΟΚΙΜΙΟΥ ΣΕ ΤΟΜΟ 9 ΑΡΙΘΜΟ 87", "123", "ΣΥΜΒΟΛΑΙΟ ΑΓΟΡΑΠΩΛΗΣΙΑΣ", "ΕΛΕΝΗΣ ΔΟΚΙΜΗ", "9", "87")]
    [InlineData("ΤΟ ΥΠ'ΑΡΙΘΜ. 45/03/04/1990 ΣΥΜΒΟΛΑΙΟ ΓΟΝΙΚΗΣ ΠΑΡΟΧΗΣ ΤΟΥ ΣΥΜΒΟΛΑΙΟΓΡΑΦΟΥ ΔΟΚΙΜΙΟΥ ΠΕΤΡΟΥ ΔΟΚΙΜΟΥ, ΤΟΜΟΣ 10 ΑΡ. 11",
                "45", "ΣΥΜΒΟΛΑΙΟ ΓΟΝΙΚΗΣ ΠΑΡΟΧΗΣ", "ΠΕΤΡΟΥ ΔΟΚΙΜΟΥ", "10", "11")]
    public void A_cited_title_gives_its_deed_notary_volume_and_number(string text, string deed, string kind, string notary, string volume, string number)
    {
        var c = Assert.Single(DescriptiveExtractPdf.Citations(text));
        Assert.Equal((deed, kind, notary, "ΔΟΚΙΜΙΟΥ", volume, number), (c.DeedNo, c.KindText, c.NotaryName, c.NotaryTown, c.Volume, c.EntryNumber));
        Assert.NotNull(c.DeedDate);
        Assert.Empty(DescriptiveExtractPdf.Citations("ΧΩΡΙΣ ΤΙΤΛΟΥΣ"));
    }

    /// <summary>A real PDF (made here, made-up text) through PdfPig: labels and values drawn apart on one line, the KAEK under its label.</summary>
    [Fact]
    public void A_descriptive_extract_PDF_is_read_from_its_text_layer()
    {
        var fontPath = new[] { @"C:\Windows\Fonts\arial.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }
            .FirstOrDefault(File.Exists);
        if (fontPath is null) { return; } // no font with Greek letters on this machine

        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var f = b.AddTrueTypeFont(File.ReadAllBytes(fontPath));
        var page = b.AddPage(595, 842);
        void Text(double x, double y, string text, double size = 7) => page.AddText(text, size, new UglyToad.PdfPig.Core.PdfPoint(x, y), f);

        Text(24, 767, "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ ΔΟΚΙΜΩΝ");
        Text(372, 767, "ΚΑΕΚ");
        Text(372, 749.8, "99 000 00 00 001 / 0 / 0");
        Text(207, 719, "ΑΠΟΣΠΑΣΜΑ ΠΕΡΙΓΡΑΦΙΚΗΣ ΒΑΣΗΣ");
        Text(247, 640, "ΓΕΩΤΕΜΑΧΙΟ");
        Text(24, 598, "ΕΜΒΑΔΟΝ ΤΙΤΛΟΥ:");
        Text(336, 598, "ΕΜΒΑΔΟΝ:");
        Text(480, 598, "1.198,20 τ.μ.");
        Text(22, 553, "ΠΑΡΑΤΗΡΗΣΕΙΣ:");
        Text(232, 553, "Ο.Τ. 18");
        Text(265, 492, "ΠΑΡΑΠΟΜΠΕΣ");
        Text(22, 477, "ΓΕΩΤΕΜΑΧΙΟ : 990000000201/0/0");
        Text(300, 700, "Ε", 48); // a watermark letter
        Text(387, 34, "ΗΜΕΡΟΜΗΝΙΑ ΕΚΤΥΠΩΣΗΣ: 15/11/2026");

        var x = DescriptiveExtractPdf.Read(b.Build());

        Assert.True(x.Readable);
        Assert.Equal(("990000000001/0/0", 1198.20m, "18", "ΔΟΚΙΜΩΝ"), (x.Kaek, x.MeasuredAreaSqm!.Value, x.OtText, x.OfficeText));
        Assert.Equal(new[] { "990000000201/0/0" }, x.RelatedKaeks);
        Assert.Equal(new DateOnly(2026, 11, 15), x.PrintedDate);
    }

    [Theory]
    [InlineData("Ο.Τ. 18", "18")]
    [InlineData("ΕΝΤΟΣ ΟΤ 205 ΤΟΥ ΣΧΕΔΙΟΥ", "205")]
    [InlineData("Ο.Τ.: 18Α", "18Α")]
    [InlineData("O.T. 7", "7")]          // Latin letters
    [InlineData("ΟΤΙ 5 ΜΕΤΡΑ", null)]
    [InlineData("ΚΟΤ 5", null)]
    [InlineData("ΧΩΡΙΣ ΑΡΙΘΜΟ", null)]
    public void The_OT_number_in_the_remarks(string remarks, string? ot)
    {
        Assert.Equal(ot, DescriptiveExtractPdf.OtOf(remarks));
    }

    // ---- the spatial extract (KD) ---------------------------------------------------------------------------------------

    [Fact]
    public void The_diagram_gives_its_header_its_area_scale_and_dates()
    {
        var d = SpatialExtractPdf.Parse(Diagram());

        Assert.True(d.Readable);
        Assert.Equal((Kaek + "/0/0", "ΔΟΚΙΜΩΝ", "ΔΟΚΙΜΩΝ", "ΔΗΜΟΣ ΔΟΚΙΜΩΝ", "1:5000 6411-12345 / 1:1000 6411-12346"),
            (d.Kaek, d.OfficeText, d.Prefecture, d.Municipality, d.MapSheet));
        Assert.Equal((1198m, "1:2500"), (d.AreaSqm!.Value, d.Scale));
        Assert.Equal((new DateOnly(2016, 9, 1), new DateOnly(2021, 7, 20), new DateOnly(2026, 11, 15)),
            (d.TransitionDate!.Value, d.LastGeometryChangeDate!.Value, d.PrintedDate!.Value));

        // The other wording seen (ΦΥΛΛΟ ΧΑΡΤΟΥ, ΚΑΕΚ, "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ:"), one line each.
        var older = SpatialExtractPdf.Parse(Lines("ΑΠΟΣΠΑΣΜΑ ΚΤΗΜΑΤΟΛΟΓΙΚΟΥ ΔΙΑΓΡΑΜΜΑΤΟΣ", "ΚΤΗΜΑΤΟΛΟΓΙΚΟ ΓΡΑΦΕΙΟ: ΔΟΚΙΜΩΝ",
            "ΝΟΜΟΣ: ΔΟΚΙΜΩΝ ΟΤΑ: ΔΗΜΟΣ ΔΟΚΙΜΩΝ", "ΦΥΛΛΟ ΧΑΡΤΟΥ: 6411/7 ΚΑΕΚ: " + Kaek, "ΥΠΟΜΝΗΜΑ ΚΛΙΜΑΚΑ 1 : 1000"));
        Assert.Equal((Kaek, "ΔΟΚΙΜΩΝ", "6411/7", "1:1000"), (older.Kaek, older.OfficeText, older.MapSheet, older.Scale));
        Assert.False(SpatialExtractPdf.Parse(Lines("ΟΔΟΣ 38", "990000000002")).Readable); // a drawing without its heading
    }

    // ---- one KAEK through the pipeline (fake site, real allow-list and checks) ------------------------------------------

    /// <summary>The site as the tests need it; a POST to ShowDocs is answered by its body. Records every request it gets.</summary>
    private sealed class FakeSite : ICadastreTransport
    {
        public readonly Dictionary<string, SiteResponse> Replies = new();
        public readonly List<string> Sent = new();

        private static string Key(string method, string path, string? body) => method + " " + path + (path == ShowDocs ? " " + body : "");

        public Task<SiteResponse> SendAsync(string method, string path, string? body, bool expectPdf)
        {
            Sent.Add(Key(method, path, body));
            return Task.FromResult(Replies.TryGetValue(Key(method, path, body), out var r) ? r
                : new SiteResponse(404, "https://ktimatologio.gov.gr" + path, false, "text/html", "<html>not found</html>", null));
        }

        public void Html(string method, string path, string html) =>
            Replies[Key(method, path, null)] = new SiteResponse(200, "https://ktimatologio.gov.gr" + path.Split('?')[0], false, "text/html; charset=utf-8", html, null);

        public void Pdf(string method, string path, string? body, string marker) =>
            Replies[Key(method, path, body)] = new SiteResponse(200, "https://ktimatologio.gov.gr" + path, false, "application/pdf", null,
                Encoding.ASCII.GetBytes("%PDF-" + marker), "attachment; filename=made-up.pdf");
    }

    private sealed class Pacer : IRequestPacer
    {
        public Task WaitTurnAsync(CancellationToken ct) => Task.CompletedTask;
        public void Done() { }
    }

    private const string Search = "POST /Professionals/Inquiry/Main/FetchEstates";
    private static string Record(int h) => $"GET /Professionals/Inquiry/Main/viewResults/{Kaek}-0-{h}?p=1";
    private static string Kf(int h) => $"POST {ShowDocs} ShowKF={Kaek}-0-{h}";
    private static string Kd(int h) => $"POST {ShowDocs} ShowKD={Kaek}-0-{h}";

    /// <summary>A KAEK with the given units, each with its record page, extract form and extract; the plot has the auction's summary.</summary>
    private static (FakeSite Site, CadastreFetcher Fetcher) Kaek_(int[] units, bool readableExtracts = true)
    {
        var site = new FakeSite();
        site.Html("POST", "/Professionals/Inquiry/Main/FetchEstates", Estates(units));
        foreach (var h in units)
        {
            var owners = h == 0
                ? Owner(PersonTax, "ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ", "ΕΛΕΝΗ", "ΝΙΚΟΛΑΟΣ", "1 / 1")
                : Owner(CompanyTax, "ΔΟΚΙΜΑΣΤΙΚΗ ΑΝΩΝΥΜΗ ΕΤΑΙΡΕΙΑ", "", "", "1 / 1");
            var docs = h == 0
                ? Doc("↳ 9101/2024 ΔΟΚΙΜΩΝ (ΠΕΡΙΛΗΨΗ ΕΓΓΡΑΠΤΕΑΣ ΠΡΑΞΗΣ)", "a3", 0) + Doc("↳ 9102/2024 ΔΟΚΙΜΩΝ (ΠΕΡΙΛΗΨΗ ΕΓΓΡΑΠΤΕΑΣ ΠΡΑΞΗΣ)", "a4", 0) +
                  Doc("↳ 9101/2024 ΔΟΚΙΜΩΝ (ΑΙΤΗΣΗ ΚΑΤΑΧΩΡΙΣΗΣ)", "a5", 0) + Doc("ΣΥΜΒΟΛΑΙΟΓΡΑΦΙΚΟ ΕΓΓΡΑΦΟ 9009 - 25-07-1898", "f1", 0)
                : Doc($"↳ 31/2024 ΔΟΚΙΜΩΝ (ΠΕΡΙΛΗΨΗ ΕΓΓΡΑΠΤΕΑΣ ΠΡΑΞΗΣ)", "a1", h);
            site.Html("GET", $"/Professionals/Inquiry/Main/viewResults/{Kaek}-0-{h}?p=1", RecordPage(owners, docs, ExtractForm(h)));
            site.Pdf("POST", ShowDocs, $"ShowKF={Kaek}-0-{h}", "kf" + h);
            site.Pdf("POST", ShowDocs, $"ShowKD={Kaek}-0-{h}", "kd");
        }

        site.Pdf("GET", Scans("a3", 0), null, "auction");
        site.Pdf("GET", Scans("a4", 0), null, "never-read");
        site.Pdf("GET", Scans("a1", 1), null, "flat-sale");
        var fetcher = new CadastreFetcher(new GuardedCadastreSite(site, new Pacer(), TestLocation.Allowed()),
            readSummary: b => Encoding.ASCII.GetString(b) switch
            {
                "%PDF-auction" => SummaryPdf.Parse(Lines(AuctionSummary)),
                "%PDF-flat-sale" => SummaryPdf.Parse(Lines(AuctionSummary.Select(l => l
                    .Replace("1) Περίληψη κατακυρωτικής έκθεσης / 300.000,00 / 318000", "1) Αγοραπωλησία / 60.000,00 / 90000")
                    .Replace("ΚΑΕΚ 990000000001 / 0 / 0", "ΚΑΕΚ 990000000001 / 0 / 1")).ToArray())),
                var other => throw new InvalidOperationException("unexpected summary " + other),
            },
            readExtract: b => !readableExtracts ? DescriptiveExtractData.Unreadable : Encoding.ASCII.GetString(b) switch
            {
                "%PDF-kf0" => DescriptiveExtractPdf.Parse(PlotExtract()),
                var kf => DescriptiveExtractPdf.Parse(FlatExtract(int.Parse(kf["%PDF-kf".Length..]))),
            },
            readDiagram: b => Encoding.ASCII.GetString(b) == "%PDF-kd" ? SpatialExtractPdf.Parse(Diagram()) : throw new InvalidOperationException("unexpected diagram"));
        return (site, fetcher);
    }

    [Fact]
    public async Task A_plot_costs_five_requests_in_this_order_and_keeps_three_documents()
    {
        var (site, fetcher) = Kaek_(new[] { 0 });

        var got = await fetcher.FetchAsync(Kaek, default);

        Assert.Equal(new[] { Search, Record(0), Kf(0), Kd(0), "GET " + Scans("a3", 0) }, site.Sent);
        Assert.Equal(new[] { (DocumentKind.DescriptiveExtract, (string?)null), (DocumentKind.SpatialExtract, null), (DocumentKind.Summary, "9101") },
            got.Documents.Select(d => (d.Kind, d.RegNo)));
        Assert.All(got.Documents, d => Assert.Equal((0, 0), (d.UnitV, d.UnitH)));

        var unit = Assert.Single(got.Record.Units);
        Assert.Equal((1198.20m, "18", ExtractStatus.Read, "ΓΕΩΤΕΜΑΧΙΟ", "1:5000 6411-12345 / 1:1000 6411-12346"),
            (unit.MeasuredAreaSqm!.Value, unit.OtText, unit.ExtractStatus, unit.PropertyKind, unit.MapSheet));
        Assert.Null(unit.RelatedKaeks); // the diagram's neighbours are not in its text; this extract has no ΠΑΡΑΠΟΜΠΕΣ
        Assert.Equal((1198m, "1:2500", new DateOnly(2021, 7, 20), 1200.00m), (unit.DiagramAreaSqm!.Value, unit.DiagramScale, unit.LastGeometryChangeDate!.Value, unit.InitialAreaSqm!.Value));
        Assert.Equal(("Later", 1198.20m), (unit.AreaChanges[0].Kind, unit.AreaChanges[0].AreaSqm!.Value));
        Assert.Equal(1200.50m, unit.TitleAreaSqm);

        // The owner: the record page's row, filled from the extract (parents, birth, ID card, address) - nothing dropped.
        var owner = Assert.Single(unit.Owners);
        Assert.Equal(("Person", PersonTax, "ΟΔΟΣ ΔΟΚΙΜΗΣ 5, 10000 ΑΘΗΝΑ"), (owner.Kind, owner.TaxId, owner.Address));
        Assert.Equal(("ΝΙΚΟΛΑΟΣ", "ΔΟΚΙΜΗ ΜΑΡΙΑ", new DateOnly(1970, 1, 1), "ΧΧ000000"), (owner.Details.FatherName, owner.Details.MotherName,
            owner.Details.BirthDate!.Value, owner.Details.IdCardNumber));
        Assert.Equal(("ΨΙΛΗ", PersonSource.RecordPage), (owner.Details.RightType, owner.Details.Source));

        // The price and objective value from the summary; the extract's registrations kept as Extract acts.
        var auction = Assert.Single(unit.Acts, a => a.Source == ActSource.Summary && a.ActTypeCode == ActType.Auction);
        Assert.Equal((318000m, 300000m, "9101", 2024), (auction.TransactionValue!.Value, auction.ObjectiveValue!.Value, auction.RegNo, auction.RegYear!.Value));
        var fromExtract = unit.Acts.Where(a => a.Source == ActSource.Extract).ToList();
        Assert.Equal(3, fromExtract.Count);
        Assert.Equal((ExtractSection.Later, new DateOnly(2024, 7, 18)), (fromExtract[1].Section, fromExtract[1].RegDate!.Value));
        Assert.Equal(PersonTax, fromExtract[1].Parties[1].TaxId);
        Assert.Contains(unit.Acts, a => a.Source == ActSource.RecordTitle); // the f item, kind and date
    }

    [Fact]
    public async Task A_building_reads_each_unit_up_to_the_cap_and_the_diagram_once()
    {
        var (site, fetcher) = Kaek_(new[] { 0, 1, 2 });

        var got = await fetcher.FetchAsync(Kaek, 2, default);

        // units × 2 + 3: the search, two units' record and extract, the plot's diagram once, the newest sale's summary.
        Assert.Equal(new[] { Search, Record(0), Kf(0), Record(1), Kf(1), Kd(0), "GET " + Scans("a3", 0) }, site.Sent);
        Assert.Single(site.Sent, s => s.Contains("ShowKD", StringComparison.Ordinal));
        Assert.Equal(new[] { CadastreStatus.Found, CadastreStatus.Found, CadastreStatus.NotRead }, got.Record.Units.Select(u => u.Status));
        var over = got.Record.Units[2];
        Assert.Equal(("2", 85.20m), (over.FloorText, over.TitleAreaSqm!.Value)); // the search row is kept
        Assert.Empty(over.Owners);
        Assert.Equal(1, got.Documents.Count(d => d.Kind == DocumentKind.SpatialExtract));

        // "All" reads every unit (and still one diagram).
        var (all, allFetcher) = Kaek_(new[] { 0, 1, 2 });
        var every = await allFetcher.FetchAsync(Kaek, null, default);
        Assert.Equal(7 + 2, all.Sent.Count);
        Assert.DoesNotContain(every.Record.Units, u => u.Status == CadastreStatus.NotRead);
        Assert.Single(all.Sent, s => s.Contains("ShowKD", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreadable_extract_falls_back_to_the_newest_summaries_until_a_sale()
    {
        var (site, fetcher) = Kaek_(new[] { 0 }, readableExtracts: false);
        // V1's way: newest first is 9102 (not a sale), then 9101 (the auction).
        site.Pdf("GET", Scans("a4", 0), null, "auction");

        var got = await fetcher.FetchAsync(Kaek, default);

        Assert.Equal(new[] { Search, Record(0), Kf(0), Kd(0), "GET " + Scans("a4", 0) }, site.Sent);
        var unit = Assert.Single(got.Record.Units);
        Assert.Equal(ExtractStatus.NeedsOcr, unit.ExtractStatus);
        Assert.DoesNotContain(unit.Acts, a => a.Source == ActSource.Extract);
        Assert.Equal(318000m, Assert.Single(unit.Acts, a => a.Source == ActSource.Summary).TransactionValue);
        // The unreadable extract is stored all the same (marked unreadable); the summary that gave the price is the evidence.
        Assert.Equal(new[] { (DocumentKind.DescriptiveExtract, false), (DocumentKind.SpatialExtract, true), (DocumentKind.Summary, true) },
            got.Documents.Select(d => (d.Kind, d.TextReadable)));
    }

    [Fact]
    public async Task No_records_means_not_operating_and_no_document_is_requested()
    {
        var site = new FakeSite();
        site.Html("POST", "/Professionals/Inquiry/Main/FetchEstates", "<div id=\"GridEstates\">Δεν βρέθηκαν εγγραφές</div>");

        var got = await new CadastreFetcher(new GuardedCadastreSite(site, new Pacer(), TestLocation.Allowed())).FetchAsync(Kaek, default);

        Assert.Equal((CadastreStatus.NotOperating, 0), (got.Record.Status, got.Record.Units.Count));
        Assert.Equal(new[] { Search }, site.Sent);
        Assert.Empty(got.Documents);
    }

    [Theory]
    [InlineData("html")]
    [InlineData("other-kaek")]
    [InlineData("charging-hook")]
    public async Task Anything_unexpected_about_an_extract_stops_the_run(string trouble)
    {
        var (site, fetcher) = Kaek_(new[] { 0 });
        switch (trouble)
        {
            case "html": // a page instead of the PDF (e.g. a charging notice): its words are shown
                site.Replies[Kf(0)] = new SiteResponse(200, "https://ktimatologio.gov.gr" + ShowDocs, false, "text/html",
                    "<html><body>Δεν έχετε ενεργοποιήσει τη λειτουργία χρέωσης</body></html>", null);
                break;
            case "other-kaek": // the extract is about another property
                fetcher = new CadastreFetcher(new GuardedCadastreSite(site, new Pacer(), TestLocation.Allowed()),
                    readExtract: _ => DescriptiveExtractPdf.Parse(PlotExtract().Select(s => s with { Text = s.Text.Replace("99 000 00 00 001 / 0 / 0", "99 000 00 00 077 / 0 / 0") }).ToList()));
                break;
            default:
                site.Html("GET", $"/Professionals/Inquiry/Main/viewResults/{Kaek}-0-0?p=1",
                    RecordPage("", "", ExtractForm(0, formAttributes: "method=\"post\" onsubmit=\"return confirm('Θα χρεωθείτε')\"")));
                break;
        }

        var ex = await Assert.ThrowsAsync<CadastreTroubleException>(() => fetcher.FetchAsync(Kaek, default));

        if (trouble == "html") Assert.Contains("Δεν έχετε ενεργοποιήσει τη λειτουργία χρέωσης", ex.Message);
        if (trouble == "other-kaek") Assert.Contains("990000000077/0/0", ex.Message);
        if (trouble == "charging-hook") Assert.DoesNotContain(site.Sent, s => s.Contains("ShowKF", StringComparison.Ordinal)); // never sent
        Assert.DoesNotContain(site.Sent, s => s.Contains("ShowKD", StringComparison.Ordinal));
    }

    // ---- a run: the record first, then its documents --------------------------------------------------------------------

    private sealed class Panel : IRecordsPanel
    {
        public readonly List<string> Lines = new();
        public Task StatusAsync(string text) { Lines.Add("status: " + text); return Task.CompletedTask; }
        public Task LogAsync(string text, string kind = "") { Lines.Add(kind + ": " + text); return Task.CompletedTask; }
        public Task ProgressAsync(RecordsProgress progress) => Task.CompletedTask;
        public Task FinishedAsync(string text) => Task.CompletedTask;
    }

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "nadlan-records-v2-test-" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public async Task A_run_stores_each_document_against_its_units_row_after_the_record()
    {
        var (site, _) = Kaek_(new[] { 0, 1 });
        var sink = new CadastreRecordsImporterTests.Sink();
        var folder = TempFolder();
        var run = new RecordsRun(new GuardedCadastreSite(site, new Pacer(), TestLocation.Allowed()), TestLocation.Allowed(), sink, new Panel(), TextWriter.Null, folder,
            readSummary: b => Encoding.ASCII.GetString(b) == "%PDF-auction" ? SummaryPdf.Parse(Lines(AuctionSummary)) : throw new InvalidOperationException(),
            readExtract: b => Encoding.ASCII.GetString(b) == "%PDF-kf0" ? DescriptiveExtractPdf.Parse(PlotExtract()) : DescriptiveExtractPdf.Parse(FlatExtract(1)),
            readDiagram: _ => SpatialExtractPdf.Parse(Diagram()));

        var summary = await run.RunAsync(new[] { Kaek }, default);

        Assert.StartsWith("Done: 1 of 1", summary);
        Assert.Contains("4 document(s) stored", summary);
        var saved = Assert.Single(sink.Saved);
        Assert.Equal(new[] { DocumentKind.DescriptiveExtract, DocumentKind.DescriptiveExtract, DocumentKind.SpatialExtract, DocumentKind.Summary },
            sink.Uploaded.Select(u => u.Doc.Kind));
        Assert.Equal(new long[] { 101, 102, 101, 101 }, sink.Uploaded.Select(u => u.FetchId)); // each to its unit's row (the sink numbers them 101, 102)
        var log = await File.ReadAllTextAsync(Directory.GetFiles(folder).Single());
        Assert.Contains("Documents", log);
        Assert.DoesNotContain("ΑΓΟΡΑΣΤΟΠΟΥΛΟΥ", log); // the local log has no names
        Assert.DoesNotContain(PersonTax, log);
        Directory.Delete(folder, true);
    }

    [Fact]
    public async Task A_document_GreekPlot_does_not_store_stops_the_run()
    {
        var (site, _) = Kaek_(new[] { 0 });
        var sink = new CadastreRecordsImporterTests.Sink { RefuseUpload = "HTTP 503: File storage is not configured." };
        var run = new RecordsRun(new GuardedCadastreSite(site, new Pacer(), TestLocation.Allowed()), TestLocation.Allowed(), sink, new Panel(), TextWriter.Null, TempFolder(),
            readSummary: _ => SummaryPdf.Parse(Lines(AuctionSummary)), readExtract: _ => DescriptiveExtractPdf.Parse(PlotExtract()),
            readDiagram: _ => SpatialExtractPdf.Parse(Diagram()));

        var summary = await run.RunAsync(new[] { Kaek, "990000000002" }, default);

        Assert.Contains("was not stored", summary);
        Assert.Contains("File storage is not configured", summary);
        Assert.DoesNotContain(site.Sent, s => s.Contains("990000000002", StringComparison.Ordinal)); // the next KAEK is never asked
    }
}
