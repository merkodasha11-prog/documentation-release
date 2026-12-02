using System.Runtime.InteropServices;

namespace ReleaseBuilder.Engine;

internal sealed class OfficeExporter : IDisposable
{
    private object? word;
    private object? excel;
    private readonly Action<string> log;
    public OfficeExporter(Action<string> log) => this.log = log;

    public void WordToPdf(string source, string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        word ??= Create("Word.Application", "Microsoft Word");
        dynamic app = word; app.Visible = false; app.DisplayAlerts = 0; app.AutomationSecurity = 3;
        object? opened = null;
        try
        {
            log("Word → PDF: " + Path.GetFileName(source));
            opened = ComCall(() => (object)app.Documents.Open(FileName: source, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false, Visible: false));
            dynamic doc = opened;
            ComCall(() => { doc.ExportAsFixedFormat(OutputFileName: output, ExportFormat: 17, OpenAfterExport: false, OptimizeFor: 0, Item: 0, CreateBookmarks: 1); return true; });
            RequirePdf(output);
        }
        finally { if (opened is not null) { try { ((dynamic)opened).Close(SaveChanges: 0); } finally { Release(opened); } } }
    }

    public void ExcelToPdf(string source, string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        excel ??= Create("Excel.Application", "Microsoft Excel");
        dynamic app = excel; app.Visible = false; app.DisplayAlerts = false; app.AskToUpdateLinks = false; app.AutomationSecurity = 3;
        object? opened = null;
        try
        {
            log("Excel → PDF: " + Path.GetFileName(source));
            opened = ComCall(() => (object)app.Workbooks.Open(Filename: source, UpdateLinks: 0, ReadOnly: true, IgnoreReadOnlyRecommended: true, AddToMru: false));
            dynamic book = opened;
            ComCall(() => { book.ExportAsFixedFormat(Type: 0, Filename: output, Quality: 0, IncludeDocProperties: true, IgnorePrintAreas: false, OpenAfterPublish: false); return true; });
            RequirePdf(output);
        }
        finally { if (opened is not null) { try { ((dynamic)opened).Close(SaveChanges: false); } finally { Release(opened); } } }
    }

    internal static T ComCall<T>(Func<T> action)
    {
        for (var i = 0; ; i++)
        {
            try { return action(); }
            catch (COMException ex) when (i < 40 && ex.HResult is unchecked((int)0x80010001) or unchecked((int)0x8001010A))
            { Thread.Sleep(250); }
        }
    }
    private static object Create(string progId, string label)
    {
        var type = Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException(label + " не установлен или не зарегистрирован.");
        return ComCall(() => Activator.CreateInstance(type)!) ?? throw new InvalidOperationException("Не удалось открыть " + label);
    }
    internal static void RequirePdf(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < 5) throw new InvalidOperationException("Экспорт не создал PDF: " + path);
        using var stream = File.OpenRead(path); var signature = new byte[5]; stream.ReadExactly(signature);
        if (System.Text.Encoding.ASCII.GetString(signature) != "%PDF-") throw new InvalidOperationException("Вместо PDF получен другой файл: " + path);
    }
    internal static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    public void Dispose()
    {
        if (word is not null) { try { dynamic app = word; if (app.Documents.Count == 0) app.Quit(SaveChanges: 0); } catch { /* Do not terminate unrelated documents. */ } finally { Release(word); word = null; } }
        if (excel is not null) { try { dynamic app = excel; if (app.Workbooks.Count == 0) app.Quit(); } catch { } finally { Release(excel); excel = null; } }
    }
}
