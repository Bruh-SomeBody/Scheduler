using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Export;

/// <summary>Экспорт в PDF: каждый класс (учитель) — отдельный лист A4, готовый к печати.</summary>
public static class PdfExporter
{
    private const string Font = "Segoe UI";
    private const string Ink = "#1E293B";
    private const string Muted = "#64748B";
    private const string Line = "#CBD5E1";
    private const string HeadBg = "#F1F5F9";

    static PdfExporter()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        // Шрифты Windows (Segoe UI/Arial с кириллицей); при их отсутствии — встроенный Lato.
        QuestPDF.Settings.UseSystemFonts = true;
        QuestPDF.Settings.ThrowOnMissingFontFamilies = false;
    }

    public static int Export(Project p, ExportOptions o, string path)
    {
        var doc = Build(p, o, out var pages);
        doc.GeneratePdf(path);
        return pages;
    }

    public static IDocument Build(Project p, ExportOptions o, out int pageCount) =>
        Build(p, o, TimetableBuilder.Sheets(p, o).ToList(), o.IncludeOverview ? TimetableBuilder.Overview(p) : [], out pageCount);

    internal static IDocument Build(Project p, ExportOptions o, List<TimetableSheet> sheets, List<OverviewDay> overview, out int pageCount)
    {
        if (sheets.Count == 0 && overview.Count == 0)
            throw new InvalidOperationException(L.T("Нечего экспортировать: не выбраны классы или учителя."));
        var generated = DateTime.Now;
        var pages = 0;

        foreach (var day in overview) pages += (day.Classes.Count + 9) / 10;
        pageCount = sheets.Count + pages;
        return Document.Create(doc =>
        {
            foreach (var s in sheets)
                doc.Page(page => ComposeSheet(page, s, o, p, generated));
            foreach (var day in overview)
            {
                const int perPage = 10;
                for (var start = 0; start < day.Classes.Count; start += perPage)
                {
                    var from = start;
                    doc.Page(page => ComposeOverview(page, day, from, Math.Min(perPage, day.Classes.Count - from), o, p, generated));
                }
            }
        })
        .WithMetadata(new DocumentMetadata { Title = L.T("Расписание уроков"), Creator = L.T("Составитель расписания") });
    }

    private static void SetupPage(PageDescriptor page, bool landscape)
    {
        page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
        page.Margin(11, Unit.Millimetre);
        page.PageColor(Colors.White);
        page.DefaultTextStyle(x => x.FontFamily(Font, "Arial", "Lato").FontSize(10).FontColor(Ink));
    }

    private static void ComposeSheet(PageDescriptor page, TimetableSheet s, ExportOptions o, Project p, DateTime generated)
    {
        SetupPage(page, o.Landscape);
        var accent = o.Colored ? o.AccentColor : "#334155";

        page.Header().PaddingBottom(10).Row(row =>
        {
            if (!string.IsNullOrEmpty(s.Badge))
            {
                row.AutoItem().MinWidth(70).Background(accent).PaddingVertical(4).PaddingHorizontal(14)
                    .AlignCenter().AlignMiddle().Text(s.Badge).FontSize(34).Bold().FontColor(Colors.White);
                row.ConstantItem(14);
            }
            row.RelativeItem().AlignMiddle().Column(col =>
            {
                col.Item().Text(s.Title).FontSize(22).Bold().FontColor(Ink);
                col.Item().Text(s.Subtitle).FontSize(10).FontColor(Muted);
                if (!string.IsNullOrWhiteSpace(s.Info))
                    col.Item().PaddingTop(2).Text(s.Info).FontSize(10).FontColor(Ink);
            });
        });

        // высота строки: делим доступную высоту страницы
        var pageH = o.Landscape ? 595f : 842f;
        var avail = pageH - 2 * 31f - 78f - 22f - 26f - 6f - (s.Evening != null ? 26f : 0f) - (s.Morning != null ? 26f : 0f);
        var rowH = Math.Clamp(avail / Math.Max(1, s.Periods), 30f, o.Landscape ? 70f : 95f);
        var periodColW = o.ShowTimes ? 64f : 34f;

        page.Content().Table(table =>
        {
            table.ColumnsDefinition(cols =>
            {
                cols.ConstantColumn(periodColW);
                for (var d = 0; d < s.Days; d++) cols.RelativeColumn();
            });
            table.Header(h =>
            {
                h.Cell().Element(HeadCell).AlignCenter().AlignMiddle().Text(L.T("Урок")).FontSize(9).FontColor(Muted);
                for (var d = 0; d < s.Days; d++)
                    h.Cell().Element(x => HeadCell(x).Background(o.Colored ? Tint(accent, 0.88f) : HeadBg))
                        .AlignCenter().AlignMiddle().Text(Week.DayNames[d]).FontSize(11).Bold();
            });

            void DutyRow(uint r, string time, string[] cells)
            {
                table.Cell().Row(r).Column(1).Height(26).Border(0.6f).BorderColor(Line).Background(HeadBg).AlignCenter().AlignMiddle()
                    .Text(o.ShowTimes ? time : "").FontSize(7.5f).FontColor(Muted);
                for (var d = 0; d < s.Days; d++)
                    table.Cell().Row(r).Column((uint)d + 2).Height(26).Border(0.6f).BorderColor(Line).Background(cells[d].Length > 0 ? "#FEF9E7" : "#FAFAFA").Padding(4).AlignMiddle()
                        .ScaleToFit().Text(cells[d]).FontSize(9).FontColor(Ink);
            }

            var top = s.Morning != null ? 2u : 1u;
            if (s.Morning != null) DutyRow(1, s.MorningTime, s.Morning);
            for (var per = 0; per < s.Periods; per++)
            {
                var bell = TimetableBuilder.BellText(s, per);
                table.Cell().Row((uint)per + top).Column(1)
                    .Height(rowH).Border(0.6f).BorderColor(Line).Background(HeadBg)
                    .AlignCenter().AlignMiddle().Column(c =>
                    {
                        c.Item().AlignCenter().Text((per + 1).ToString()).FontSize(16).Bold().FontColor(accent);
                        if (o.ShowTimes && bell.Length > 0)
                            c.Item().AlignCenter().Text(bell).FontSize(7.5f).FontColor(Muted);
                    });

                for (var d = 0; d < s.Days; d++)
                {
                    var cell = s.Cells[d, per];
                    if (cell.Hidden) continue;
                    if (s.StudyAt(d, per) is { } study)
                    {
                        table.Cell().Row((uint)per + top).Column((uint)d + 2).Height(rowH).Border(0.6f).BorderColor(Line).Padding(5).AlignMiddle()
                            .ScaleToFit().Text(study).FontSize(10).Italic().FontColor(Muted);
                        continue;
                    }
                    var span = Math.Max(1, cell.RowSpan);
                    var tc = table.Cell().Row((uint)per + top).Column((uint)d + 2);
                    if (span > 1) tc = tc.RowSpan((uint)span);
                    var h = rowH * span;
                    tc.Element(x => LessonCell(x, cell, h, o, span > 1));
                }
            }
            if (s.Evening != null) DutyRow((uint)s.Periods + top, s.EveningTime, s.Evening);
        });

        page.Footer().PaddingTop(6).Row(r =>
        {
            r.RelativeItem().Text(o.ShowHours ? L.F("Уроков в неделю: {0}", s.LessonCount) : "").FontSize(8).FontColor(Muted);
            if (o.ShowGenerated) r.AutoItem().Text(L.F("Сформировано {0:dd.MM.yyyy HH:mm}", generated)).FontSize(8).FontColor(Muted);
        });
    }

    private static IContainer HeadCell(IContainer x) =>
        x.Height(26).Border(0.6f).BorderColor(Line).Background(HeadBg);

    private static void LessonCell(IContainer x, SheetCell cell, float h, ExportOptions o, bool isDouble)
    {
        var bg = cell.IsEmpty ? "#FFFFFF" :o.Colored && cell.Color != null ? cell.Color : "#FFFFFF";
        var box = x.Height(h).Border(0.6f).BorderColor(Line).Background(bg);
        if (cell.IsEmpty) return;

        var stripe = o.Colored && cell.Color != null ? Shade(cell.Color, 0.55f) : "#94A3B8";
        box.Row(row =>
        {
            row.ConstantItem(3).Background(stripe);
            row.RelativeItem().PaddingVertical(3).PaddingHorizontal(5).AlignMiddle().ScaleToFit().Column(col =>
            {
                var many = cell.Parts.Count > 1;
                for (var i = 0; i < cell.Parts.Count; i++)
                {
                    var part = cell.Parts[i];
                    if (i > 0) col.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Line);
                    col.Item().Text(t =>
                    {
                        t.Span(many ? part.ShortTitle : part.Title).FontSize(many ? 10 : 12).SemiBold();
                        if (part.Group != null) t.Span($"  {part.Group}").FontSize(8).FontColor(Muted);
                        if (isDouble && i == 0) t.Span("  ×2").FontSize(8).Bold().FontColor(Muted);
                    });
                    if (part.ClassName != null)
                        col.Item().Text(part.ClassName).FontSize(10).Bold();
                    var showTeacher = o.ShowTeacher && !string.IsNullOrEmpty(part.Teacher);
                    var showRoom = o.ShowRoom && !string.IsNullOrEmpty(part.Room);
                    if (showTeacher || showRoom)
                        col.Item().Row(r =>
                        {
                            r.RelativeItem().Text(showTeacher ? part.Teacher! : "").FontSize(8.5f).FontColor(Muted);
                            if (showRoom) r.AutoItem().PaddingLeft(4).Text(part.Room!).FontSize(8.5f).SemiBold().FontColor(Muted);
                        });
                }
            });
        });
    }

    private static void ComposeOverview(PageDescriptor page, OverviewDay day, int from, int count, ExportOptions o, Project p, DateTime generated)
    {
        SetupPage(page, true);
        var accent = o.Colored ? o.AccentColor : "#334155";
        var periods = day.Cells.GetLength(1);

        page.Header().PaddingBottom(8).Row(row =>
        {
            row.RelativeItem().Column(col =>
            {
                col.Item().Text(day.Date is null ? L.F("Сводное расписание — {0}", day.Title) : day.Title).FontSize(20).Bold();
                col.Item().Text($"{p.Settings.SchoolName} · {p.Settings.AcademicYear}").FontSize(9).FontColor(Muted);
                var duty = day.Day >= 0 && o.ShowDuties ? TimetableBuilder.MorningDuty(p, day.Day) : "";
                if (duty.Length > 0) col.Item().PaddingTop(2).Text(duty).FontSize(10).SemiBold();
                if (day.Date != null) col.Item().PaddingTop(2).Text(L.T("Рамкою виділено зміни проти звичайного розкладу.")).FontSize(9).FontColor(Muted);
            });
        });

        var evening = o.ShowHomework && TimetableBuilder.HasEvening(p) && day.Day >= 0;
        var bells = p.Settings.Bells;
        var avail = 595f - 2 * 31f - 78f - 22f - 24f - 6f - (evening ? 24f : 0f);
        var rowH = Math.Clamp(avail / Math.Max(1, periods), 26f, 64f);

        page.Content().Table(table =>
        {
            table.ColumnsDefinition(cols =>
            {
                cols.ConstantColumn(o.ShowTimes ? 58 : 30);
                for (var i = 0; i < count; i++) cols.RelativeColumn();
            });
            table.Header(h =>
            {
                h.Cell().Element(HeadCell).AlignCenter().AlignMiddle().Text("№").FontSize(9).FontColor(Muted);
                for (var i = 0; i < count; i++)
                    h.Cell().Element(x => HeadCell(x).Background(o.Colored ? Tint(accent, 0.88f) : HeadBg))
                        .AlignCenter().AlignMiddle().Text(day.Classes[from + i].Name).FontSize(12).Bold();
            });
            for (var per = 0; per < periods; per++)
            {
                table.Cell().Height(rowH).Border(0.6f).BorderColor(Line).Background(HeadBg)
                    .AlignCenter().AlignMiddle().Column(c =>
                    {
                        c.Item().AlignCenter().Text((per + 1).ToString()).FontSize(13).Bold().FontColor(accent);
                        if (o.ShowTimes && per < bells.Count && bells[per].Display.Length > 0)
                            c.Item().AlignCenter().Text(bells[per].Display).FontSize(7).FontColor(Muted);
                    });
                for (var i = 0; i < count; i++)
                {
                    var cell = day.Cells[from + i, per];
                    var bg = !cell.IsEmpty && o.Colored && cell.Color != null ? cell.Color : "#FFFFFF";
                    var study = cell.IsEmpty && day.Date is null && o.ShowHomework ? TimetableBuilder.StudyDuty(p, day.Day, per, day.Classes[from + i].Id) : default;
                    var box = table.Cell().Height(rowH).Border(cell.Changed ? 2f : 0.6f).BorderColor(cell.Changed ? "#DC2626" : Line).Background(bg);
                    if (study.any)
                        box.Padding(3).AlignMiddle().ScaleToFit().Text(TimetableBuilder.StudyText(study.teacher, o)).FontSize(8).Italic().FontColor(Muted);
                    if (cell.IsEmpty) continue;
                    box.Padding(3).AlignMiddle().ScaleToFit().Column(col =>
                    {
                        foreach (var part in cell.Parts)
                        {
                            col.Item().Text(t =>
                            {
                                t.Span(part.ShortTitle).FontSize(9).SemiBold();
                                if (part.Group != null) t.Span("  " + part.Group).FontSize(6.5f).FontColor(Muted);
                            });
                            var sub = string.Join(" · ", new[]
                            {
                                o.ShowTeacher ? part.Teacher : null,
                                o.ShowRoom ? part.Room : null,
                            }.Where(x => !string.IsNullOrEmpty(x)));
                            if (sub.Length > 0) col.Item().Text(sub).FontSize(7).FontColor(Muted);
                        }
                    });
                }
            }
            if (evening)
            {
                table.Cell().Height(24).Border(0.6f).BorderColor(Line).Background(HeadBg).AlignCenter().AlignMiddle()
                    .Text(o.ShowTimes ? $"{p.Settings.Duty.EveningStart}–{p.Settings.Duty.EveningEnd}" : L.T("ДЗ")).FontSize(7).FontColor(Muted);
                for (var i = 0; i < count; i++)
                    table.Cell().Height(24).Border(0.6f).BorderColor(Line).Background("#FAFAFA").Padding(3).AlignMiddle().ScaleToFit()
                        .Text(TimetableBuilder.EveningText(p, day.Day, day.Classes[from + i].Id, o) is { Length: > 0 } x ? x : "—").FontSize(8).FontColor(Muted);
            }
        });

        if (o.ShowGenerated) page.Footer().AlignRight().Text(L.F("Сформировано {0:dd.MM.yyyy HH:mm}", generated)).FontSize(8).FontColor(Muted);
    }

    // ---------------------------------------------------------------- цвета

    internal static (byte r, byte g, byte b) Parse(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 8) hex = hex[2..];
        if (hex.Length != 6) return (200, 200, 200);
        return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    /// <summary>Смешивает цвет с белым (amount = доля белого).</summary>
    public static string Tint(string hex, float amount)
    {
        var (r, g, b) = Parse(hex);
        byte Mix(byte c) => (byte)(c + (255 - c) * amount);
        return $"#{Mix(r):X2}{Mix(g):X2}{Mix(b):X2}";
    }

    /// <summary>Затемняет цвет (amount = доля чёрного).</summary>
    public static string Shade(string hex, float amount)
    {
        var (r, g, b) = Parse(hex);
        byte Mix(byte c) => (byte)(c * (1 - amount));
        return $"#{Mix(r):X2}{Mix(g):X2}{Mix(b):X2}";
    }
}
