using System.Net;
using System.Text;
using ScheduleCreator.Core.Models;

namespace ScheduleCreator.Core.Export;

/// <summary>Экспорт в HTML — удобно открыть в браузере, разослать или распечатать (каждый класс на своей странице).</summary>
public static class HtmlExporter
{
    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static void Export(Project p, ExportOptions o, string path)
    {
        var sb = new StringBuilder();
        var accent = o.Colored ? o.AccentColor : "#334155";
        var page = o.Landscape ? "A4 landscape" : "A4 portrait";
        sb.Append($$"""
<!DOCTYPE html>
<html lang="{{L.Language}}"><head><meta charset="utf-8"><title>{{E(L.T("Расписание"))}} — {{E(p.Settings.SchoolName)}}</title>
<style>
@page { size: {{page}}; margin: 10mm; }
* { box-sizing: border-box; }
body { font-family: "Segoe UI", Roboto, Arial, sans-serif; color: #1e293b; margin: 0; background: #e2e8f0; }
.sheet { background: #fff; margin: 16px auto; padding: 18px 22px; max-width: 1100px; box-shadow: 0 2px 10px rgba(0,0,0,.12); page-break-after: always; break-after: page; }
.head { display: flex; align-items: center; gap: 16px; margin-bottom: 12px; }
.badge { background: {{accent}}; color: #fff; font-size: 34px; font-weight: 700; padding: 4px 16px; border-radius: 10px; min-width: 76px; text-align: center; }
h1 { margin: 0; font-size: 24px; }
.sub { color: #64748b; font-size: 13px; }
.info { font-size: 13px; margin-top: 2px; }
table { width: 100%; border-collapse: collapse; table-layout: fixed; }
th, td { border: 1px solid #cbd5e1; padding: 4px 6px; vertical-align: middle; }
th { background: {{PdfExporter.Tint(accent, 0.88f)}}; font-size: 14px; height: 30px; }
td.num { background: #f1f5f9; text-align: center; width: 70px; }
td.num b { display: block; font-size: 20px; color: {{accent}}; }
td.num small { color: #64748b; font-size: 10px; }
td.l { height: 58px; border-left-width: 4px; }
.t { font-weight: 600; font-size: 14px; }
.g { color: #64748b; font-size: 11px; font-weight: 400; }
.m { color: #64748b; font-size: 11px; display: flex; justify-content: space-between; gap: 6px; }
.part + .part { border-top: 1px dashed #cbd5e1; margin-top: 3px; padding-top: 3px; }
.foot { color: #94a3b8; font-size: 11px; margin-top: 8px; text-align: right; }
td.duty, td.study { color: #475569; font-size: 12px; text-align: center; }
td.duty { background: #fef9e7; }
td.study { font-style: italic; }
.ov td { font-size: 11px; height: 40px; text-align: center; }
@media print { body { background: #fff; } .sheet { box-shadow: none; margin: 0; max-width: none; } }
</style></head><body>

""");
        foreach (var s in TimetableBuilder.Sheets(p, o)) WriteSheet(sb, s, o);
        if (o.IncludeOverview) WriteOverview(sb, p, o);
        sb.Append("</body></html>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static void WriteSheet(StringBuilder sb, TimetableSheet s, ExportOptions o)
    {
        sb.Append("<section class=\"sheet\"><div class=\"head\">");
        if (!string.IsNullOrEmpty(s.Badge)) sb.Append($"<div class=\"badge\">{E(s.Badge)}</div>");
        sb.Append($"<div><h1>{E(s.Title)}</h1><div class=\"sub\">{E(s.Subtitle)}</div>");
        if (!string.IsNullOrWhiteSpace(s.Info)) sb.Append($"<div class=\"info\">{E(s.Info)}</div>");
        sb.Append("</div></div><table><thead><tr><th style=\"width:70px\">").Append(E(L.T("Урок"))).Append("</th>");
        for (var d = 0; d < s.Days; d++) sb.Append($"<th>{Week.DayNames[d]}</th>");
        sb.Append("</tr></thead><tbody>");
        void Duty(string time, string[]? cells)
        {
            if (cells is null) return;
            sb.Append($"<tr><td class=\"num\"><small>{E(o.ShowTimes ? time : "")}</small></td>");
            foreach (var x in cells) sb.Append(x.Length > 0 ? $"<td class=\"duty\">{E(x)}</td>" : "<td></td>");
            sb.Append("</tr>");
        }
        Duty(s.MorningTime, s.Morning);
        for (var per = 0; per < s.Periods; per++)
        {
            var bell = TimetableBuilder.BellText(s, per);
            sb.Append($"<tr><td class=\"num\"><b>{per + 1}</b>");
            if (o.ShowTimes && bell.Length > 0) sb.Append($"<small>{bell}</small>");
            sb.Append("</td>");
            for (var d = 0; d < s.Days; d++)
            {
                var cell = s.Cells[d, per];
                if (cell.Hidden) continue;
                var span = cell.RowSpan > 1 ? $" rowspan=\"{cell.RowSpan}\"" : "";
                if (s.StudyAt(d, per) is { } study) { sb.Append($"<td class=\"study\">{E(study)}</td>"); continue; }
                if (cell.IsEmpty) { sb.Append($"<td class=\"l\"{span}></td>"); continue; }
                var bg = o.Colored && cell.Color != null ? cell.Color : "#ffffff";
                var stripe = o.Colored && cell.Color != null ? PdfExporter.Shade(cell.Color, 0.5f) : "#94a3b8";
                sb.Append($"<td class=\"l\"{span} style=\"background:{bg};border-left-color:{stripe}\">");
                var many = cell.Parts.Count > 1;
                for (var i = 0; i < cell.Parts.Count; i++)
                {
                    var part = cell.Parts[i];
                    sb.Append("<div class=\"part\"><div class=\"t\">").Append(E(many ? part.ShortTitle : part.Title));
                    if (part.Group != null) sb.Append($" <span class=\"g\">{E(part.Group)}</span>");
                    if (cell.RowSpan > 1 && i == 0) sb.Append(" <span class=\"g\">×2</span>");
                    sb.Append("</div>");
                    if (part.ClassName != null) sb.Append($"<div><b>{E(part.ClassName)}</b></div>");
                    sb.Append("<div class=\"m\"><span>").Append(o.ShowTeacher ? E(part.Teacher) : "").Append("</span><b>")
                        .Append(o.ShowRoom ? E(part.Room) : "").Append("</b></div></div>");
                }
                sb.Append("</td>");
            }
            sb.Append("</tr>");
        }
        Duty(s.EveningTime, s.Evening);
        sb.Append("</tbody></table>");
        var foot = string.Join(" · ", new[] { o.ShowHours ? L.F("Уроков в неделю: {0}", s.LessonCount) : null, o.ShowGenerated ? L.F("Сформировано {0:dd.MM.yyyy HH:mm}", DateTime.Now) : null }.Where(x => x != null));
        if (foot.Length > 0) sb.Append("<div class=\"foot\">").Append(E(foot)).Append("</div>");
        sb.Append("</section>\n");
    }

    private static void WriteOverview(StringBuilder sb, Project p, ExportOptions o)
    {
        foreach (var day in TimetableBuilder.Overview(p))
        {
            sb.Append("<section class=\"sheet ov\"><div class=\"head\"><div><h1>").Append(E(L.F("Сводное расписание — {0}", Week.DayNames[day.Day]))).Append("</h1>");
            sb.Append($"<div class=\"sub\">{E(p.Settings.SchoolName)} · {E(p.Settings.AcademicYear)}</div>");
            if (o.ShowDuties && TimetableBuilder.MorningDuty(p, day.Day) is { Length: > 0 } morning) sb.Append($"<div class=\"info\"><b>{E(morning)}</b></div>");
            sb.Append("</div></div>");
            sb.Append("<table><thead><tr><th style=\"width:64px\">№</th>");
            foreach (var c in day.Classes) sb.Append($"<th>{E(c.Name)}</th>");
            sb.Append("</tr></thead><tbody>");
            for (var per = 0; per < day.Cells.GetLength(1); per++)
            {
                var bell = o.ShowTimes && per < p.Settings.Bells.Count ? p.Settings.Bells[per].Display : "";
                sb.Append($"<tr><td class=\"num\" style=\"width:64px\"><b>{per + 1}</b><small>{E(bell)}</small></td>");
                for (var i = 0; i < day.Classes.Count; i++)
                {
                    var cell = day.Cells[i, per];
                    if (cell.IsEmpty && o.ShowHomework && TimetableBuilder.StudyDuty(p, day.Day, per, day.Classes[i].Id) is (true, var who))
                    {
                        sb.Append($"<td class=\"study\">{E(TimetableBuilder.StudyText(who, o))}</td>");
                        continue;
                    }
                    var bg = !cell.IsEmpty && o.Colored && cell.Color != null ? cell.Color : "#ffffff";
                    sb.Append($"<td style=\"background:{bg}\">");
                    foreach (var part in cell.Parts)
                    {
                        sb.Append($"<div class=\"t\" style=\"font-size:12px\">{E(part.ShortTitle)}</div>");
                        if (part.Group != null) sb.Append($"<div class=\"g\">{E(part.Group)}</div>");
                        if (o.ShowTeacher && part.Teacher != null) sb.Append($"<div class=\"g\">{E(part.Teacher)}</div>");
                    }
                    sb.Append("</td>");
                }
                sb.Append("</tr>");
            }
            if (o.ShowHomework && TimetableBuilder.HasEvening(p))
            {
                sb.Append($"<tr><td class=\"num\"><small>{E(o.ShowTimes ? TimetableBuilder.EveningTime(p) : "")}</small></td>");
                foreach (var c in day.Classes) sb.Append($"<td class=\"duty\">{E(TimetableBuilder.EveningText(p, day.Day, c.Id, o))}</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table></section>\n");
        }
    }
}
