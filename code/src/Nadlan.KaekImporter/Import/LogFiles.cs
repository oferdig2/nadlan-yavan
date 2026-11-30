using System.Text;

namespace Nadlan.KaekImporter.Import;

/// <summary>
/// Where the importer's CSV reports and logs go: Documents\Nadlan\KAEK imports, or - when Windows refuses to write there
/// (Defender's "Controlled folder access" blocking an unknown app, a OneDrive-held Documents folder; seen on the PC in
/// Greece 2026-11-30: "Could not find file ...\Documents\Nadlan\KAEK imports\kaek-records-....csv") - the importer's own
/// folder under %LOCALAPPDATA%, which those protections leave alone. The caller says where the file went.
/// </summary>
public static class LogFiles
{
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Nadlan", "KAEK imports");

    public static string FallbackFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nadlan", "KAEK imports");

    /// <summary>
    /// Writes <paramref name="content"/> (UTF-8 with BOM, so Excel opens the Greek text) as <paramref name="fileName"/> in
    /// <paramref name="folder"/> (default <see cref="DefaultFolder"/>), else in <paramref name="fallbackFolder"/> (default
    /// <see cref="FallbackFolder"/>). Returns the path written. Throws only when both places refuse.
    /// </summary>
    public static async Task<string> WriteAsync(string? folder, string fileName, string content, string? fallbackFolder = null)
    {
        try
        {
            return await WriteInAsync(folder ?? DefaultFolder, fileName, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return await WriteInAsync(fallbackFolder ?? FallbackFolder, fileName, content);
        }
    }

    private static async Task<string> WriteInAsync(string folder, string fileName, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }
}
