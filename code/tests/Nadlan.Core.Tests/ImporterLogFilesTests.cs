using System.Text;
using Nadlan.KaekImporter.Cadastre;
using Nadlan.KaekImporter.Import;

namespace Nadlan.Core.Tests;

/// <summary>
/// The importer's CSV logs: Documents\Nadlan\KAEK imports, or the importer's own folder when Windows refuses Documents (the PC in
/// Greece, 2026-11-30: "Could not find file ...\Documents\Nadlan\KAEK imports\kaek-records-....csv" - the log was lost).
/// A folder that can't be made (a file sits at its path) stands in for the refusal.
/// </summary>
public sealed class ImporterLogFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nadlan-logfiles-test-" + Guid.NewGuid().ToString("N")[..8]);

    public ImporterLogFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>A path under an existing file: Directory.CreateDirectory refuses it with an IOException.</summary>
    private string Refusing()
    {
        var file = Path.Combine(_root, "not-a-folder");
        File.WriteAllText(file, "x");
        return Path.Combine(file, "KAEK imports");
    }

    [Fact]
    public async Task The_log_goes_to_the_folder_asked_for_with_a_BOM_for_Excel()
    {
        var folder = Path.Combine(_root, "docs");
        var path = await LogFiles.WriteAsync(folder, "a.csv", "ΚΑΕΚ,1\r\n", Path.Combine(_root, "fallback"));

        Assert.Equal(Path.Combine(folder, "a.csv"), path);
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal("ΚΑΕΚ,1\r\n", Encoding.UTF8.GetString(bytes[3..]));
        Assert.False(Directory.Exists(Path.Combine(_root, "fallback")));
    }

    [Fact]
    public async Task When_the_folder_refuses_the_log_goes_to_the_fallback_folder()
    {
        var fallback = Path.Combine(_root, "fallback");
        var path = await LogFiles.WriteAsync(Refusing(), "b.csv", "x", fallback);

        Assert.Equal(Path.Combine(fallback, "b.csv"), path);
        Assert.Equal("x", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task When_both_refuse_the_caller_hears_it()
    {
        await Assert.ThrowsAnyAsync<IOException>(() => LogFiles.WriteAsync(Refusing(), "c.csv", "x", Refusing()));
    }

    [Fact]
    public void The_fallback_is_the_importers_own_folder_not_Documents()
    {
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LogFiles.FallbackFolder, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("Nadlan", "KAEK imports"), LogFiles.FallbackFolder, StringComparison.Ordinal);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), LogFiles.DefaultFolder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_records_run_whose_Documents_folder_refuses_still_writes_its_log()
    {
        var fallback = Path.Combine(_root, "fallback");
        var console = new StringWriter();
        var run = new RecordsRun(new NoSite(), TestLocation.Allowed(), new NoSink(), new NoPanel(), console, Refusing(), logFallbackFolder: fallback);

        await run.RunAsync(Array.Empty<string>(), default);

        var log = Assert.Single(Directory.GetFiles(fallback, "kaek-records-*.csv"));
        Assert.StartsWith("Time (UTC),KAEK,Result", (await File.ReadAllTextAsync(log)).TrimStart('﻿'));
        Assert.DoesNotContain("Could not write the records log", console.ToString());
    }

    [Fact]
    public async Task A_polygon_report_whose_Documents_folder_refuses_goes_to_the_fallback_folder()
    {
        var fallback = Path.Combine(_root, "fallback");
        var path = await new ImportReport().WriteCsvAsync(new DateTime(2026, 11, 30, 13, 22, 8), Refusing(), fallback);

        Assert.Equal(Path.Combine(fallback, "kaek-import-20261130-132208.csv"), path);
        Assert.StartsWith("KAEK,Result", (await File.ReadAllTextAsync(path)).TrimStart('﻿'));
    }

    private sealed class NoSite : ICadastreSite
    {
        public Task<SiteResponse> RequestAsync(string method, string path, string? body, bool expectPdf, CancellationToken ct) =>
            throw new InvalidOperationException("no request in this test");
    }

    private sealed class NoSink : IRecordsSink
    {
        public Task<RecordSaved> SaveAsync(CadastreRecordDto record, CancellationToken ct) => throw new InvalidOperationException("nothing to save");
        public Task<string?> UploadAsync(long cadastreFetchId, FetchedDocument document, CancellationToken ct) => throw new InvalidOperationException("nothing to upload");
    }

    private sealed class NoPanel : IRecordsPanel
    {
        public Task StatusAsync(string text) => Task.CompletedTask;
        public Task LogAsync(string text, string kind = "") => Task.CompletedTask;
        public Task ProgressAsync(RecordsProgress progress) => Task.CompletedTask;
        public Task FinishedAsync(string text) => Task.CompletedTask;
    }
}
