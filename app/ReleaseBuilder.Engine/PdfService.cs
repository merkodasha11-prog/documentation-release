using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using ReleaseBuilder.Core;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using PigPage = UglyToad.PdfPig.Content.Page;
using PigWord = UglyToad.PdfPig.Content.Word;

namespace ReleaseBuilder.Engine;

internal sealed record PdfPart(ReleaseBlock Block, string Path);
public sealed record StampPreviewPage(int PdfPage,string Key,string Name,double Width,double Height,StampPosition Position);
public sealed record StampPreview(string Pdf,IReadOnlyList<StampPreviewPage> Pages,IReadOnlyList<int>? FixedPages=null);

internal static class PdfService
{
    private static double Mm(double value) => value * 72 / 25.4;
    public static int Count(string path)
    {
        OfficeExporter.RequirePdf(path);
        using var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        if (pdf.PageCount == 0) throw new InvalidOperationException("Пустой PDF: " + path);
        return pdf.PageCount;
    }
    public static void MergeRaw(IEnumerable<string> inputs, string output)
    {
        using var combined = new PdfDocument();
        foreach (var input in inputs)
        {
            using var pdf = PdfReader.Open(input, PdfDocumentOpenMode.Import);
            foreach (var page in pdf.Pages) combined.AddPage(page);
        }
        if (combined.PageCount == 0) throw new InvalidOperationException("В графической части нет страниц.");
        combined.Save(output);
    }

