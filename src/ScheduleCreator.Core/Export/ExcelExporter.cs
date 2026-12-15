using ClosedXML.Excel;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Export;

/// <summary>Экспорт в Excel: лист на каждый класс, сводная по дням и «шахматка» учителей.</summary>
public static class ExcelExporter
{
    public static void Export(Project p, ExportOptions o, string path)
    {
        using var wb = new XLWorkbook();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        WriteWeek(wb.Worksheets.Add(Unique(names, L.T("Неделя"))), p, o);
        if (o.IncludeOverview) WriteOverview(wb.Worksheets.Add(Unique(names, L.T("Сводная"))), p, o);

        foreach (var s in TimetableBuilder.Sheets(p, o))
            WriteSheet(wb.Worksheets.Add(Unique(names, s.SheetName)), s, o);

        if (o.IncludeTeachers) WriteTeacherMatrix(wb.Worksheets.Add(Unique(names, L.T("Нагрузка учителей"))), p, o);

        if (wb.Worksheets.Count == 0)
            throw new InvalidOperationException(L.T("Нечего экспортировать: не выбраны классы или учителя."));
        wb.SaveAs(path);
    }

    private static string Unique(HashSet<string> used, string name)
    {
        foreach (var ch in new[] { ':', '\\', '/', '?', '*', '[', ']' }) name = name.Replace(ch, '_');
        if (name.Length > 28) name = name[..28];
        if (string.IsNullOrWhiteSpace(name)) name = L.T("Лист");
        var n = name;
        var i = 2;
        while (!used.Add(n)) n = $"{name} ({i++})";
        return n;
    }

    /// <summary>
    /// Весь тиждень на одному аркуші, як заведено в школі: дні поруч блоками,
    /// у кожному блоці — стовпець дзвінків і стовпці класів; між уроками — рядки перерв.
    /// </summary>
    internal static void WriteWeek(IXLWorksheet ws, Project p, ExportOptions o, List<OverviewDay>? only = null)
    {
        var days = only ?? TimetableBuilder.Overview(p);
        if (days.Count == 0) return;
        var classes = days[0].Classes;
        var periods = days.Max(d => d.Cells.GetLength(1));
        var bells = p.Settings.Bells;
        var block = classes.Count + 1;
        var accent = XLColor.FromHtml(o.AccentColor);

        ws.Cell(1, 1).Value = L.F("Розклад уроків · {0} · {1}", p.Settings.SchoolName, p.Settings.AcademicYear);
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);

        for (var d = 0; d < days.Count; d++)
        {
            var c0 = 1 + d * block;
            ws.Cell(2, c0).Value = L.T("Дзвінки");
            var dayRange = ws.Range(2, c0 + 1, 2, c0 + classes.Count);
            dayRange.Merge().Value = days[d].Title;
            dayRange.Style.Font.SetBold().Font.SetFontSize(13).Font.SetFontColor(XLColor.White)
                .Fill.SetBackgroundColor(accent).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            ws.Cell(2, c0).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0"));
            for (var i = 0; i < classes.Count; i++)
            {
                var hc = ws.Cell(3, c0 + 1 + i);
                hc.Value = classes[i].Name;
                hc.Style.Font.SetBold().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                    .Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
            }
            ws.Column(c0).Width = 12;
            for (var i = 0; i < classes.Count; i++) ws.Column(c0 + 1 + i).Width = 20;
        }

