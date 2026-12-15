using ClosedXML.Excel;
using QuestPDF.Fluent;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Export;

/// <summary>Расписание на конкретные даты: PDF и Excel с отмеченными изменениями.</summary>
public static class DateExporter
{
    private static readonly ExportOptions Options = new();

    public static void Pdf(Project p, IEnumerable<DateOnly> dates, string path) =>
        PdfExporter.Build(p, Options, [], dates.Select(d => TimetableBuilder.ForDate(p, d)).ToList(), out _).GeneratePdf(path);

    public static void Excel(Project p, IEnumerable<DateOnly> dates, string path)
    {
        using var wb = new XLWorkbook();
        foreach (var d in dates)
            ExcelExporter.WriteWeek(wb.Worksheets.Add(d.ToString("dd.MM.yyyy")), p, Options, [TimetableBuilder.ForDate(p, d)]);
        wb.SaveAs(path);
    }
}