    public static int Assemble(IReadOnlyList<PdfPart> parts, string output, ReleaseOptions options, bool signal, bool addVersion, string version, DateTime versionDate, Action<string> log, CancellationToken cancellation, Stage? stage = null)
    {
        using var combined = new PdfDocument();
        combined.Info.Title = options.Code;
        combined.Info.Creator = "Выпуск документации";
        int? folioOffset = null;
        foreach (var part in parts)
        {
            cancellation.ThrowIfCancellationRequested();
            using var imported = PdfReader.Open(part.Path, PdfDocumentOpenMode.Import);
            PigDocument? textDocument = null;
            try { textDocument = PigDocument.Open(part.Path); }
            catch (Exception ex) { log("Текст PDF не распознан для служебных отметок: " + Path.GetFileName(part.Path) + ". " + ex.Message); }
            try
            {
                var start = combined.PageCount;
                foreach (var sourcePage in imported.Pages)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var sourceIndex = combined.PageCount - start;
                    var page = combined.AddPage(sourcePage);
                    var pigPage = textDocument is not null && sourceIndex < textDocument.NumberOfPages ? textDocument.GetPage(sourceIndex + 1) : null;
                    var words = Words(pigPage);
                    var skipExistingGraph = part.Block.Kind == BlockKind.Graphics && options.ReadyGraphicsAlreadyFormatted;
                    using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                    var width = page.Width.Point; var height = page.Height.Point;
                    // PDFsharp uses the unrotated media box for overlay coordinates.
                    if (page.Rotate is not (0 or 90 or 180 or 270)) throw new InvalidOperationException("Необычный поворот страницы в " + part.Path);
                    // AutoCAD can store a landscape sheet as a portrait media box
                    // with /Rotate=270. Place overlays in visible-page coordinates.
                    switch(page.Rotate)
                    {
                        case 90: graphics.TranslateTransform(0,height); graphics.RotateTransform(-90); (width,height)=(height,width); break;
                        case 180: graphics.TranslateTransform(width,height); graphics.RotateTransform(180); break;
                        case 270: graphics.TranslateTransform(width,0); graphics.RotateTransform(90); (width,height)=(height,width); break;
                    }
                    if (options.NumberPages && part.Block.Kind is BlockKind.Graphics or BlockKind.Vr or BlockKind.Svr)
                    {
                        // The cover is excluded from the count, not from the physical PDF.
                        // Keep counting through already formatted graphics and on into VR/SVR.
                        folioOffset ??= options.FirstGraphicsNumber == 0 ? 0 : options.FirstGraphicsNumber - (combined.PageCount - 1);
                        if (!skipExistingGraph && options.ShouldNumber(part.Block.Kind, stage))
                            DrawNumber(graphics, width, combined.PageCount - 1 + folioOffset.Value, options, pigPage, log);
                    }
                    if (!skipExistingGraph && signal && part.Block.Kind is not (BlockKind.Vr or BlockKind.Svr))
                    {
                        var text = string.Join(" ", words.Select(w => w.Text));
                        if (!Regex.IsMatch(text, @"Сигнальный\s+экземпляр", RegexOptions.IgnoreCase)) DrawSignal(graphics, width, height, part.Block, sourceIndex, options);
                    }
                    if (addVersion && part.Block.Kind == BlockKind.Word && Regex.IsMatch(part.Block.Name, "облож|титул", RegexOptions.IgnoreCase))
                        DrawVersion(graphics, page, words, options, version, versionDate);
                }
                if (combined.PageCount > start) combined.Outlines.Add(part.Block.Name, combined.Pages[start], true);
            }
            finally { textDocument?.Dispose(); }
        }
        if (combined.PageCount == 0) throw new InvalidOperationException("Сборка не содержит страниц.");
        var expectedPages=combined.PageCount;
        combined.Save(output);
        var count = Count(output);
        if (count != expectedPages) throw new InvalidOperationException("Не совпало число страниц после сохранения PDF.");
        return count;
    }

    private static IReadOnlyList<PigWord> Words(PigPage? page)
    {
        if (page is null) return [];
        try { return page.GetWords().ToArray(); } catch { return []; }
    }
    internal static XRect? FindNumberCell(PigPage? page)
    {
        if (page is null) return null;
        var candidates = new List<XRect>();
        // PdfPig paths already include the page's /Rotate and crop-box transform.
        foreach (var path in page.Paths.Where(p => p.IsStroked))
        foreach (var subpath in path)
        {
            if (!subpath.IsClosed()) continue;
            var lines = subpath.Commands.OfType<UglyToad.PdfPig.Core.PdfSubpath.Line>().ToArray();
            if (!subpath.IsDrawnAsRectangle && (lines.Length is < 3 or > 4 || lines.Any(l => Math.Abs(l.From.X - l.To.X) > 0.2 && Math.Abs(l.From.Y - l.To.Y) > 0.2))) continue;
            if (subpath.GetBoundingRectangle() is not { } box) continue;
            var rect = new XRect(box.Left, page.Height - box.Top, box.Width, box.Height);
            if (rect.Width < Mm(7) || rect.Width > Mm(18) || rect.Height < Mm(4) || rect.Height > Mm(12)) continue;
            if (rect.Top < 0 || rect.Top > Mm(20) || page.Width - rect.Right < 0 || page.Width - rect.Right > Mm(20)) continue;
            candidates.Add(rect);
        }
        // Near-identical duplicate strokes describe the same cell; two distinct cells are ambiguous.
        var ordered = candidates.OrderBy(r => r.Top + page.Width - r.Right).ToArray();
        if (ordered.Length == 0 || ordered.Skip(1).Any(r => Math.Abs(r.X-ordered[0].X) > 1 || Math.Abs(r.Y-ordered[0].Y) > 1)) return null;
        return ordered[0];
    }

    private static void DrawNumber(XGraphics gfx, double pageWidth, int number, ReleaseOptions options, PigPage? page, Action<string> log)
    {
        var existing = FindNumberCell(page);
        var rect = existing ?? new XRect(pageWidth - Mm(options.NumberRightMm + 9), Mm(options.NumberTopMm), Mm(9), Mm(5));
        // Add only the numeral. Never draw a box or cover the original frame/content.
        gfx.DrawString(number.ToString(), NumberingFont.Create(options.NumberHeightMm), XBrushes.Black, rect, XStringFormats.Center);
        log($"Лист {number}: " + (existing is not null ? "готовая ячейка" : "поле по отступам") + $" ({rect.X * 25.4 / 72:F1}; {rect.Y * 25.4 / 72:F1} мм).");
    }
    internal static string StampKey(ReleaseBlock block,int pageIndex)=>block.Kind+":"+Path.GetFileName(block.Source).ToUpperInvariant()+":"+pageIndex;
    internal static StampPreview PreviewStamps(IReadOnlyList<PdfPart> parts,string preview,ReleaseOptions options)
    {
        var pages=new List<StampPreviewPage>(); var number=0;
        var fixedPages=new List<int>();
        using var text=PigDocument.Open(preview);
        foreach(var part in parts)
        {
            using var pdf=PdfReader.Open(part.Path,PdfDocumentOpenMode.Import);
            for(var i=0;i<pdf.PageCount;i++)
            {
                number++;
                if(part.Block.Kind is BlockKind.Vr or BlockKind.Svr || part.Block.Kind==BlockKind.Graphics&&options.ReadyGraphicsAlreadyFormatted) continue;
                if(Regex.IsMatch(string.Join(" ",Words(text.GetPage(number)).Select(p=>p.Text)),@"Сигнальный\s+экземпляр",RegexOptions.IgnoreCase))
                {fixedPages.Add(number);continue;}
                var page=pdf.Pages[i]; var width=page.Width.Point;var height=page.Height.Point;
                if(page.Rotate%180!=0) (width,height)=(height,width);
                var rect=SignalRectangle(width,height,part.Block,i,options,false);
                pages.Add(new(number,StampKey(part.Block,i),part.Block.Name+" — стр. "+(i+1),width,height,new((rect.X+rect.Width/2)/width,(rect.Y+rect.Height/2)/height)));
            }
        }
        return new(preview,pages,fixedPages);
    }
    private static XRect SignalRectangle(double width,double height,ReleaseBlock block,int pageIndex,ReleaseOptions options,bool strict=true)
    {
        var w = SignalStampLayout.Width; var h = SignalStampLayout.Height;
        if(options.StampPositions.TryGetValue(StampKey(block,pageIndex),out var position))
        {
            var rect=new XRect(width*position.CenterX-w/2,height*position.CenterY-h/2,w,h);
            if(!double.IsFinite(rect.X)||!double.IsFinite(rect.Y)||rect.Left<0||rect.Top<0||rect.Right>width||rect.Bottom>height)
            {
                if(strict)throw new InvalidOperationException("Штамп выходит за границы листа. Проверьте его положение в окне расстановки.");
                return new XRect(Math.Clamp(double.IsFinite(rect.X)?rect.X:0,0,width-w),Math.Clamp(double.IsFinite(rect.Y)?rect.Y:0,0,height-h),w,h);
            }
            return rect;
        }
        double x, y;
        if (block.Kind==BlockKind.Word)
        {
            x = width - Mm(options.StampRightMm) - w;
            y = height - Mm(pageIndex == 0 ? 56 : options.StampBottomMm) - h;
        }
        else
        {
            // KЖ2: next to the left edge of the standard 185 mm title block.
            x = width - Mm(options.StampRightMm + 185 + 7) - w;
            y = height - Mm(7) - h;
            if (x < Mm(25)) { x = width - Mm(options.StampRightMm) - w; y = height - Mm(options.StampBottomMm + 55) - h; }
        }
        x = Math.Max(Mm(5), x); y = Math.Max(Mm(5), y);
        return new XRect(x,y,w,h);
    }
    private static void DrawSignal(XGraphics gfx,double width,double height,ReleaseBlock block,int pageIndex,ReleaseOptions options)
    {
        var rect=SignalRectangle(width,height,block,pageIndex,options);
        var frame = SignalStampColors.Rgb(options.StampFrameColor); var text = SignalStampColors.Rgb(options.StampTextColor);
        gfx.DrawRectangle(new XPen(XColor.FromArgb(frame.R, frame.G, frame.B), 0.6), rect);
        var textBrush = new XSolidBrush(XColor.FromArgb(text.R, text.G, text.B));
        var layout = SignalStampLayout.Create(options.StampText);
        var font = new XFont("Times New Roman", layout.FontSize, XFontStyleEx.Bold);
        for (var i = 0; i < layout.Lines.Count; i++)
            if (layout.Lines[i] != "") gfx.DrawString(layout.Lines[i], font, textBrush,
                new XRect(rect.X + SignalStampLayout.Padding, rect.Y + layout.Top + i * layout.LineHeight, SignalStampLayout.TextWidth, layout.LineHeight), XStringFormats.Center);
    }
    private static void DrawVersion(XGraphics gfx, PdfPage page, IReadOnlyList<PigWord> words, ReleaseOptions options, string version, DateTime date)
    {
        var old = words.FirstOrDefault(w => w.Text.Contains("верси", StringComparison.OrdinalIgnoreCase));
        double y;
        if (old is not null)
        {
            var row = words.Where(w => Math.Abs(w.BoundingBox.Bottom - old.BoundingBox.Bottom) < 5).ToArray();
            var left = row.Min(w => w.BoundingBox.Left); var right = row.Max(w => w.BoundingBox.Right);
            var top = page.Height.Point - row.Max(w => w.BoundingBox.Top);
            var bottom = page.Height.Point - row.Min(w => w.BoundingBox.Bottom);
            gfx.DrawRectangle(XBrushes.White, new XRect(left - 3, top - 2, right - left + 6, bottom - top + 4));
            y = top;
        }
        else if (options.VersionTopMm > 0) y = Mm(options.VersionTopMm);
        else
        {
            var normalized = options.Code.Replace("-", "").Replace(".", "");
            var anchor = words.FirstOrDefault(w => w.Text.Replace("-", "").Replace("–", "").Replace(".", "").Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if (anchor is null) throw new InvalidOperationException("На титульной странице не найден шифр для размещения версии. В параметрах оформления задайте высоту версии от верхнего края или выключите её добавление.");
            y = page.Height.Point - anchor.BoundingBox.Bottom + Mm(options.VersionOffsetMm);
        }
        if (y < 0 || y > page.Height.Point - Mm(10)) throw new InvalidOperationException("Положение версии выходит за пределы титульной страницы.");
        gfx.DrawString($"(версия {version} от {date:dd.MM.yyyy} г.)", new XFont("Times New Roman", 11, XFontStyleEx.Bold), XBrushes.Black,
            new XRect(Mm(15), y, page.Width.Point - Mm(30), Mm(6)), XStringFormats.TopCenter);
    }
}
