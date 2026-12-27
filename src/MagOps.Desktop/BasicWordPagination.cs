using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace MagOps.Desktop;

// Only use on the newly staged copy. Never connect to the user's running Word session.
internal static class BasicWordPagination
{
    public static bool Available => Type.GetTypeFromProgID("Word.Application") != null;

    public static void Update(string file) => Render(file, null);

    public static int UpdateAndExportPdf(string file, string pdf)
    {
        if (!Path.GetFullPath(pdf).Equals(Path.ChangeExtension(Path.GetFullPath(file), ".pdf"), StringComparison.OrdinalIgnoreCase)
            || File.Exists(pdf) || Directory.Exists(pdf))
            throw new IOException("PDF 应保存在本次 Word 暂存目录，不能覆盖已有文件。");
        return Render(file, pdf);
    }

    private static int Render(string file, string? pdf)
    {
        int pages = 0;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { pages = UpdateCore(file, pdf); }
            catch (Exception ex) { error = ex; }
        })
        { IsBackground = true, Name = "MagOps · 更新 Word 目录" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return pages;
    }

    private static int UpdateCore(string file, string? pdf)
    {
        var type = Type.GetTypeFromProgID("Word.Application") ?? throw new InvalidOperationException("本机未检测到 Word。");
        object instance = Activator.CreateInstance(type) ?? throw new InvalidOperationException("无法启动 Word 分页。");
        dynamic app = instance;
        object? documents = null, document = null, tables = null, table = null;
        bool owned = false;
        try
        {
            documents = app.Documents;
            if (app.Visible || ((dynamic)documents).Count > 0)
                throw new InvalidOperationException("无法创建独立的 Word 实例，保留当前窗口不变。");
            owned = true;
            app.DisplayAlerts = 0;
            app.AutomationSecurity = 3;
            document = ((dynamic)documents).Open(FileName: Path.GetFullPath(file), ConfirmConversions: false,
                ReadOnly: false, AddToRecentFiles: false, Visible: false, OpenAndRepair: false, NoEncodingDialog: true);
            dynamic doc = document;
            tables = doc.TablesOfContents;
            if (doc.ReadOnly || ((dynamic)tables).Count != 1)
                throw new InvalidDataException("暂存文档只读或目录域有变动，请检查工作稿。");
            table = ((dynamic)tables)[1];
            doc.Repaginate();
            ((dynamic)table).Update();
            doc.Repaginate();
            ((dynamic)table).UpdatePageNumbers();
            // A field refresh alone does not always mark the document dirty in Word.
            // Force persistence, then let the package reader verify every cached page number.
            doc.Saved = false;
            doc.Save();
            if (pdf == null) return 0;
            const int wdStatisticPages = 2, wdExportFormatPDF = 17, wdExportCreateHeadingBookmarks = 1;
            int pages = doc.ComputeStatistics(wdStatisticPages);
            doc.ExportAsFixedFormat(OutputFileName: Path.GetFullPath(pdf), ExportFormat: wdExportFormatPDF,
                OpenAfterExport: false, IncludeDocProps: false, CreateBookmarks: wdExportCreateHeadingBookmarks,
                DocStructureTags: true);
            return pages;
        }
        catch (COMException ex)
        {
            if (pdf != null) throw new InvalidOperationException("本次 Word 分页或 PDF 导出失败。可取消同时输出 PDF 后重试。\n" + ex.Message, ex);
            throw new InvalidOperationException("Word 分页失败。可取消自动更新并保存审阅稿，打开后在 Word 中更新整个目录。\n" + ex.Message, ex);
        }
        finally
        {
            Release(table);
            Release(tables);
            try { if (document != null) ((dynamic)document).Close(0); } catch (COMException) { }
            Release(document);
            Release(documents);
            try { if (owned) app.Quit(0); } catch (COMException) { }
            Release(instance);
        }
    }

    private static void Release(object? instance)
    {
        if (instance != null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
    }
}