        var row = 4;
        if (o.ShowDuties && days.Any(d => d.Day >= 0 && TimetableBuilder.MorningDuty(p, d.Day).Length > 0))
        {
            for (var d = 0; d < days.Count; d++)
            {
                var c0 = 1 + d * block;
                var duty = days[d].Day >= 0 ? TimetableBuilder.MorningDuty(p, days[d].Day) : "";
                var dr = ws.Range(row, c0, row, c0 + classes.Count);
                dr.Merge().Value = duty;
                dr.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#FEF3C7")).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            }
            ws.Row(row).Height = 18;
            row++;
        }
        for (var per = 0; per < periods; per++)
        {
            var bell = per < bells.Count ? bells[per] : null;
            var time = bell is null || string.IsNullOrWhiteSpace(bell.Start) ? L.F("{0} урок", per + 1) : $"{bell.Start}-{bell.End}";
            for (var d = 0; d < days.Count; d++)
            {
                var c0 = 1 + d * block;
                var tc = ws.Cell(row, c0);
                tc.Value = time;
                tc.Style.Font.SetBold().Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                    .Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
                for (var i = 0; i < classes.Count; i++)
                {
                    if (per >= days[d].Cells.GetLength(1)) continue;
                    var cell = days[d].Cells[i, per];
                    if (cell.Changed)
                        ws.Cell(row, c0 + 1 + i).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml("#B91C1C"));
                    if (cell.IsEmpty)
                    {
                        if (cell.Changed) ws.Cell(row, c0 + 1 + i).Value = "—";
                        else if (o.ShowHomework && days[d].Date is null && TimetableBuilder.StudyDuty(p, days[d].Day, per, classes[i].Id) is (true, var who))
                        {
                            ws.Cell(row, c0 + 1 + i).Value = TimetableBuilder.StudyText(who, o);
                            ws.Cell(row, c0 + 1 + i).Style.Font.SetItalic();
                        }
                        continue;
                    }
                    var text = string.Join("\n", cell.Parts.Select(x =>
                    {
                        var t = x.Title;
                        if (x.Group != null) t += " " + x.Group;
                        if (o.ShowTeacher && !string.IsNullOrEmpty(x.Teacher)) t += " " + x.Teacher;
                        if (o.ShowRoom && !string.IsNullOrEmpty(x.Room)) t += " (" + x.Room + ")";
                        return t;
                    }));
                    var xc = ws.Cell(row, c0 + 1 + i);
                    xc.Value = text;
                    if (o.Colored) xc.Style.Fill.SetBackgroundColor(Color(cell.Color));
                }
            }
            ws.Row(row).Height = 42;
            row++;

            // перерва після уроку
            var next = per + 1 < bells.Count ? bells[per + 1] : null;
            if (per + 1 < periods && BellTime.Minutes(bell?.End) is { } e && BellTime.Minutes(next?.Start) is { } st && st > e)
            {
                for (var d = 0; d < days.Count; d++)
                {
                    var c0 = 1 + d * block;
                    var br = ws.Range(row, c0, row, c0 + classes.Count);
                    ws.Cell(row, c0).Value = L.F("перерва {0} хв", st - e);
                    br.Style.Font.SetItalic().Font.SetFontColor(XLColor.FromHtml("#64748B")).Font.SetFontSize(9)
                        .Fill.SetBackgroundColor(XLColor.FromHtml("#F8FAFC"));
                }
                ws.Row(row).Height = 14;
                row++;
            }
        }

        if (o.ShowHomework && TimetableBuilder.HasEvening(p))
        {
            for (var d = 0; d < days.Count; d++)
            {
                if (days[d].Day < 0) continue;
                var c0 = 1 + d * block;
                ws.Cell(row, c0).Value = $"{p.Settings.Duty.EveningStart}-{p.Settings.Duty.EveningEnd}";
                ws.Cell(row, c0).Style.Font.SetBold();
                for (var i = 0; i < classes.Count; i++)
                    ws.Cell(row, c0 + 1 + i).Value = TimetableBuilder.EveningText(p, days[d].Day, classes[i].Id, o);
                ws.Range(row, c0, row, c0 + classes.Count).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
            }
            ws.Row(row).Height = 28;
            row++;
        }

        var all = ws.Range(2, 1, row - 1, days.Count * block);
        all.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Border.SetInsideBorderColor(XLColor.FromHtml("#CBD5E1")).Border.SetOutsideBorderColor(XLColor.FromHtml("#94A3B8"));
        ws.Range(4, 1, row - 1, days.Count * block).Style.Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center)
            .Font.SetFontSize(10);
        ws.SheetView.FreezeRows(3);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A3Paper;
        ws.PageSetup.FitToPages(1, 1);
    }

    private static XLColor Color(string? hex) => string.IsNullOrEmpty(hex) ? XLColor.White : XLColor.FromHtml(hex.Length == 7 ? hex : "#FFFFFF");

    private static void WriteSheet(IXLWorksheet ws, TimetableSheet s, ExportOptions o)
    {
        ws.Style.Font.FontName = "Segoe UI";
        var lastCol = s.Days + 1;

        var title = string.IsNullOrEmpty(s.Badge) ? s.Title : $"{s.Badge} — {s.Title}";
        ws.Cell(1, 1).Value = title;
        ws.Range(1, 1, 1, lastCol).Merge().Style.Font.SetFontSize(20).Font.SetBold();
        ws.Cell(2, 1).Value = s.Subtitle;
        ws.Range(2, 1, 2, lastCol).Merge().Style.Font.SetFontColor(XLColor.FromHtml("#64748B"));
        ws.Cell(3, 1).Value = s.Info;
        ws.Range(3, 1, 3, lastCol).Merge();

        const int head = 5;
        ws.Cell(head, 1).Value = L.T("Урок");
        for (var d = 0; d < s.Days; d++) ws.Cell(head, d + 2).Value = Week.DayNames[d];
        var headRange = ws.Range(head, 1, head, lastCol);
        headRange.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml(PdfExporter.Tint(o.AccentColor, 0.85f)))
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

        var shift = s.Morning != null ? 1 : 0;
        void Duty(int row, string time, string[] cells)
        {
            ws.Cell(row, 1).Value = o.ShowTimes ? time : "";
            for (var d = 0; d < s.Days; d++) ws.Cell(row, d + 2).Value = cells[d];
            ws.Range(row, 1, row, lastCol).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FEF9E7")).Font.SetFontSize(10);
            ws.Row(row).Height = 30;
        }
        if (s.Morning != null) Duty(head + 1, s.MorningTime, s.Morning);
        if (s.Evening != null) Duty(head + 1 + shift + s.Periods, s.EveningTime, s.Evening);
        for (var per = 0; per < s.Periods; per++)
        {
            var row = head + 1 + shift + per;
            var bell = TimetableBuilder.BellText(s, per);
            ws.Cell(row, 1).Value = o.ShowTimes && bell.Length > 0 ? $"{per + 1}\n{bell}" : (per + 1).ToString();
            ws.Cell(row, 1).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
            ws.Row(row).Height = 52;
            for (var d = 0; d < s.Days; d++)
            {
                var cell = s.Cells[d, per];
                if (cell.Hidden) continue;
                var xl = ws.Cell(row, d + 2);
                if (s.StudyAt(d, per) is { } study)
                {
                    xl.Value = study;
                    xl.Style.Font.SetItalic().Font.SetFontColor(XLColor.FromHtml("#475569"));
                    continue;
                }
                var text = CellText(cell, o);
                xl.Value = text;
                if (!cell.IsEmpty && o.Colored) xl.Style.Fill.SetBackgroundColor(Color(cell.Color));
                if (text.Length > 0)
                {
                    var nl = text.IndexOf('\n');
                    var rt = xl.GetRichText();
                    if (nl > 0) rt.Substring(0, nl).SetBold().SetFontSize(12);
                    else rt.SetBold().SetFontSize(12);
                }
                if (cell.RowSpan > 1) ws.Range(row, d + 2, row + cell.RowSpan - 1, d + 2).Merge();
            }
        }

        var table = ws.Range(head, 1, head + s.Periods + shift + (s.Evening != null ? 1 : 0), lastCol);
        table.Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorder(XLBorderStyleValues.Thin)
            .Border.SetOutsideBorderColor(XLColor.FromHtml("#94A3B8")).Border.SetInsideBorderColor(XLColor.FromHtml("#CBD5E1"))
            .Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.Column(1).Width = 13;
        for (var d = 0; d < s.Days; d++) ws.Column(d + 2).Width = 27;

        ws.PageSetup.PageOrientation = o.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        ws.PageSetup.FitToPages(1, 1);
        ws.PageSetup.CenterHorizontally = true;
        ws.PageSetup.Margins.SetLeft(0.4).SetRight(0.4).SetTop(0.4).SetBottom(0.4);
    }

    private static string CellText(SheetCell cell, ExportOptions o)
    {
        var lines = new List<string>();
        foreach (var part in cell.Parts)
        {
            var title = cell.Parts.Count > 1 ? part.ShortTitle : part.Title;
            if (part.Group != null) title += $" ({part.Group})";
            if (cell.RowSpan > 1 && lines.Count == 0) title += " ×2";
            lines.Add(title);
            if (part.ClassName != null) lines.Add(part.ClassName);
            var sub = string.Join(", ", new[] { o.ShowTeacher ? part.Teacher : null, o.ShowRoom ? part.Room : null }
                .Where(x => !string.IsNullOrEmpty(x)));
            if (sub.Length > 0) lines.Add(sub);
        }
        return string.Join("\n", lines);
    }

    private static void WriteOverview(IXLWorksheet ws, Project p, ExportOptions o)
    {
        ws.Style.Font.FontName = "Segoe UI";
        var days = TimetableBuilder.Overview(p);
        if (days.Count == 0) return;
        var classes = days[0].Classes;
        ws.Cell(1, 1).Value = L.F("Сводное расписание · {0} · {1}", p.Settings.SchoolName, p.Settings.AcademicYear);
        ws.Range(1, 1, 1, Math.Max(3, classes.Count + 2)).Merge().Style.Font.SetFontSize(16).Font.SetBold();

        const int head = 3;
        ws.Cell(head, 1).Value = L.T("День");
        ws.Cell(head, 2).Value = "№";
        for (var i = 0; i < classes.Count; i++) ws.Cell(head, i + 3).Value = classes[i].Name;
        ws.Range(head, 1, head, classes.Count + 2).Style.Font.SetBold()
            .Fill.SetBackgroundColor(XLColor.FromHtml(PdfExporter.Tint(o.AccentColor, 0.85f)));

        var row = head + 1;
        foreach (var day in days)
        {
            var periods = day.Cells.GetLength(1);
            ws.Cell(row, 1).Value = Week.DayNames[day.Day];
            ws.Range(row, 1, row + periods - 1, 1).Merge().Style.Font.SetBold()
                .Alignment.SetTextRotation(90).Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
            for (var per = 0; per < periods; per++)
            {
                ws.Cell(row + per, 2).Value = per + 1;
                for (var i = 0; i < classes.Count; i++)
                {
                    var cell = day.Cells[i, per];
                    if (cell.IsEmpty)
                    {
                        if (!o.ShowHomework || TimetableBuilder.StudyDuty(p, day.Day, per, classes[i].Id) is not (true, var who)) continue;
                        ws.Cell(row + per, i + 3).Value = TimetableBuilder.StudyText(who, o);
                        ws.Cell(row + per, i + 3).Style.Font.SetItalic();
                        continue;
                    }
                    var xl = ws.Cell(row + per, i + 3);
                    xl.Value = string.Join("\n", cell.Parts.Select(x =>
                        o.ShowTeacher && !string.IsNullOrEmpty(x.Teacher) ? $"{x.ShortTitle}\n{x.Teacher}" : x.ShortTitle));
                    if (o.Colored) xl.Style.Fill.SetBackgroundColor(Color(cell.Color));
                }
            }
            var rows = periods;
            if (o.ShowHomework && TimetableBuilder.HasEvening(p))
            {
                for (var i = 0; i < classes.Count; i++) ws.Cell(row + rows, i + 3).Value = TimetableBuilder.EveningText(p, day.Day, classes[i].Id, o);
                ws.Range(row + rows, 1, row + rows, classes.Count + 2).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FEF9E7"));
                rows++;
            }
            if (o.ShowDuties && TimetableBuilder.MorningDuty(p, day.Day) is { Length: > 0 } morning)
            {
                ws.Cell(row + rows, 3).Value = morning;
                ws.Range(row + rows, 3, row + rows, Math.Max(3, classes.Count + 2)).Merge();
                ws.Range(row + rows, 1, row + rows, classes.Count + 2).Style.Fill.SetBackgroundColor(XLColor.FromHtml("#FEF9E7"));
                rows++;
            }
            ws.Range(row, 1, row + rows - 1, classes.Count + 2).Style.Border.SetOutsideBorder(XLBorderStyleValues.Medium);
            row += rows;
        }
        var all = ws.Range(head, 1, row - 1, classes.Count + 2);
        all.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorderColor(XLColor.FromHtml("#CBD5E1"))
            .Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Center)
            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center).Font.SetFontSize(9);
        ws.Column(1).Width = 6;
        ws.Column(2).Width = 4;
        for (var i = 0; i < classes.Count; i++) ws.Column(i + 3).Width = 15;
        ws.SheetView.Freeze(head, 2);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A3Paper;
        ws.PageSetup.FitToPages(1, 0);
    }

    private static void WriteTeacherMatrix(IXLWorksheet ws, Project p, ExportOptions o)
    {
        ws.Style.Font.FontName = "Segoe UI";
        var days = p.Settings.DaysPerWeek;
        var periods = TimetableBuilder.UsedPeriods(p);
        ws.Cell(1, 1).Value = L.T("Расписание учителей (шахматка)");
        ws.Cell(1, 1).Style.Font.SetFontSize(16).Font.SetBold();

        const int head = 3;
        ws.Cell(head, 1).Value = L.T("Учитель");
        ws.Cell(head + 1, 1).Value = "";
        if (o.ShowHours) ws.Cell(head, 2).Value = L.T("Часов");
        for (var d = 0; d < days; d++)
        {
            var c0 = 3 + d * periods;
            ws.Cell(head, c0).Value = Week.DayNames[d];
            ws.Range(head, c0, head, c0 + periods - 1).Merge();
            for (var per = 0; per < periods; per++) ws.Cell(head + 1, c0 + per).Value = per + 1;
        }
        ws.Range(head, 1, head + 1, 2 + days * periods).Style.Font.SetBold()
            .Fill.SetBackgroundColor(XLColor.FromHtml("#E2E8F0")).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);

        var row = head + 2;
        foreach (var t in p.SortedTeachers())
        {
            var hours = TimetableBuilder.TeacherPlaced(p, t.Id);
            if (hours == 0) continue;
            ws.Cell(row, 1).Value = t.FullName;
            if (o.ShowHours) ws.Cell(row, 2).Value = hours;
            var sheet = TimetableBuilder.ForTeacher(p, t);
            for (var d = 0; d < days; d++)
                for (var per = 0; per < periods && per < sheet.Periods; per++)
                {
                    var cell = sheet.Cells[d, per];
                    if (cell.Hidden)
                    {
                        // часть сдвоенного урока
                        for (var up = per - 1; up >= 0; up--)
                            if (!sheet.Cells[d, up].Hidden) { cell = sheet.Cells[d, up]; break; }
                    }
                    if (cell.IsEmpty) continue;
                    var xl = ws.Cell(row, 3 + d * periods + per);
                    xl.Value = string.Join("/", cell.Parts.Select(x => x.ClassName?.Replace(L.T(" гр.)"), ")") ?? ""));
                    xl.Style.Fill.SetBackgroundColor(Color(cell.Color));
                }
            row++;
        }
        var all = ws.Range(head, 1, row - 1, 2 + days * periods);
        all.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin)
            .Border.SetInsideBorderColor(XLColor.FromHtml("#CBD5E1")).Font.SetFontSize(9);
        for (var d = 1; d < days; d++)
            ws.Range(head, 3 + d * periods, row - 1, 3 + d * periods).Style.Border.SetLeftBorder(XLBorderStyleValues.Medium);
        ws.Column(1).Width = 30;
        ws.Column(2).Width = 6;
        if (!o.ShowHours) ws.Column(2).Hide();
        for (var c = 3; c < 3 + days * periods; c++) ws.Column(c).Width = 5.5;
        ws.Range(head + 2, 3, row - 1, 2 + days * periods).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        ws.SheetView.Freeze(head + 1, 2);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.PaperSize = XLPaperSize.A3Paper;
        ws.PageSetup.FitToPages(1, 0);
    }
}
